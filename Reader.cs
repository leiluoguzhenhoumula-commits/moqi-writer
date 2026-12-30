using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("墨栖文档")]
[assembly: AssemblyProduct("墨栖文档 · Moqi Writer")]
[assembly: AssemblyDescription("Word 编辑与 PDF 连续阅读")]
[assembly: AssemblyVersion("2.7.0.0")]

namespace Moqi
{
    sealed partial class Reader
    {
        readonly Window window;
        readonly ScrollViewer pdfScroll;
        readonly RichTextBox wordScroll;
        readonly SmoothScroll pdfWheel, wordWheel;
        readonly Button previous, next, fitWidth, zoomOut, zoomIn;
        readonly TextBox pageNumber;
        PdfView pdf;
        ScrollViewer wordViewport;
        CancellationTokenSource pending;
        bool fitPdf = true;
        bool closed;

        [STAThread]
        public static void Main(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var reader = new Reader();
            if (args.Length == 1)
                reader.window.Loaded += async (sender, eventArgs) => await reader.OpenAsync(args[0]);
            app.Run(reader.window);
        }

        internal Reader()
        {
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Reader.xaml"))
                window = (Window)XamlReader.Load(resource);

            pdfScroll = Find<ScrollViewer>("PdfScroll");
            wordScroll = Find<RichTextBox>("WordScroll");
            pdfWheel = new SmoothScroll(pdfScroll, () => pdfScroll);
            wordWheel = new SmoothScroll(wordScroll, () => wordViewport);

            Find<Button>("OpenButton").Click += (sender, args) => ChooseFile();
            Find<Button>("ChooseButton").Click += (sender, args) => ChooseFile();
            Find<Button>("DismissNotice").Click += (sender, args) => SetVisible("Notice", false);
            previous = Find<Button>("Previous");
            next = Find<Button>("Next");
            zoomOut = Find<Button>("ZoomOut");
            zoomIn = Find<Button>("ZoomIn");
            fitWidth = Find<Button>("FitWidth");
            previous.Click += (sender, args) => Navigate(-1);
            next.Click += (sender, args) => Navigate(1);
            zoomOut.Click += (sender, args) => ChangeZoom(-1);
            zoomIn.Click += (sender, args) => ChangeZoom(1);
            fitWidth.Click += (sender, args) => ResetZoom();
            pageNumber = Find<TextBox>("PageNumber");
            pageNumber.PreviewKeyDown += OnPageKey;
            pageNumber.LostKeyboardFocus += (sender, args) => UpdateIndicators();
            pageNumber.GotKeyboardFocus += (sender, args) => pageNumber.SelectAll();

            wordScroll.AddHandler(ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler((sender, args) => UpdateIndicators()));
            InitializeNavigation();
            InitializeEditor();
            InitializeWritingTools();
            InitializeRecovery();
            InitializePrinting();
            window.SizeChanged += (sender, args) => UpdateWindowWidth();
            window.PreviewKeyDown += OnWindowKey;
            window.PreviewMouseWheel += OnZoomWheel;
            window.PreviewDragOver += OnDragOver;
            window.PreviewDragLeave += (sender, args) => SetVisible("DropCue", false);
            window.PreviewDrop += OnDrop;
            window.Closed += (sender, args) =>
            {
                closed = true;
                if (pending != null) pending.Cancel();
                CancelSearch();
                if (pdf != null) pdf.Dispose();
                pdfWheel.Stop();
                wordWheel.Stop();
            };
        }

        T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        void UpdateWindowWidth()
        {
            bool wide = window.ActualWidth >= 830;
            SetVisible("ProgressGroup", wide);
            SetVisible("AppName", wide || Find<Grid>("Welcome").Visibility == Visibility.Visible);
        }

        void SetVisible(string name, bool visible)
        {
            Find<UIElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        void Notice(string message)
        {
            Find<TextBlock>("NoticeText").Text = message;
            SetVisible("Notice", true);
        }

        static bool Supported(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".pdf": case ".docx": case ".doc": return true;
                default: return false;
            }
        }

        void ChooseFile()
        {
            var dialog = new OpenFileDialog
            {
                Title = "打开文档",
                Filter = "PDF 和 Word 文档|*.pdf;*.docx;*.doc|PDF 文档|*.pdf|Word 文档|*.docx;*.doc",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(window) == true) OpenFromUi(dialog.FileName);
        }

        async void OpenFromUi(string path) { await OpenAsync(path); }

        internal Task OpenAsync(string path) { return LoadFileAsync(path, null); }

        async Task LoadFileAsync(string path, DraftSlot recovery, bool asTemplate = false)
        {
            if (pending != null) pending.Cancel();
            var operation = new CancellationTokenSource();
            pending = operation;
            var cancel = operation.Token;
            PdfBook pdfBook = null;
            try
            {
                path = Path.GetFullPath(path);
                if (!Supported(path))
                {
                    Notice("请选择 PDF、DOCX 或 DOC 文件。");
                    return;
                }
                if (!File.Exists(path))
                {
                    Notice("找不到文件。请检查它是否已移动或删除。");
                    return;
                }
                string fileName = Path.GetFileName(path);
                if (!ConfirmChanges() || cancel.IsCancellationRequested) return;
                int revision = editRevision;
                Notice("正在打开 " + fileName + "…");
                string extension = Path.GetExtension(path).ToLowerInvariant();
                FlowDocument wordDocument = null;
                WordBook book = null;
                DateTime timestamp = File.GetLastWriteTimeUtc(path);
                if (extension == ".pdf")
                {
                    pdfBook = await LoadPdfAsync(path, cancel);
                    if (pdfBook == null)
                    {
                        if (!cancel.IsCancellationRequested) SetVisible("Notice", false);
                        return;
                    }
                }
                else
                {
                    book = await WordBook.LoadAsync(path, extension == ".doc", cancel);
                    cancel.ThrowIfCancellationRequested();
                    wordDocument = book.CreateDocument();
                }
                cancel.ThrowIfCancellationRequested();
                if (closed || (editRevision != revision && !ConfirmChanges()))
                {
                    SetVisible("Notice", false);
                    return;
                }
                cancel.ThrowIfCancellationRequested();
                if (recovery != null)
                {
                    string name = recovery.DocumentName;
                    if (!name.EndsWith(" - 恢复")) name += " - 恢复";
                    ShowDocument(name + ".docx", null, null, wordDocument, book, DateTime.MinValue);
                    AdoptDraft(recovery);
                }
                else if (asTemplate)
                    ShowDocument(Path.GetFileNameWithoutExtension(fileName) + " - 副本", null, null, wordDocument, book, DateTime.MinValue);
                else ShowDocument(fileName, path, pdfBook, wordDocument, book, timestamp);
                pdfBook = null;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!closed && !cancel.IsCancellationRequested)
                {
                    string message = error is NotSupportedException || error is InvalidDataException
                        ? error.Message : "无法打开此文件。请检查文件是否完整，以及是否有读取权限。";
                    if (error.GetBaseException() is DllNotFoundException)
                        message = "缺少 PDF 阅读组件。请将 pdfium.dll 与 MoqiWriter.exe 放在同一个文件夹。";
                    Notice(message);
                    Debug.WriteLine(error.ToString());
                }
            }
            finally
            {
                if (pdfBook != null) pdfBook.Dispose();
                if (pending == operation) pending = null;
                operation.Dispose();
            }
        }

        async Task<PdfBook> LoadPdfAsync(string path, CancellationToken cancel)
        {
            string password = null;
            while (true)
            {
                try { return await PdfBook.LoadAsync(path, password, cancel); }
                catch (PdfPasswordException)
                {
                    cancel.ThrowIfCancellationRequested();
                    password = AskPassword(password != null);
                    if (password == null) return null;
                }
            }
        }

        string AskPassword(bool retry)
        {
            var input = new PasswordBox { Margin = new Thickness(0, 12, 0, 17), Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
            var ok = new Button { Content = "打开", IsDefault = true, MinWidth = 70, Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 70 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var content = new StackPanel { Margin = new Thickness(22) };
            content.Children.Add(new TextBlock { Text = retry ? "密码不正确，请重试。" : "请输入 PDF 的打开密码。" });
            content.Children.Add(input);
            content.Children.Add(buttons);
            var prompt = new Window
            {
                Title = "PDF 密码", Owner = window, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 350, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, Content = content, FontFamily = window.FontFamily
            };
            ok.Click += (sender, args) => prompt.DialogResult = true;
            prompt.Loaded += (sender, args) => input.Focus();
            return prompt.ShowDialog() == true ? input.Password : null;
        }

        void ShowDocument(string name, string path, PdfBook pdfBook, FlowDocument wordDocument, WordBook book, DateTime timestamp)
        {
            ResetNavigation(wordDocument);
            pdfWheel.Stop();
            wordWheel.Stop();
            if (pdf != null)
            {
                pdf.Dispose();
                pdf = null;
            }
            pdfScroll.Content = null;
            wordViewport = null;
            LoadEditor(name, path, wordDocument, book, timestamp);
            SetVisible("FileIdentity", true);
            SetVisible("Welcome", false);
            UpdateWindowWidth();
            SetVisible("Notice", false);
            SetVisible("ReaderTools", true);
            SetVisible("PdfScroll", pdfBook != null);
            SetVisible("PageTools", pdfBook != null);
            SetVisible("WordScroll", wordDocument != null);
            ResetWritingTools(wordDocument, book);
            SetVisible("WordMode", wordDocument != null);
            SetVisible("ExportPdfButton", wordDocument != null);

            if (pdfBook != null)
            {
                fitPdf = true;
                window.UpdateLayout();
                pdf = new PdfView(pdfBook, pdfScroll);
                pdf.PageError += Notice;
                pdf.ViewportChanged += args =>
                {
                    if (fitPdf && args.ViewportWidthChange != 0)
                    {
                        pdfWheel.Stop();
                        pdf.ApplyScale(pdf.FitScale, true);
                    }
                    UpdateIndicators();
                };
                fitWidth.Content = "适应宽度";
                Find<TextBlock>("PageTotal").Text = "/ " + pdf.PageCount;
                Keyboard.Focus(pdfScroll);
            }
            else
            {
                window.UpdateLayout();
                wordViewport = FindVisualChild<ScrollViewer>(wordScroll);
                if (book != null) book.CaptureOriginal(wordDocument);
                if (wordViewport != null) wordViewport.ScrollToTop();
                fitWidth.Content = "重置缩放";
                UpdateFormat();
                RefreshDocumentInfo();
                Keyboard.Focus(wordScroll);
            }
            UpdateIndicators();
        }

        static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                var match = child as T ?? FindVisualChild<T>(child);
                if (match != null) return match;
            }
            return null;
        }

        void OnDragOver(object sender, DragEventArgs args)
        {
            if (!args.Data.GetDataPresent(DataFormats.FileDrop)) return;
            bool canOpen = DroppedDocument(args) != null;
            args.Effects = canOpen ? DragDropEffects.Copy : DragDropEffects.None;
            SetVisible("DropCue", canOpen);
            args.Handled = true;
        }

        void OnDrop(object sender, DragEventArgs args)
        {
            if (!args.Data.GetDataPresent(DataFormats.FileDrop)) return;
            SetVisible("DropCue", false);
            string file = DroppedDocument(args);
            if (file != null) OpenFromUi(file);
            args.Handled = true;
        }

        static string DroppedDocument(DragEventArgs args)
        {
            var files = args.Data.GetData(DataFormats.FileDrop, false) as string[];
            return files == null ? null : files.FirstOrDefault(Supported);
        }

        void Navigate(int offset)
        {
            if (pdf == null) return;
            pdfWheel.Stop();
            pdf.GoToPage(pdf.CurrentPage + offset);
            Keyboard.Focus(pdfScroll);
            UpdateIndicators();
        }

        void OnPageKey(object sender, KeyEventArgs args)
        {
            if (pdf == null) return;
            if (args.Key == Key.Enter || args.Key == Key.Escape)
            {
                int page;
                if (args.Key == Key.Enter && Int32.TryParse(pageNumber.Text, out page))
                {
                    pdfWheel.Stop();
                    pdf.GoToPage(page);
                }
                Keyboard.Focus(pdfScroll);
                UpdateIndicators();
                args.Handled = true;
            }
        }

        void OnWindowKey(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None)
            {
                ToggleMode();
                args.Handled = true;
                return;
            }
            if (WritingToolKey(args))
            {
                args.Handled = true;
                return;
            }
            if (HandleSearchKey(args))
            {
                args.Handled = true;
                return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            switch (args.Key)
            {
                case Key.N: NewDocument(); break;
                case Key.P:
                    if (!HasWord && pdf == null) return;
                    PrintCurrent();
                    break;
                case Key.E:
                    if (!HasWord || (Keyboard.Modifiers & ModifierKeys.Shift) == 0) return;
                    ExportPdf();
                    break;
                case Key.S:
                    if (!HasWord) return;
                    SaveDocument((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                    break;
                case Key.H:
                    if (!Editing) return;
                    OpenReplace();
                    break;
                case Key.O: ChooseFile(); break;
                case Key.OemPlus: case Key.Add: ChangeZoom(1); break;
                case Key.OemMinus: case Key.Subtract: ChangeZoom(-1); break;
                case Key.D0: case Key.NumPad0: ResetZoom(); break;
                default: return;
            }
            args.Handled = true;
        }

        void OnZoomWheel(object sender, MouseWheelEventArgs args)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            if (args.Delta != 0) ChangeZoom(Math.Sign(args.Delta));
            args.Handled = true;
        }

        void ChangeZoom(int direction)
        {
            if (pdf != null)
            {
                pdfWheel.Stop();
                fitPdf = false;
                double value = pdf.Scale * Math.Pow(1.16, direction);
                pdf.ApplyScale(Math.Max(.1, Math.Min(3, value)), true);
            }
            else if (HasWord)
            {
                wordWheel.Stop();
                SetWordZoom(Math.Max(60, Math.Min(200, wordZoom + 10 * direction)));
            }
            UpdateIndicators();
        }

        void ResetZoom()
        {
            if (pdf != null)
            {
                pdfWheel.Stop();
                fitPdf = true;
                pdf.ApplyScale(pdf.FitScale, true);
            }
            else if (HasWord)
            {
                wordWheel.Stop();
                SetWordZoom(100);
            }
            UpdateIndicators();
        }

        void UpdateIndicators()
        {
            if (pdf == null && !HasWord) return;
            double zoom;
            ScrollViewer viewport;
            if (pdf != null)
            {
                int page = pdf.CurrentPage;
                if (!pageNumber.IsKeyboardFocused) pageNumber.Text = page.ToString(CultureInfo.CurrentCulture);
                previous.IsEnabled = page > 1;
                next.IsEnabled = page < pdf.PageCount;
                zoom = pdf.Scale * 100;
                viewport = pdfScroll;
                zoomOut.IsEnabled = zoom > 10.05;
                zoomIn.IsEnabled = zoom < 299.95;
            }
            else
            {
                zoom = wordZoom;
                viewport = wordViewport;
                zoomOut.IsEnabled = zoom > 60;
                zoomIn.IsEnabled = zoom < 200;
            }
            Find<TextBlock>("ZoomValue").Text = Math.Round(zoom) + "%";
            double progress = viewport == null || viewport.ScrollableHeight <= 0 ? 0
                : viewport.VerticalOffset / viewport.ScrollableHeight * 100;
            Find<ProgressBar>("ReadingProgress").Value = progress;
            Find<TextBlock>("ProgressText").Text = Math.Round(progress) + "%";
        }
    }

    sealed class SmoothScroll
    {
        readonly Func<ScrollViewer> viewport;
        readonly DispatcherTimer timer;
        readonly Stopwatch clock = new Stopwatch();
        double start, target;

        public SmoothScroll(UIElement scope, Func<ScrollViewer> viewport)
        {
            this.viewport = viewport;
            timer = new DispatcherTimer(DispatcherPriority.Render, scope.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            timer.Tick += OnTick;
            scope.PreviewMouseWheel += OnWheel;
            scope.PreviewMouseDown += (sender, args) => Stop();
            scope.PreviewKeyDown += (sender, args) => Stop();
        }

        void OnWheel(object sender, MouseWheelEventArgs args)
        {
            var scroll = viewport();
            if (scroll == null || scroll.ScrollableHeight <= 0 || args.Delta == 0) return;
            start = scroll.VerticalOffset;
            double basis = timer.IsEnabled ? target : start;
            double lines = SystemParameters.WheelScrollLines;
            double amount = lines < 0 ? scroll.ViewportHeight : lines * 33;
            target = Math.Max(0, Math.Min(scroll.ScrollableHeight, basis - args.Delta * amount / 120));
            clock.Restart();
            timer.Start();
            args.Handled = true;
        }

        void OnTick(object sender, EventArgs args)
        {
            var scroll = viewport();
            if (scroll == null) { Stop(); return; }
            double fraction = Math.Min(1, clock.Elapsed.TotalMilliseconds / 155);
            double eased = 1 - Math.Pow(1 - fraction, 3);
            scroll.ScrollToVerticalOffset(start + (target - start) * eased);
            if (fraction >= 1) Stop();
        }

        public void Stop()
        {
            timer.Stop();
            clock.Reset();
        }
    }
}

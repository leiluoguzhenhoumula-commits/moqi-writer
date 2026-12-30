using System;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Moqi
{
    enum PreviewAction { Apply, Print, Export }

    sealed class PagePreview
    {
        readonly Window dialog;
        readonly FlowDocument document;
        readonly PdfBook pdf;
        readonly ComboBox size, orientation, preset, numberPosition, pattern;
        readonly TextBox top, bottom, left, right, header, footer, start, pageInput;
        readonly Image paper;
        readonly ScrollViewer scroll;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        readonly Thickness[] presets = { new Thickness(25.4), new Thickness(12.7), new Thickness(19.1, 25.4, 19.1, 25.4),
            new Thickness(38.1, 25.4, 38.1, 25.4) };
        PrintPages pages;
        int current;
        bool loading, fit = true;
        double scale = 1;
        internal PageLayout Settings { get; private set; }
        internal PreviewAction Action { get; private set; }
        internal int PageCount { get { return pages.PageCount; } }

        T Find<T>(string name) { return (T)dialog.FindName(name); }

        internal PagePreview(Window owner, string title, PageLayout initial, byte[] snapshot, PdfBook pdf)
        {
            this.pdf = pdf;
            if (snapshot != null) document = WordBook.ForPrint(snapshot);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PagePreview.xaml"))
                dialog = (Window)XamlReader.Load(stream);
            dialog.Owner = owner;
            dialog.Resources.MergedDictionaries.Add(owner.Resources);
            dialog.Width = Math.Min(dialog.Width, SystemParameters.WorkArea.Width - 25);
            dialog.Height = Math.Min(dialog.Height, SystemParameters.WorkArea.Height - 25);
            Find<TextBlock>("DocumentTitle").Text = title;
            Find<TextBlock>("LayoutHint").Text = pdf == null
                ? "应用到全文后，按 Ctrl+S 保存到文档。"
                : "仅用于本次打印，不修改 PDF 原件。";
            Find<Button>("Export").Visibility = pdf == null ? Visibility.Visible : Visibility.Collapsed;
            size = Find<ComboBox>("PaperSize");
            orientation = Find<ComboBox>("Orientation");
            preset = Find<ComboBox>("MarginPreset");
            numberPosition = Find<ComboBox>("NumberPosition");
            pattern = Find<ComboBox>("NumberStyle");
            top = Find<TextBox>("TopMargin");
            bottom = Find<TextBox>("BottomMargin");
            left = Find<TextBox>("LeftMargin");
            right = Find<TextBox>("RightMargin");
            header = Find<TextBox>("Header");
            footer = Find<TextBox>("Footer");
            start = Find<TextBox>("StartNumber");
            pageInput = Find<TextBox>("PreviewPage");
            paper = Find<Image>("PaperView");
            scroll = Find<ScrollViewer>("PreviewScroll");
            foreach (var item in Paper.Supported) size.Items.Add(item);
            if (!size.Items.Contains(initial.PaperSize)) size.Items.Add(initial.PaperSize);
            orientation.ItemsSource = new[] { "纵向", "横向" };
            preset.ItemsSource = new[] { "普通    四边 25.4", "窄    四边 12.7", "适中    左右 19.1", "宽    左右 38.1", "自定义" };
            numberPosition.ItemsSource = new[] { "不显示页码", "页脚右侧", "页脚居中", "页眉右侧" };
            pattern.ItemsSource = new[] { "第 1 页", "1 / 总页数", "1" };
            foreach (var input in new[] { top, bottom, left, right, header, footer, start })
                input.TextChanged += (sender, args) => QueuePreview();
            foreach (var choice in new[] { size, orientation, numberPosition, pattern })
                choice.SelectionChanged += (sender, args) => QueuePreview();
            preset.SelectionChanged += (sender, args) =>
            {
                if (loading || preset.SelectedIndex < 0 || preset.SelectedIndex >= presets.Length) return;
                loading = true;
                FillMargins(presets[preset.SelectedIndex]);
                loading = false;
                QueuePreview();
            };
            timer.Tick += (sender, args) => Refresh();
            dialog.Loaded += (sender, args) => Refresh();
            dialog.Closed += (sender, args) => timer.Stop();
            scroll.SizeChanged += (sender, args) => Resize();
            scroll.PreviewMouseWheel += (sender, args) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Zoom(args.Delta > 0 ? 1 : -1);
                else if (fit) Go(current + (args.Delta > 0 ? -1 : 1));
                else return;
                args.Handled = true;
            };
            Find<Button>("BackPage").Click += (sender, args) => Go(current - 1);
            Find<Button>("NextPage").Click += (sender, args) => Go(current + 1);
            Find<Button>("FitPage").Click += (sender, args) => { fit = true; Resize(); };
            Find<Button>("Larger").Click += (sender, args) => Zoom(1);
            Find<Button>("Smaller").Click += (sender, args) => Zoom(-1);
            Find<Button>("ResetSettings").Click += (sender, args) =>
            {
                var defaults = new PageLayout();
                if (pdf != null) defaults.Margins = new Thickness(10);
                Fill(defaults);
                Refresh();
            };
            Find<Button>("Apply").Click += (sender, args) => Finish(PreviewAction.Apply);
            Find<Button>("Export").Click += (sender, args) => Finish(PreviewAction.Export);
            Find<Button>("Print").Click += (sender, args) => Finish(PreviewAction.Print);
            pageInput.GotKeyboardFocus += (sender, args) => pageInput.SelectAll();
            pageInput.LostKeyboardFocus += (sender, args) => Jump();
            dialog.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.PageDown) Go(current + 1);
                else if (args.Key == Key.PageUp) Go(current - 1);
                else if (args.Key == Key.Enter && pageInput.IsKeyboardFocused) Jump();
                else if (args.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control) Finish(PreviewAction.Print);
                else return;
                args.Handled = true;
            };
            Fill(initial);
        }

        internal void UseTemporarySettings()
        {
            Find<Button>("Apply").Visibility = Visibility.Collapsed;
            Find<TextBlock>("LayoutHint").Text = "只读模式下，设置仅用于本次打印或导出。";
        }

        internal bool Show() { return dialog.ShowDialog() == true; }

        void Fill(PageLayout layout)
        {
            loading = true;
            size.SelectedItem = layout.PaperSize;
            orientation.SelectedIndex = layout.Landscape ? 1 : 0;
            FillMargins(layout.Margins);
            header.Text = layout.Header;
            footer.Text = layout.Footer;
            numberPosition.SelectedIndex = (int)layout.Location;
            pattern.SelectedIndex = (int)layout.Format;
            start.Text = layout.Start.ToString();
            loading = false;
        }

        static string Mm(double value) { return value.ToString("0.#", CultureInfo.InvariantCulture); }

        void FillMargins(Thickness p)
        {
            left.Text = Mm(p.Left);
            right.Text = Mm(p.Right);
            top.Text = Mm(p.Top);
            bottom.Text = Mm(p.Bottom);
        }

        static double MarginValue(TextBox input)
        {
            double mm;
            if (!Double.TryParse(input.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out mm) || mm < 0 || mm > 999 || Math.Round(mm, 1) != mm)
                throw new InvalidOperationException("页边距请填写非负毫米数，最多保留一位小数。");
            return mm;
        }

        PageLayout Read()
        {
            var layout = new PageLayout
            {
                PaperSize = (Paper)size.SelectedItem,
                Landscape = orientation.SelectedIndex == 1,
                Margins = new Thickness(MarginValue(left), MarginValue(top), MarginValue(right), MarginValue(bottom)),
                Header = header.Text,
                Footer = footer.Text,
                Location = (NumberLocation)numberPosition.SelectedIndex,
                Format = (NumberFormat)pattern.SelectedIndex
            };
            int selected = Array.IndexOf(presets, layout.Margins);
            loading = true;
            preset.SelectedIndex = selected == -1 ? presets.Length : selected;
            loading = false;
            if (layout.Location != NumberLocation.None && layout.Format != NumberFormat.Fraction)
            {
                if (!Int32.TryParse(start.Text, out layout.Start) || layout.Start < 1 || layout.Start > 9999)
                    throw new InvalidOperationException("起始页码请填写 1 到 9999 之间的整数。");
            }
            layout.Validate();
            return layout;
        }

        void QueuePreview()
        {
            if (loading) return;
            timer.Stop();
            timer.Start();
        }

        void Refresh()
        {
            timer.Stop();
            Find<FrameworkElement>("NumberOptions").IsEnabled = numberPosition.SelectedIndex > 0;
            start.IsEnabled = pattern.SelectedIndex != (int)NumberFormat.Fraction;
            start.ToolTip = start.IsEnabled ? "起始页码" : "显示总页数时从第 1 页开始";
            if (!start.IsEnabled && start.Text != "1")
            {
                loading = true;
                start.Text = "1";
                loading = false;
            }
            try
            {
                Settings = Read();
                pages = new PrintPages(document, pdf, Settings, 1, Int32.MaxValue);
                Find<TextBlock>("PaperSummary").Text = Settings.PaperSize.Name + "  ·  " +
                    (Settings.Landscape ? "横向" : "纵向") + "  ·  共 " + pages.PageCount + " 页";
                Find<Border>("ErrorBox").Visibility = Visibility.Collapsed;
                foreach (var name in new[] { "Print", "Export", "Apply" }) Find<Button>(name).IsEnabled = true;
                Go(current);
            }
            catch (Exception error) { Invalid(error); }
        }

        void Invalid(Exception error)
        {
            pages = null;
            paper.Source = null;
            Find<TextBlock>("PaperSummary").Text = "请检查页面设置";
            Find<TextBlock>("LayoutError").Text = error.Message;
            Find<Border>("ErrorBox").Visibility = Visibility.Visible;
            Find<TextBlock>("PageTotal").Text = "/ —";
            foreach (var name in new[] { "Print", "Export", "Apply", "BackPage", "NextPage" }) Find<Button>(name).IsEnabled = false;
        }

        void Finish(PreviewAction action)
        {
            if (timer.IsEnabled) Refresh();
            if (pages == null) return;
            Action = action;
            dialog.DialogResult = true;
        }

        void Jump()
        {
            int page;
            Go(Int32.TryParse(pageInput.Text, out page) && page > 0 ? page - 1 : current);
        }

        void Go(int index)
        {
            if (pages == null) return;
            current = Math.Max(0, Math.Min(pages.PageCount - 1, index));
            try
            {
                using (var page = pages.GetPage(current))
                {
                    double ratio = Math.Min(1.75, 2400 / Math.Max(page.Size.Width, page.Size.Height));
                    var image = new RenderTargetBitmap((int)Math.Ceiling(page.Size.Width * ratio),
                        (int)Math.Ceiling(page.Size.Height * ratio), 96 * ratio, 96 * ratio, PixelFormats.Pbgra32);
                    image.Render(page.Visual);
                    image.Freeze();
                    paper.Source = image;
                }
                Resize();
                scroll.ScrollToTop();
                pageInput.Text = (current + 1).ToString();
                Find<TextBlock>("PageTotal").Text = "/ " + pages.PageCount;
                Find<Button>("BackPage").IsEnabled = current > 0;
                Find<Button>("NextPage").IsEnabled = current < pages.PageCount - 1;
            }
            catch (Exception error) { Invalid(error); }
        }

        void Zoom(int direction)
        {
            fit = false;
            scale = Math.Max(.15, Math.Min(2.5, scale * (direction > 0 ? 1.25 : .8)));
            Resize();
        }

        void Resize()
        {
            if (pages == null || scroll.ActualWidth <= 0 || scroll.ActualHeight <= 0) return;
            var sheet = pages.PageSize;
            if (fit) scale = Math.Max(.05, Math.Min((scroll.ActualWidth - 50) / sheet.Width, (scroll.ActualHeight - 50) / sheet.Height));
            paper.Width = sheet.Width * scale;
            paper.Height = sheet.Height * scale;
            Find<TextBlock>("ScaleLabel").Text = Math.Round(scale * 100) + "%";
        }
    }
}

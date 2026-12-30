using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Moqi
{
    sealed partial class Reader
    {
        readonly DispatcherTimer editorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
        WordBook originalBook;
        string documentName, documentPath;
        DateTime openedAt;
        bool modified, settingDocument, updatingFormat, replacing, saveCopy;
        int editRevision, characterCount;
        double wordZoom = 100;
        ComboBox paragraphStyle, fontChoice, pointSize;

        bool HasWord { get { return wordScroll.Visibility == Visibility.Visible; } }
        bool Editing { get { return HasWord && !wordScroll.IsReadOnly; } }
        bool OpenReadOnly { get { return Find<RadioButton>("HomeReadOnly").IsChecked == true; } }
        const string ReadOnlySaveHint = "当前为只读，按 F6 切换为可写后即可保存。";

        void InitializeEditor()
        {
            Find<Button>("NewButton").Click += (sender, args) => NewDocument();
            Find<Button>("NewBlank").Click += (sender, args) => NewDocument();
            Find<Button>("SaveButton").Click += (sender, args) => SaveDocument(false);
            Find<Button>("SaveAsButton").Click += (sender, args) => SaveDocument(true);
            Find<RadioButton>("HomeReadOnly").Checked += (sender, args) => UpdateHomeMode();
            Find<RadioButton>("HomeWritable").Checked += (sender, args) => UpdateHomeMode();
            UpdateHomeMode();
            Find<Button>("ModeButton").Click += (sender, args) => ToggleMode();
            window.Closing += (sender, args) =>
            {
                if (printing)
                {
                    args.Cancel = true;
                    Notice("正在打印或导出，请完成后再关闭窗口。");
                    return;
                }
                args.Cancel = !ConfirmChanges();
                closeConfirmed = !args.Cancel;
            };
            window.Closed += (sender, args) => editorTimer.Stop();
            wordScroll.TextChanged += OnDocumentChanged;
            CommandManager.AddPreviewExecutedHandler(wordScroll, OnEnterHeading);
            wordScroll.SelectionChanged += (sender, args) => UpdateFormat();
            editorTimer.Tick += (sender, args) => RefreshDocumentInfo();

            BindEdit("UndoButton", ApplicationCommands.Undo);
            BindEdit("RedoButton", ApplicationCommands.Redo);
            BindEdit("Bold", EditingCommands.ToggleBold);
            BindEdit("Italic", EditingCommands.ToggleItalic);
            BindEdit("Underline", EditingCommands.ToggleUnderline);
            BindEdit("LeftAlign", EditingCommands.AlignLeft);
            BindEdit("CenterAlign", EditingCommands.AlignCenter);
            BindEdit("RightAlign", EditingCommands.AlignRight);
            BindEdit("Justify", EditingCommands.AlignJustify);
            BindEdit("Bullets", EditingCommands.ToggleBullets);
            BindEdit("Numbering", EditingCommands.ToggleNumbering);
            Find<Button>("InsertImage").Click += (sender, args) => PictureMenu();
            Find<Button>("InsertTable").Click += (sender, args) => ShowTableMenu();
            Find<Button>("ParagraphOptions").Click += (sender, args) => ShowParagraphMenu();
            Find<Button>("TextColor").Click += (sender, args) => ShowColorMenu();

            paragraphStyle = Find<ComboBox>("ParagraphStyle");
            fontChoice = Find<ComboBox>("FontChoice");
            pointSize = Find<ComboBox>("PointSize");
            paragraphStyle.ItemsSource = new[] { "正文", "标题 1", "标题 2", "标题 3" };
            fontChoice.ItemsSource = new[] { "微软雅黑", "宋体", "黑体", "楷体", "仿宋", "等线",
                "Arial", "Calibri", "Georgia", "Times New Roman", "Consolas", "Segoe UI" };
            pointSize.ItemsSource = new double[] { 8, 9, 10, 10.5, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 26, 28, 32, 36, 42, 48, 54, 60 };
            paragraphStyle.SelectionChanged += (sender, args) =>
            {
                if (!updatingFormat && paragraphStyle.SelectedIndex >= 0) ApplyParagraphStyle(paragraphStyle.SelectedIndex);
            };
            fontChoice.SelectionChanged += (sender, args) =>
            {
                if (!updatingFormat && fontChoice.SelectedItem != null)
                    FormatSelection(TextElement.FontFamilyProperty, new FontFamily((string)fontChoice.SelectedItem));
            };
            pointSize.SelectionChanged += (sender, args) =>
            {
                if (!updatingFormat && pointSize.SelectedItem != null)
                    FormatSelection(TextElement.FontSizeProperty, (double)pointSize.SelectedItem * 96 / 72);
            };
        }

        void BindEdit(string name, RoutedCommand command)
        {
            var button = Find<Button>(name);
            button.CommandTarget = wordScroll;
            button.Command = command;
            button.Click += (sender, args) => wordScroll.Focus();
        }

        void OnEnterHeading(object sender, ExecutedRoutedEventArgs args)
        {
            if (args.Command != EditingCommands.EnterParagraphBreak || !Editing || !wordScroll.Selection.IsEmpty) return;
            var caret = wordScroll.CaretPosition;
            var paragraph = caret.Paragraph;
            if (!WordHeading.Level(paragraph).HasValue || !(paragraph.Parent is FlowDocument)) return;
            var next = caret.GetNextInsertionPosition(LogicalDirection.Forward);
            if (next != null && next.Paragraph == paragraph) return;
            using (wordScroll.DeclareChangeBlock())
            {
                var body = new Paragraph { Margin = new Thickness(0, 0, 0, 12) };
                wordScroll.Document.Blocks.InsertAfter(paragraph, body);
                wordScroll.CaretPosition = body.ContentStart;
            }
            args.Handled = true;
        }

        void NewDocument()
        {
            if (!ConfirmChanges()) return;
            if (pending != null) pending.Cancel();
            var document = WordBook.EmptyDocument();
            document.Blocks.Add(new Paragraph { Margin = new Thickness(0, 0, 0, 12) });
            ShowDocument("未命名文档", null, null, document, null, DateTime.MinValue);
        }

        void LoadEditor(string name, string path, FlowDocument document, WordBook book, DateTime timestamp)
        {
            settingDocument = true;
            editorTimer.Stop();
            try
            {
                EndDraft();
                saveToFile = false;
                originalBook = book;
                pageLayout = book != null ? book.Layout.Copy() : new PageLayout();
                if (document == null) pageLayout.Margins = new Thickness(10);
                documentName = name;
                documentPath = path;
                openedAt = timestamp;
                saveCopy = path != null && book != null && (!book.IsNativeDocument || !String.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase));
                modified = false;
                wordScroll.Document = document ?? new FlowDocument();
                wordScroll.CaretPosition = wordScroll.Document.ContentStart;
                // New documents, template copies and recovered drafts always start writable.
                bool edit = document != null && (path == null || !OpenReadOnly);
                SetWordZoom(100);
                SetVisible("WordActions", document != null);
                ShowModeControls(edit);
                Find<Button>("SaveButton").Content = saveCopy ? "保存副本" : "保存";
                Find<Button>("SaveButton").ToolTip = saveCopy ? "保存编辑副本  Ctrl+S" : "保存  Ctrl+S";
                UpdateFileName();
            }
            finally { settingDocument = false; }
        }

        void UpdateHomeMode()
        {
            Find<TextBlock>("HomeTitle").Text = OpenReadOnly ? "开始阅读" : "开始写作";
        }

        void ToggleMode()
        {
            if (HasWord) SetEditing(!Editing);
            else if (pdf == null)
            {
                var choice = Find<RadioButton>(OpenReadOnly ? "HomeWritable" : "HomeReadOnly");
                choice.IsChecked = true;
                choice.Focus();
            }
            else Notice("PDF 目前仅支持只读。");
        }

        void ShowModeControls(bool edit)
        {
            wordScroll.IsReadOnly = !edit;
            SetVisible("EditBar", edit);
            SetVisible("SaveActions", edit);
            SetVisible("AutoSaveButton", edit);
            string label = edit ? "切为只读" : "切为可写";
            Find<TextBlock>("ModeButtonLabel").Text = label;
            System.Windows.Automation.AutomationProperties.SetName(Find<Button>("ModeButton"), label);
        }

        void SetEditing(bool edit)
        {
            if (!HasWord) return;
            if (!edit) { CloseReview(); StopBrush(); }
            if (!edit) SetVisible("ReplaceBar", false);
            ShowModeControls(edit);
            Find<RadioButton>(edit ? "HomeWritable" : "HomeReadOnly").IsChecked = true;
            if (edit && Find<TextBlock>("NoticeText").Text == ReadOnlySaveHint) SetVisible("Notice", false);
            if (edit && modified && saveToFile) ScheduleDraft();
            UpdateStatus();
            UpdateFormat();
            wordScroll.Focus();
        }

        void SetWordZoom(double value)
        {
            wordZoom = value;
            wordScroll.LayoutTransform = new ScaleTransform(value / 100, value / 100);
            QueueMarker();
        }

        void MarkModified()
        {
            editRevision++;
            ScheduleDraft();
            if (!modified)
            {
                modified = true;
                UpdateFileName();
                UpdateStatus();
            }
        }

        void OnDocumentChanged(object sender, TextChangedEventArgs args)
        {
            if (settingDocument || !HasWord) return;
            if (!review.HasReview && (args.UndoAction == UndoAction.Redo || args.UndoAction == UndoAction.Undo))
                foreach (var p in WordNavigation.EnumerateParagraphs(wordScroll.Document.Blocks))
                    foreach (var node in ReviewParagraph.Leaves(p.Inlines).OfType<InlineUIContainer>())
                        ObjectFrame.PictureOf(node);
            ReviewTextChanged();
            MarkModified();
            editorTimer.Stop();
            editorTimer.Start();
            if (!SearchVisible || replacing) return;
            CancelSearch();
            wordHit = null;
            QueueMarker();
            wordMatches = null;
            SetSearchStatus(searchInput.Text.Length == 0 ? "输入关键词" : "正在查找…");
        }

        async void RefreshDocumentInfo()
        {
            editorTimer.Stop();
            if (!HasWord || closed) return;
            var document = wordScroll.Document;
            var text = new TextRange(document.ContentStart, document.ContentEnd).Text;
            characterCount = text.Count(ch => !Char.IsWhiteSpace(ch) && !Char.IsLowSurrogate(ch));
            RefreshHeadings(document);
            RefreshReview();
            UpdateStatus();
            if (SearchVisible && !replacing && search == null && wordMatches == null && searchInput.Text.Length != 0)
                await SearchAsync(searchInput.Text, false);
        }

        void UpdateFileName()
        {
            var label = Find<TextBlock>("FileName");
            label.Text = documentName + (modified ? " *" : "");
            label.ToolTip = documentPath ?? documentName;
            window.Title = label.Text + " · 墨栖文档";
        }

        void UpdateStatus()
        {
            string state = !Editing ? "只读" : documentPath == null ? "新文档" : "可写";
            if (modified) state += " · 未保存";
            Find<TextBlock>("WordMode").Text = state + "   ·   " + characterCount.ToString("N0") + " 字符";
            UpdateDraftLabel();
        }

        bool ConfirmChanges()
        {
            if (!modified) return true;
            decidingChanges = true;
            try
            {
                var choice = MessageBox.Show(window, "要保存对“" + documentName + "”的修改吗？\n选择“否”将放弃这次修改及对应的本地草稿。", "墨栖文档",
                    MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
                return choice == MessageBoxResult.No || (choice == MessageBoxResult.Yes && SaveDocument(false));
            }
            finally { decidingChanges = false; }
        }

        bool SaveDocument(bool saveAs)
        {
            if (!HasWord) return false;
            if (!Editing && !decidingChanges) { Notice(ReadOnlySaveHint); return false; }
            string target = documentPath;
            if (!saveAs && !saveCopy && target != null && !modified) return true;
            if (saveAs || saveCopy || target == null)
            {
                var dialog = new SaveFileDialog
                {
                    Title = saveCopy ? "保存编辑副本 · 复杂版式可能有变化" : "保存 Word 文档",
                    Filter = "Word 文档 (*.docx)|*.docx", DefaultExt = ".docx",
                    AddExtension = true, OverwritePrompt = true,
                    FileName = Path.GetFileNameWithoutExtension(documentName) + (saveCopy ? " - 编辑版" : "") + ".docx"
                };
                if (target != null) dialog.InitialDirectory = Path.GetDirectoryName(target);
                if (dialog.ShowDialog(window) != true) return false;
                target = dialog.FileName;
            }
            return SaveTo(target);
        }

        bool SaveTo(string target)
        {
            try
            {
                if (!String.Equals(Path.GetExtension(target), ".docx", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请使用 .docx 扩展名保存文档。");
                if (draft != null && String.Equals(draft.FileName, target, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请选择本地恢复草稿以外的保存位置。");
                bool samePath = String.Equals(documentPath, target, StringComparison.OrdinalIgnoreCase);
                if (samePath && File.GetLastWriteTimeUtc(target) != openedAt)
                    throw new IOException("原文件已在其他位置修改，请用「另存为」保存副本。");
                WordWriter.Save(wordScroll.Document, originalBook, target, pageLayout, samePath ? (DateTime?)openedAt : null, ReviewForSave());
                EndDraft();
                if (!samePath) saveToFile = false;
                openedAt = File.GetLastWriteTimeUtc(target);
                documentPath = target;
                documentName = Path.GetFileName(target);
                saveCopy = false;
                modified = false;
                Find<Button>("SaveButton").Content = "保存";
                Find<Button>("SaveButton").ToolTip = "保存  Ctrl+S";
                SetVisible("Notice", false);
                UpdateFileName();
                UpdateStatus();
                return true;
            }
            catch (Exception error)
            {
                Notice("保存失败，请检查文件是否被占用，或选择「另存为」。" + error.Message);
                return false;
            }
        }

        void FormatSelection(DependencyProperty property, object value)
        {
            if (!Editing) return;
            wordScroll.Focus();
            wordScroll.Selection.ApplyPropertyValue(property, value);
            UpdateFormat();
        }

        void UpdateFormat()
        {
            if (!Editing || settingDocument || updatingFormat || paragraphStyle == null) return;
            updatingFormat = true;
            try
            {
                var selection = wordScroll.Selection;
                var paragraph = selection.Start.Paragraph;
                int? level = WordHeading.Level(paragraph);
                paragraphStyle.SelectedIndex = level.HasValue && level.Value > 2 ? -1 : level.GetValueOrDefault(-1) + 1;
                var family = selection.GetPropertyValue(TextElement.FontFamilyProperty) as FontFamily;
                string face = family == null ? null : family.Source;
                fontChoice.SelectedItem = face == "Microsoft YaHei UI" ? "微软雅黑" : face;
                object size = selection.GetPropertyValue(TextElement.FontSizeProperty);
                pointSize.SelectedItem = size is double ? (object)Math.Round((double)size * .75, 1) : null;
                Find<Border>("ColorChip").Background = selection.GetPropertyValue(TextElement.ForegroundProperty) as Brush;
                object weight = selection.GetPropertyValue(TextElement.FontWeightProperty);
                SetActive("Bold", weight is FontWeight && (FontWeight)weight >= FontWeights.SemiBold);
                SetActive("Italic", FontStyles.Italic.Equals(selection.GetPropertyValue(TextElement.FontStyleProperty)));
                var decorations = selection.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
                SetActive("Underline", decorations != null && decorations.Any(d => d.Location == TextDecorationLocation.Underline));
                var alignment = selection.GetPropertyValue(Block.TextAlignmentProperty);
                SetActive("LeftAlign", TextAlignment.Left.Equals(alignment));
                SetActive("CenterAlign", TextAlignment.Center.Equals(alignment));
                SetActive("RightAlign", TextAlignment.Right.Equals(alignment));
                SetActive("Justify", TextAlignment.Justify.Equals(alignment));
            }
            finally { updatingFormat = false; }
        }

        void SetActive(string button, bool active)
        {
            Find<Button>(button).Background = active ? (Brush)window.Resources["ActiveTool"] : Brushes.Transparent;
        }

        void ApplyParagraphStyle(int index)
        {
            FormatParagraphs(paragraph =>
            {
                WordHeading.SetLevel(paragraph, index == 0 ? (int?)null : index - 1);
                double size = new double[] { 16, 28, 25, 22 }[index];
                var range = new TextRange(paragraph.ContentStart, paragraph.ContentEnd);
                paragraph.FontSize = size;
                paragraph.FontWeight = index == 0 ? FontWeights.Normal : FontWeights.SemiBold;
                paragraph.LineHeight = index == 0 ? 27 : 1.43 * size;
                range.ApplyPropertyValue(TextElement.FontSizeProperty, size);
                range.ApplyPropertyValue(TextElement.FontWeightProperty, paragraph.FontWeight);
            });
        }

        void FormatParagraphs(Action<Paragraph> format)
        {
            if (!Editing) return;
            wordScroll.Focus();
            var selection = wordScroll.Selection;
            var paragraphs = WordNavigation.EnumerateParagraphs(wordScroll.Document.Blocks)
                .Where(p => p.ContentEnd.CompareTo(selection.Start) >= 0 && p.ContentStart.CompareTo(selection.End) <= 0)
                .ToArray();
            using (wordScroll.DeclareChangeBlock())
            {
                foreach (var paragraph in paragraphs) format(paragraph);
            }
            UpdateFormat();
        }

        void ShowParagraphMenu()
        {
            var menu = new ContextMenu { PlacementTarget = Find<Button>("ParagraphOptions"), Placement = PlacementMode.Bottom };
            foreach (var factor in new[] { 1.0, 1.15, 1.25, 1.5, 2.0 })
            {
                var item = new MenuItem { Header = factor + " 倍行距" };
                item.Click += (sender, args) => SetLineSpacing(factor);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var indent = new MenuItem { Header = "首行缩进两字符" };
            var clear = new MenuItem { Header = "取消首行缩进" };
            indent.Click += (sender, args) => SetIndent(true);
            clear.Click += (sender, args) => SetIndent(false);
            menu.Items.Add(indent);
            menu.Items.Add(clear);
            menu.IsOpen = true;
        }

        void SetLineSpacing(double multiple)
        {
            FormatParagraphs(p => p.LineHeight = WordBook.LineUnit(p) * multiple);
        }

        void SetIndent(bool indent)
        {
            FormatParagraphs(p => p.TextIndent = indent ? 2 * (p.Inlines.FirstInline ?? (TextElement)p).FontSize : 0);
        }

        void ShowColorMenu()
        {
            var menu = new ContextMenu { PlacementTarget = Find<Button>("TextColor"), Placement = PlacementMode.Bottom };
            string[] names = { "墨黑", "深灰", "红色", "橙色", "绿色", "蓝色", "紫色" };
            string[] colors = { "#202A25", "#596364", "#B73537", "#B45C13", "#226348", "#2459AC", "#734AB1" };
            for (int i = 0; i < names.Length; i++)
            {
                var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(colors[i]);
                var item = new MenuItem { Header = names[i], Icon = new Border { Background = brush, Width = 13, Height = 13 } };
                item.Click += (sender, args) => FormatSelection(TextElement.ForegroundProperty, brush);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        void ChoosePicture(InlineUIContainer target = null)
        {
            var dialog = new OpenFileDialog { Title = "插入图片", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            if (dialog.ShowDialog(window) != true) return;
            try
            {
                var image = new BitmapImage();
                using (var stream = File.OpenRead(dialog.FileName))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                }
                image.Freeze();
                if (target == null) InsertPicture(image);
                else ReplacePicture(target, image, Math.Min(580, image.Width));
            }
            catch (Exception) { Notice("无法插入这张图片，请检查文件格式。"); }
        }

        void InsertPicture(BitmapSource bitmap)
        {
            wordScroll.Focus();
            bool replace = review.Tracking && !wordScroll.Selection.IsEmpty;
            if (replace) EnsureReview();
            using (wordScroll.DeclareChangeBlock())
            {
                wordScroll.Selection.Text = "";
                if (replace) review.Sync(wordScroll.Document);
                var picture = MakePicture(bitmap, Math.Min(580, bitmap.Width));
                var container = ObjectFrame.Wrap(picture, wordScroll.CaretPosition);
                wordScroll.CaretPosition = container.ElementEnd;
            }
        }

        void ShowTableMenu()
        {
            var menu = new ContextMenu { PlacementTarget = Find<Button>("InsertTable"), Placement = PlacementMode.Bottom };
            var cell = SelectedCell();
            if (cell != null) { TableActions(menu, cell); menu.IsOpen = true; return; }
            for (int columns = 2; columns <= 5; columns++)
            {
                int width = columns;
                var item = new MenuItem { Header = width + " 列" };
                for (int rows = 2; rows <= 10; rows++)
                {
                    int height = rows;
                    var choice = new MenuItem { Header = height + " 行 × " + width + " 列" };
                    choice.Click += (sender, args) => InsertTable(height, width);
                    item.Items.Add(choice);
                }
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        void InsertTable(int rows, int columns)
        {
            wordScroll.Focus();
            if (wordScroll.CaretPosition.Paragraph == null || !(wordScroll.CaretPosition.Paragraph.Parent is FlowDocument))
            {
                Notice("请将光标放在正文段落中，再插入表格。");
                return;
            }
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 8, 0, 12), Tag = "LY:split:" + Guid.NewGuid().ToString("N") };
            var group = new TableRowGroup();
            table.RowGroups.Add(group);
            for (int r = 0; r < rows; r++)
            {
                var row = new TableRow();
                group.Rows.Add(row);
                for (int c = 0; c < columns; c++)
                    row.Cells.Add(EmptyCell());
            }
            using (wordScroll.DeclareChangeBlock())
            {
                var following = wordScroll.CaretPosition.InsertParagraphBreak().Paragraph;
                wordScroll.Document.Blocks.InsertBefore(following, table);
                wordScroll.CaretPosition = group.Rows[0].Cells[0].ContentStart;
            }
        }
    }
}

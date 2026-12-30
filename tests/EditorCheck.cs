using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

static class EditorCheck
{
    const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    static object reader;
    static Window window;
    static RichTextBox editor;

    static T Control<T>(string name) { return (T)window.FindName(name); }
    static object Field(string name) { return reader.GetType().GetField(name, Members).GetValue(reader); }
    static object Call(string name, params object[] args)
    {
        return reader.GetType().GetMethod(name, Members).Invoke(reader, args);
    }
    static void Click(string name)
    {
        var button = Control<Button>(name);
        if (button.Command != null) ((RoutedCommand)button.Command).Execute(null, button.CommandTarget);
        else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
    static void Check(bool result, string name)
    {
        if (!result) throw new Exception(name + "  " + Control<TextBlock>("NoticeText").Text);
        Console.WriteLine("PASS " + name);
    }
    static string Text()
    {
        return new TextRange(editor.Document.ContentStart, editor.Document.ContentEnd).Text;
    }

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        var assembly = Assembly.LoadFrom(args[0]);
        reader = Activator.CreateInstance(assembly.GetType("Moqi.Reader"), true);
        reader.GetType().GetField("recoveryFolder", Members).SetValue(reader, Path.GetDirectoryName(args[1]));
        window = (Window)Field("window");
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -12000;
        editor = Control<RichTextBox>("WordScroll");
        window.Loaded += async (sender, evt) =>
        {
            try
            {
                if (args[2] == "crash")
                {
                    Click("NewBlank");
                    editor.Selection.Text = "未命名的恢复练习";
                    Call("AddNote", 0, 3, "草稿批注");
                    Click("TrackButton");
                    editor.CaretPosition = editor.Document.ContentEnd;
                    editor.Selection.Text = "。";
                    Call("LocateReview", 0, 3);
                    Click("Bold");
                    Click("CenterAlign");
                    Call("AutoSave");
                    Call("ListDrafts");
                    Check(Field("draft") != null && Control<ComboBox>("DraftList").Items.Count == 0,
                        "Live draft excluded from recovery");
                    Environment.Exit(0); // deliberately skip Window.Closed
                }
                await Test(args[1], args[2] == "pdf");
                app.Shutdown(0);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                Environment.Exit(1);
            }
        };
        return app.Run(window);
    }

    static async Task EditPreview(bool reopen)
    {
        await Task.Delay(220);
        var preview = Application.Current.Windows.OfType<Window>().Single(w => w != window);
        try
        {
            preview.Left = -12000;
            var size = (ComboBox)preview.FindName("PaperSize");
            var orientation = (ComboBox)preview.FindName("Orientation");
            var top = (TextBox)preview.FindName("TopMargin");
            var header = (TextBox)preview.FindName("Header");
            var footer = (TextBox)preview.FindName("Footer");
            var number = (ComboBox)preview.FindName("NumberPosition");
            var start = (TextBox)preview.FindName("StartNumber");
            var apply = (Button)preview.FindName("Apply");
            var sheet = (Image)preview.FindName("PaperView");
            Check(sheet.Source != null, "Preview rendered");
            if (editor.IsReadOnly)
            {
                Check(!apply.IsVisible && ((Button)preview.FindName("Export")).IsVisible,
                    "Read-only preview allows export but hides document layout changes");
                header.Text = "仅用于本次输出";
                apply.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return;
            }
            if (reopen)
            {
                Check(size.SelectedIndex == 2 && orientation.SelectedIndex == 1 && top.Text == "16", "Paper and margins persisted");
                Check(header.Text == "观察手册" && footer.Text == "试阅稿" && number.SelectedIndex == 2 && start.Text == "7",
                    "Page fields persisted");
                header.Text = "取消更改";
                return;
            }
            size.SelectedIndex = 2;
            orientation.SelectedIndex = 1;
            top.Text = "180";
            await Task.Delay(400);
            Check(!apply.IsEnabled, "Reject impossible margins");
            top.Text = "16";
            header.Text = "观察手册";
            footer.Text = "试阅稿";
            number.SelectedIndex = 2;
            start.Text = "7";
            await Task.Delay(400);
            Check(apply.IsEnabled && sheet.Width > sheet.Height, "Landscape page rendered");
            apply.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        finally { if (preview.IsVisible) preview.Close(); }
    }

    static System.Collections.IList Marks(string key)
    {
        object state = Field("review");
        return (System.Collections.IList)state.GetType().GetField(key, Members).GetValue(state);
    }

    static void ClickSuggestion(string label)
    {
        var items = Control<StackPanel>("ReviewItems");
        var options = items.Children.OfType<Border>().Select(b => (StackPanel)b.Child)
            .SelectMany(p => p.Children.OfType<WrapPanel>()).SelectMany(p => p.Children.OfType<Button>());
        options.First(b => (string)b.Content == label).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    static async Task CheckWritingTools(string path)
    {
        Click("NewButton");
        var source = new Run("来源") { FontWeight = FontWeights.Bold, FontSize = 24 };
        var target = new Run("目标");
        ((Paragraph)editor.Document.Blocks.FirstBlock).Inlines.Add(source);
        var second = new Paragraph(target);
        editor.Document.Blocks.Add(second);
        editor.Selection.Select(source.ContentStart, source.ContentEnd);
        Click("FormatBrush");
        editor.Selection.Select(target.ContentStart, target.ContentEnd);
        Call("PaintFormat");
        Check(second.Inlines.FirstInline.FontWeight == FontWeights.Bold && second.Inlines.FirstInline.FontSize == 24,
            "Format brush applies style and size");
        editor.Undo();
        Check(second.Inlines.FirstInline.FontWeight != FontWeights.Bold, "Undo brush in one step");
        Check((bool)Call("SaveTo", path), "Save brush test");

        Click("NewButton");
        const string initial = "报告：今天晴朗。Hello speling 再接再励";
        const string final = "报告：后天多云。Hello spelling 再接再厉";
        editor.Selection.Text = initial;
        Call("AddNote", 3, 4, "核对天气");
        Check(editor.Selection.Text == "今天晴朗", "Comment selects original range");
        Click("TrackButton");
        editor.Selection.Text = "后天多云";
        Click("SpellingButton");
        ClickSuggestion("spelling");
        ClickSuggestion("再接再厉");
        Check(Text().Trim() == final && Marks("Changes").Count == 3, "Track English and Chinese corrections");
        Check((bool)Call("SaveTo", path), "Save review");
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
        {
            var doc = XElement.Load(zip.GetEntry("word/document.xml").Open());
            var notes = XElement.Load(zip.GetEntry("word/comments.xml").Open());
            Check(notes.Value == "核对天气" && doc.Descendants(w + "commentRangeStart").Count() == 1 &&
                doc.Descendants(w + "commentReference").Count() == 1 && doc.Descendants(w + "ins").Any() &&
                doc.Descendants(w + "delText").Any(t => t.Value == "今天晴朗"), "Native Word review markup");
        }
        await (Task)Call("OpenAsync", path);
        Check(Marks("Changes").Count == 3 && Marks("Comments").Count == 1, "Reload changes and comment");
        Call("ResolveChanges", null, true);
        Check(Text().Trim() == initial && Marks("Changes").Count == 0, "Reject all restores earlier text");
        string copy = Path.ChangeExtension(path, ".copy.docx");
        Check((bool)Call("SaveTo", copy), "Save rejection separately");
        await (Task)Call("OpenAsync", path);
        Call("ResolveChanges", Marks("Changes")[0], false);
        Check(Marks("Changes").Count == 2, "Accept one change");
        Call("ResolveChanges", null, false);
        Check(Text().Trim() == final && Marks("Changes").Count == 0, "Accept remaining changes");
        reader.GetType().GetField("templateFolder", Members).SetValue(reader, Path.GetDirectoryName(path));
        Call("WriteTemplate", "personal");
        Check((bool)Call("SaveTo", path), "Save accepted version");
        await (Task)Call("OpenTemplateAsync", Path.Combine(Path.GetDirectoryName(path), "personal.docx"));
        Check(Text().Trim() == final && Field("documentPath") == null && Marks("Comments").Count == 0,
            "Personal template gives independent clean copy");
        Call("NewFromTemplate", "会议纪要");
        Check(Text().Contains("行动清单") && editor.Document.Blocks.OfType<Table>().Any(), "Built-in meeting template");

        Click("NewButton");
        var first = (Paragraph)editor.Document.Blocks.FirstBlock;
        first.Inlines.Add(new Run("首段末尾"));
        var blank = new Paragraph();
        editor.Document.Blocks.Add(blank);
        editor.Document.Blocks.Add(new Paragraph(new Run("下一段")));
        editor.CaretPosition = blank.ContentStart;
        Call("AddNote", 4, 0, "空行");
        Click("TrackButton");
        Call("LocateReview", 2, 2);
        editor.Selection.Text = "";
        Call("LocateReview", 2, 0);
        editor.Selection.Text = "这是";
        Check((bool)Call("SaveTo", path), "Save adjacent paragraph changes");
        await (Task)Call("OpenAsync", path);
        var blocks = editor.Document.Blocks.OfType<Paragraph>().ToArray();
        var note = Marks("Comments")[0];
        Check(note.GetType().GetField("Anchor", Members).GetValue(note) == blocks[1], "Empty paragraph keeps comment");
        Call("ResolveChanges", null, true);
        Check(new TextRange(blocks[0].ContentStart, blocks[0].ContentEnd).Text == "首段末尾" &&
            new TextRange(blocks[2].ContentStart, blocks[2].ContentEnd).Text == "下一段", "Restore paragraph end deletion");
        Check((bool)Call("SaveTo", path), "Save restored paragraphs");
    }

    static async Task CheckFormatAndGrammar(string path)
    {
        Click("NewButton");
        const string original = "工作汇报。通过这次培训，使我们取得了进步。小明跑的很快。到场的有大约五十人左右。";
        const string corrected = "工作汇报。通过这次培训，我们取得了进步。小明跑得很快。到场的有大约五十人。";
        editor.Selection.Text = original;
        Click("TrackButton");
        Call("LocateReview", 0, 4);
        Click("Bold");
        Check(Marks("Formats").Count == 1, "Track bold");
        editor.Undo();
        Check(Marks("Formats").Count == 0, "Undo removes format revision");
        editor.Redo();
        Control<ComboBox>("FontChoice").SelectedItem = "宋体";
        Control<ComboBox>("PointSize").SelectedItem = 16.0;
        Click("CenterAlign");
        Call("SetIndent", true);
        Call("SetLineSpacing", 2.0);
        Click("GrammarButton");
        Check(Control<StackPanel>("ReviewItems").Children.Count == 3, "Locate Chinese grammar issues");
        ClickSuggestion("删除「使」");
        ClickSuggestion("改为「得」");
        ClickSuggestion("删除「左右」");
        Check(Text().Trim() == corrected && Marks("Changes").Count == 3 && Marks("Formats").Count == 2,
            "Corrections coexist with font and paragraph revisions");
        Check(Control<StackPanel>("ReviewItems").Children.Count == 0, "Recheck after grammar corrections");
        var settings = EditPreview(false);
        Click("PageSettingsButton");
        await settings;
        Check((bool)Call("SaveTo", path), "Save revised layout");
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
        {
            var xml = XElement.Load(zip.GetEntry("word/document.xml").Open());
            Check(xml.Descendants(w + "rPrChange").Any() && xml.Descendants(w + "pPrChange").Any() &&
                xml.Descendants(w + "sectPrChange").Any(), "Native character, paragraph and section revision markup");
        }
        await (Task)Call("OpenAsync", path);
        Check(Marks("Formats").Count == 2 && Marks("Changes").Count == 3, "Reload font, paragraph and grammar edits");
        Call("ResolveChanges", null, true);
        var copy = Path.ChangeExtension(path, ".copy.docx");
        Check((bool)Call("SaveTo", copy), "Save rejected changes");
        await (Task)Call("OpenAsync", copy);
        var p = (Paragraph)editor.Document.Blocks.FirstBlock;
        var layout = Field("pageLayout");
        Check(Text().Trim() == original && p.Inlines.FirstInline.FontWeight == FontWeights.Normal &&
            p.TextAlignment == TextAlignment.Left && p.TextIndent == 0 && Math.Abs(p.LineHeight - 27) < .1 &&
            !(bool)layout.GetType().GetField("Landscape", Members).GetValue(layout) &&
            (string)layout.GetType().GetField("Header", Members).GetValue(layout) == "",
            "Rejected text, font, spacing, alignment, margins and header remain restored");
        await (Task)Call("OpenAsync", path);
        Call("ResolveChanges", Marks("Formats")[0], false);
        Check(Marks("Formats").Count == 1 && Marks("Changes").Count == 3, "Accept one format change independently");
        Call("ResolveChanges", null, false);
        Check((bool)Call("SaveTo", path), "Save accepted layout and edits");
        await (Task)Call("OpenAsync", path);
        p = (Paragraph)editor.Document.Blocks.FirstBlock;
        Check(Text().Trim() == corrected && Marks("Formats").Count == 0 && Marks("Changes").Count == 0 &&
            p.TextAlignment == TextAlignment.Center && p.Inlines.FirstInline.FontWeight == FontWeights.Bold &&
            p.Inlines.FirstInline.FontFamily.Source == "宋体", "Accepted text and formatting survive reload");
    }

    static TableCell Cell(int row, int column)
    {
        return editor.Document.Blocks.OfType<Table>().Single().RowGroups[0].Rows[row].Cells[column];
    }

    static TextRange CellText(int row, int column)
    {
        var p = Cell(row, column).Blocks.FirstBlock;
        return new TextRange(p.ContentStart, p.ContentEnd);
    }

    static InlineUIContainer Photo()
    {
        return editor.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<InlineUIContainer>()).FirstOrDefault();
    }

    static async Task CheckObjectsAndContext(string path)
    {
        Click("NewButton");
        editor.Selection.Text = "表格前后";
        Click("TrackButton");
        Call("LocateReview", 2, 0);
        Call("InsertTable", 2, 3);
        Check(Marks("Objects").Count == 1, "New blank table recorded");
        Call("ResolveChanges", null, true);
        Check(Text().Trim() == "表格前后" && editor.Document.Blocks.OfType<Table>().Count() == 0,
            "Reject table restores original paragraph");
        Call("LocateReview", 2, 0);
        Call("InsertTable", 2, 3);
        CellText(0, 1).Text = "原始列";
        CellText(1, 1).Text = "第二行";
        CellText(1, 2).Text = "将修改";
        Call("ResolveChanges", null, false);
        Call("ChangeTable", Cell(0, 1), "removeCol");
        editor.Undo();
        Check(Marks("Objects").Count == 0 && CellText(1, 1).Text == "第二行", "Undo column deletion");
        editor.Redo();
        Check(Marks("Objects").Count == 1 && Marks("Changes").Count == 0, "Column removal tracked as structure");
        CellText(1, 1).Text = "单独修改";
        Call("LocateReview", 0, 0);
        var bitmap = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr32, null, new byte[8], 8);
        Call("InsertPicture", bitmap);
        Check(Marks("Objects").Count == 2, "Image insertion tracked");
        Check((bool)Call("SaveTo", path), "Save structure edits");
        await (Task)Call("OpenAsync", path);
        Check(Marks("Objects").Count == 2 && Photo() != null, "Reopen object history");
        var tableChange = Marks("Objects").Cast<object>().Single(m =>
            (string)m.GetType().GetProperty("Kind", Members).GetValue(m, null) == "表格");
        Call("ResolveChanges", tableChange, true);
        Check(CellText(0, 1).Text == "原始列" && CellText(1, 1).Text == "第二行" &&
            CellText(1, 2).Text == "单独修改" && Photo() != null, "Restore removed cells without losing other edits");
        Call("ResolveChanges", null, false);
        Call("ChangeTable", Cell(0, 0), "merge");
        Check(Cell(0, 0).ColumnSpan == 2, "Merge adjacent cells");
        Call("ReplacePicture", Photo(), null, 0.0);
        Check((bool)Call("SaveTo", path), "Save deleted picture and merged cells");
        await (Task)Call("OpenAsync", path);
        Call("ResolveChanges", null, true);
        Check(Photo() != null && CellText(0, 1).Text == "原始列", "Restore picture and grid after reopen");
        Call("ChangeTable", Cell(0, 0), "removeTable");
        Call("ReplacePicture", Photo(), null, 0.0);
        Call("ResolveChanges", null, false);
        Check((bool)Call("SaveTo", path), "Save accepted deletions");
        using (var zip = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read))
            Check(zip.GetEntry("word/lianyeObjects.xml") == null && !zip.Entries.Any(e => e.FullName.StartsWith("word/media/")),
                "Removed image and resolved history excluded from clean document");

        Click("NewButton");
        editor.Selection.Text = "上月销量为120件。本月销量上升到90件。王女士主持会议。他负责总结。";
        editor.Document.Blocks.Add(new Paragraph(new Run("虽然任务很重。")));
        editor.Document.Blocks.Add(new Paragraph(new Run("所以我们仍然按时完成了工作。")));
        Click("TrackButton");
        Click("GrammarButton");
        var cards = Control<StackPanel>("ReviewItems");
        Check(cards.Children.Count == 3, "Contextual numeric direction, pronoun and conjunction checks");
        ClickSuggestion("改为「她」");
        ClickSuggestion("改为「但是」");
        Check(cards.Children.Count == 1 && Marks("Changes").Count == 2, "Track context corrections, leave uncertain number alone");
        Call("ResolveChanges", null, true);
        Check(Text().Contains("他负责总结") && Text().Contains("所以我们"), "Reject context corrections");
        Check((bool)Call("SaveTo", path), "Save context test");
        Click("NewButton");
        editor.Selection.Text = "今天是周六。明天是周日。病句示例：“小明跑的很快。”去年成本为30万元。今年收入增加到20万元。";
        editor.CaretPosition = editor.Document.ContentEnd;
        Call("InsertTable", 2, 2);
        CellText(0, 0).Text = "昨天是星期一。";
        CellText(0, 1).Text = "今天是星期五。";
        Click("GrammarButton");
        Check(cards.Children.Count == 0, "Skip examples, unrelated measures and separate cells");
        Check((bool)Call("SaveTo", path), "Save context controls");
    }

    static async Task PressF6()
    {
        // Off-screen WPF tests still see keys held on the active desktop.
        for (int i = 0; i < 200 && Keyboard.Modifiers != ModifierKeys.None; i++) await Task.Delay(25);
        if (Keyboard.Modifiers != ModifierKeys.None)
            throw new Exception("Cannot test plain F6 while modifiers are held: " + Keyboard.Modifiers);
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.F6)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(key);
        Check(key.Handled, "F6 handled");
    }

    static async Task CheckModes(string path)
    {
        Control<RadioButton>("HomeReadOnly").IsChecked = true;
        await (Task)Call("OpenAsync", path);
        Check(editor.IsReadOnly && !Control<Border>("EditBar").IsVisible && !Control<Button>("SaveButton").IsVisible &&
            !Control<Button>("AutoSaveButton").IsVisible && Control<TextBlock>("ModeButtonLabel").Text == "切为可写",
            "Open existing Word document in read-only mode");
        Click("OpenSearch");
        Control<TextBox>("SearchInput").Text = "周六";
        for (int i = 0; i < 80 && Field("wordHit") == null; i++) await Task.Delay(40);
        Check(editor.Selection.Text == "周六" && ApplicationCommands.Copy.CanExecute(null, editor) &&
            !ApplicationCommands.Cut.CanExecute(null, editor), "Read-only search and copy without cutting");
        Click("CloseSearch");
        var layout = Field("pageLayout");
        var preview = EditPreview(false);
        Click("PrintButton");
        await preview;
        Check(layout == Field("pageLayout") && !(bool)Field("modified"), "Read-only preview preserves layout");
        Click("ModeButton");
        Check(!editor.IsReadOnly && Control<Border>("EditBar").IsVisible && Control<Button>("SaveButton").IsVisible,
            "Toolbar enables editing in place");
        var doc = editor.Document;
        var original = File.ReadAllBytes(path);
        reader.GetType().GetField("saveToFile", Members).SetValue(reader, true);
        editor.CaretPosition = editor.Document.ContentStart;
        editor.Selection.Text = "保留这次修改";
        await PressF6();
        Call("AutoSave");
        Check(editor.IsReadOnly && editor.Document == doc && editor.CanUndo && Text().Contains("保留这次修改") &&
            (bool)Field("modified"), "Read-only switch retains document, edits and undo history");
        Check(!(bool)Call("SaveDocument", false) && Field("draft") != null && original.SequenceEqual(File.ReadAllBytes(path)),
            "Read-only mode keeps a draft and suspends file saves");
        await PressF6();
        Call("AutoSave");
        Check(!editor.IsReadOnly && !(bool)Field("modified") && !original.SequenceEqual(File.ReadAllBytes(path)),
            "Writable mode resumes automatic file saves");
        Click("ModeButton");
        Click("NewButton");
        Check(!editor.IsReadOnly && !(bool)Field("modified"), "Blank document starts writable despite read-only preference");
        Call("NewFromTemplate", "会议纪要");
        Check(!editor.IsReadOnly && Text().Contains("行动清单"), "Template starts writable");
    }

    static async Task CheckSearchAndCompatibility(string path)
    {
        Click("NewButton");
        var paragraph = (Paragraph)editor.Document.Blocks.FirstBlock;
        paragraph.Inlines.Add(new Run("copy cat scatter  "));
        paragraph.Inlines.Add(new LineBreak());
        paragraph.Inlines.Add(new Run("cat food"));
        Click("OpenReplace");
        var query = Control<TextBox>("SearchInput");
        var replacement = Control<TextBox>("ReplaceInput");
        query.Text = " cat ";
        for (int i = 0; i < 80 && Field("wordHit") == null; i++) await Task.Delay(40);
        Check(editor.Selection.Text == " cat " && ((System.Collections.IList)Field("wordMatches")).Count == 1,
            "Keep surrounding spaces in literal Word searches");
        replacement.Text = " dog ";
        Click("ReplaceAll");
        for (int i = 0; i < 80 && Field("search") != null; i++) await Task.Delay(40);
        Check(Text().Contains("copy dog scatter  ") && Text().Contains("cat food"), "Replace never modifies partial words");
        query.Text = "  ";
        for (int i = 0; i < 80 && Field("wordHit") == null; i++) await Task.Delay(40);
        Check(editor.Selection.Text == "  ", "Find repeated spaces");
        replacement.Text = " ";
        Click("ReplaceAll");
        for (int i = 0; i < 80 && Field("search") != null; i++) await Task.Delay(40);
        Check(!Text().Contains("  ") && paragraph.Inlines.OfType<LineBreak>().Count() == 1,
            "Replace spaces without removing manual line breaks");
        Click("CloseSearch");
        Check((bool)Call("SaveTo", path), "Save renamed application document");
        using (var zip = new ZipArchive(File.Open(path, FileMode.Open, FileAccess.ReadWrite), ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("docProps/app.xml");
            XElement props;
            using (var input = entry.Open()) props = XElement.Load(input);
            var app = props.Element(props.Name.Namespace + "Application");
            Check(app.Value == "Moqi Writer", "Moqi Writer metadata");
            app.Value = "LianYe";
            entry.Delete();
            using (var output = zip.CreateEntry("docProps/app.xml").Open()) props.Save(output);
        }
        await (Task)Call("OpenAsync", path);
        Check(!(bool)Field("saveCopy") && Text().Contains("copy dog scatter"), "Recognize earlier LianYe files");
        var current = editor.Document;
        var invalid = Path.ChangeExtension(path, ".broken.docx");
        try
        {
            File.WriteAllText(invalid, "invalid");
            await (Task)Call("OpenAsync", invalid);
            Check(editor.Document == current && (string)Field("documentPath") == path && Control<Border>("Notice").IsVisible,
                "A failed open preserves the current document");
        }
        finally { File.Delete(invalid); }
    }

    static async Task Test(string path, bool pdf)
    {
        Check(Control<RadioButton>("HomeWritable").IsChecked == true, "Home defaults to writable");
        await PressF6();
        Check(Control<RadioButton>("HomeReadOnly").IsChecked == true && Control<TextBlock>("HomeTitle").Text == "开始阅读",
            "Home mode switches by keyboard");
        Check(Control<ComboBox>("DraftList").Items.Count == 1, "Recover abandoned session");
        await (Task)Call("RecoverSelected");
        Check(!editor.IsReadOnly, "Recovered draft opens writable");
        Control<RadioButton>("HomeWritable").IsChecked = true;
        Check(Text().Contains("未命名的恢复练习") && (bool)Field("modified") && Field("documentPath") == null,
            "Recovered document must be saved separately");
        Check(Marks("Changes").Count == 1 && Marks("Comments").Count == 1, "Recovery includes tracked edit and comment");
        Check(Marks("Formats").Count == 2, "Recovery includes font and paragraph revisions");
        Check((bool)Call("SaveTo", path) && Directory.GetFiles(Path.GetDirectoryName(path), "*.docx").Length == 1,
            "Successful save clears recovery data");
        Click("NewButton");
        Check(!editor.IsReadOnly && !(bool)Field("modified"), "New editable document");
        editor.Selection.Text = "旅行计划";
        var heading = (Paragraph)editor.Document.Blocks.FirstBlock;
        editor.Selection.Select(heading.ContentStart, heading.ContentEnd);
        var styles = Control<ComboBox>("ParagraphStyle");
        styles.SelectedIndex = 1;
        editor.Undo();
        Check(styles.SelectedIndex == 0, "Undo heading");
        editor.Redo();
        editor.CaretPosition = heading.ContentEnd;
        EditingCommands.EnterParagraphBreak.Execute(null, editor);
        Check(styles.SelectedIndex == 0 && editor.CaretPosition.Paragraph != heading, "Body follows heading");

        editor.Selection.Text = "清晨出发，清晨见。";
        var body = editor.CaretPosition.Paragraph;
        editor.Selection.Select(body.ContentStart, body.ContentEnd);
        Control<ComboBox>("PointSize").SelectedItem = 14.0;
        Click("Bold");
        Call("SetIndent", true);
        Call("SetLineSpacing", 1.5);
        editor.CaretPosition = body.ContentEnd;
        var bitmap = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr32, null, new byte[8], 8);
        Call("InsertPicture", bitmap);
        Call("InsertTable", 2, 3);
        editor.Selection.Text = "清晨";
        Check((bool)Field("modified"), "Changes marked unsaved");
        Check((bool)Call("SaveTo", path), "Write docx");
        await (Task)Call("OpenAsync", path);
        Check(!editor.CanUndo && !(bool)Field("saveCopy"), "Reopen without prior undo history");
        Check(Control<ItemsControl>("OutlineList").Items.Count == 1, "Heading preserved");
        Check(editor.Document.Blocks.OfType<Table>().Single().RowGroups[0].Rows.Count == 2, "Table preserved");
        body = editor.Document.Blocks.OfType<Paragraph>().Skip(1).First();
        var run = body.Inlines.OfType<Run>().First();
        Check(body.Inlines.OfType<InlineUIContainer>().Any(), "Picture preserved");
        Check(run.FontWeight == FontWeights.Bold && Math.Abs(run.FontSize * .75 - 14) < .01 &&
            body.TextIndent > 35 && Math.Abs(body.LineHeight - 37.8) < .1, "Formatting preserved");
        Click("ModeButton");
        Check(editor.IsReadOnly, "Reading mode");
        Click("ModeButton");
        Click("OpenReplace");
        Control<TextBox>("SearchInput").Text = "清晨";
        for (int i = 0; i < 80 && Field("wordHit") == null; i++) await Task.Delay(40);
        Check(editor.Selection.Text == "清晨" && !(bool)Field("modified"), "Find does not edit");
        Control<TextBox>("ReplaceInput").Text = "傍晚";
        Click("ReplaceAll");
        await Task.Delay(300);
        Click("CloseSearch");
        Check(Text().Split(new[] { "傍晚" }, StringSplitOptions.None).Length == 4, "Replace in body and table");
        Click("UndoButton");
        Check(!Text().Contains("傍晚"), "Undo all replacements as one edit");
        Click("RedoButton");
        Check((bool)Call("SaveDocument", false), "Save changes");
        await (Task)Call("OpenAsync", path);
        Check(!Text().Contains("清晨") && Text().Contains("傍晚"), "Changes persisted");
        reader.GetType().GetField("saveToFile", Members).SetValue(reader, true);
        editor.CaretPosition = editor.Document.ContentEnd;
        editor.Selection.Text = "自动写入";
        Call("AutoSave");
        Check(!(bool)Field("modified"), "Automatic file save");
        await (Task)Call("OpenAsync", path);
        Check(Text().Contains("自动写入"), "Automatic save persisted");
        string bodyBefore = Text();
        var editLayout = EditPreview(false);
        Click("PageSettingsButton");
        await editLayout;
        Check((bool)Field("modified") && bodyBefore == Text(), "Apply layout without changing body");
        Check((bool)Call("SaveTo", path), "Save page layout");
        await (Task)Call("OpenAsync", path);
        var checkLayout = EditPreview(true);
        Click("PrintButton");
        await checkLayout;
        Check(!(bool)Field("modified"), "Cancel preview without changes");
        if (pdf)
        {
            string output = Path.ChangeExtension(path, ".pdf");
            editor.Selection.Text = "未保存内容";
            string before = Text();
            await (Task)Call("ExportToAsync", output);
            Check((bool)Field("modified") && editor.CanUndo && before == Text(), "Export keeps edits and history");
            Check((bool)Call("SaveTo", path), "Save after export");
            await (Task)Call("OpenAsync", output);
            Check(Control<ScrollViewer>("PdfScroll").IsVisible, "Export opens in reader");
            Click("OpenSearch");
            Control<TextBox>("SearchInput").Text = "未保存内容";
            for (int i = 0; i < 80 && !Control<Button>("SearchNext").IsEnabled; i++) await Task.Delay(40);
            Check(Control<Button>("SearchNext").IsEnabled, "Find unsaved edits in exported PDF");
            Control<TextBox>("SearchInput").Text = "观察手册";
            for (int i = 0; i < 80 && !Control<Button>("SearchNext").IsEnabled; i++) await Task.Delay(40);
            Check(Control<Button>("SearchNext").IsEnabled, "Find header in exported PDF");
            await (Task)Call("OpenAsync", path);
        }
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-3));
        Check(!(bool)Call("SaveTo", path), "Reject externally modified file");
        reader.GetType().GetField("saveToFile", Members).SetValue(reader, true);
        editor.Selection.Text = "发生冲突";
        Call("AutoSave");
        Check((bool)Field("modified") && !(bool)Field("saveToFile") && Field("draft") != null, "Keep draft on conflict");
        Check((bool)Call("SaveTo", Path.ChangeExtension(path, ".copy.docx")), "Save conflict copy");
        await CheckWritingTools(path);
        await CheckFormatAndGrammar(path);
        await CheckObjectsAndContext(path);
        await CheckModes(path);
        await CheckSearchAndCompatibility(path);
    }
}

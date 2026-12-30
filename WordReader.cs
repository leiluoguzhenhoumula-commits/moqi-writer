using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace Moqi
{
    sealed partial class WordBook
    {
        static readonly Uri PackageRoot = new Uri("https://package.invalid/");
        static readonly Brush BodyColor = FrozenBrush(32, 42, 37);
        static readonly Brush TableLine = FrozenBrush(212, 223, 214);
        readonly XElement body;
        readonly XNamespace w;
        readonly Dictionary<string, XElement> styles;
        readonly Dictionary<string, XElement> numbering;
        readonly Dictionary<string, XElement> abstractNumbering;
        readonly Dictionary<string, BitmapSource> pictures;
        readonly Dictionary<string, int[]> listPositions = new Dictionary<string, int[]>();
        readonly XElement defaultRunStyle;
        internal readonly byte[] PackageData;
        internal readonly string MainPart;
        internal readonly PageLayout Layout;
        internal readonly XElement CommentPart;
        internal readonly bool TrackChanges;
        internal readonly Dictionary<DependencyObject, XElement> Source = new Dictionary<DependencyObject, XElement>();
        internal readonly Dictionary<Paragraph, string> OriginalParagraphs = new Dictionary<Paragraph, string>();
        internal readonly Dictionary<Paragraph, int> ListParagraphs = new Dictionary<Paragraph, int>();
        readonly Dictionary<List, int> listNumbers = new Dictionary<List, int>();
        internal XElement OriginalBody { get { return body; } }
        public bool IsNativeDocument { get; private set; }

        WordBook(ZipArchive package, byte[] data, CancellationToken cancel)
        {
            PackageData = data;
            var relationships = ReadPart(package, "_rels/.rels");
            var properties = ReadPart(package, RelatedPart(relationships, "", "extended-properties") ?? "docProps/app.xml");
            string application = properties == null ? null : (string)properties.Element(properties.Name.Namespace + "Application");
            IsNativeDocument = application == "Moqi Writer" || application == "LianYe";
            string mainPart = RelatedPart(relationships, "", "officeDocument") ?? "word/document.xml";
            MainPart = mainPart;
            var main = ReadPart(package, mainPart);
            if (main == null) throw new InvalidDataException("读取不到 Word 正文。");
            w = main.Name.Namespace;
            body = main.Element(w + "body");
            if (body == null) throw new InvalidDataException("读取不到 Word 正文。");

            int slash = mainPart.LastIndexOf('/');
            string directory = mainPart.Substring(0, slash + 1);
            var related = ReadPart(package, directory + "_rels/" + mainPart.Substring(slash + 1) + ".rels");
            if (related != null && related.Elements().Any(el => (string)el.Attribute("Type") == ReviewState.ObjectRelation))
                ObjectPart = ReadPart(package, directory + ReviewState.ObjectFile);
            Layout = PageLayout.Read(package, body.Element(w + "sectPr"), related, mainPart);
            PreviousLayout = ReadPreviousLayout(package, related);
            CommentPart = ReadPart(package, RelatedPart(related, mainPart, "comments") ?? directory + "comments.xml");
            var settings = ReadPart(package, RelatedPart(related, mainPart, "settings") ?? directory + "settings.xml");
            TrackChanges = settings != null && Enabled(new[] { settings }, "trackRevisions");
            var stylePart = ReadPart(package, RelatedPart(related, mainPart, "styles") ?? directory + "styles.xml");
            var numbers = ReadPart(package, RelatedPart(related, mainPart, "numbering") ?? directory + "numbering.xml");
            styles = Lookup(stylePart, "style", "styleId");
            numbering = Lookup(numbers, "num", "numId");
            abstractNumbering = Lookup(numbers, "abstractNum", "abstractNumId");
            defaultRunStyle = stylePart == null ? null : stylePart.Descendants(w + "rPrDefault")
                .Elements(w + "rPr").FirstOrDefault();

            pictures = new Dictionary<string, BitmapSource>();
            if (related == null) return;
            var used = new HashSet<string>(body.Descendants().Concat(ObjectPart == null ? Enumerable.Empty<XElement>() : ObjectPart.Descendants())
                .Where(element => element.Name.LocalName == "blip" || element.Name.LocalName == "imagedata")
                .Select(ImageId).Where(id => id != null));
            var decoded = new Dictionary<string, BitmapSource>();
            foreach (var relationship in related.Elements())
            {
                cancel.ThrowIfCancellationRequested();
                string id = (string)relationship.Attribute("Id");
                if (id == null || !used.Contains(id)) continue;
                string part = InternalPart(relationship, mainPart);
                if (part == null) continue;
                BitmapSource image;
                if (!decoded.TryGetValue(part, out image))
                {
                    image = ReadImage(package.GetEntry(part));
                    decoded[part] = image;
                }
                if (image != null) pictures[id] = image;
            }
        }

        public static async Task<WordBook> LoadAsync(string path, bool legacy, CancellationToken cancel)
        {
            if (legacy) return await LoadLegacyAsync(path, cancel);
            return await Task.Run(() => LoadPackage(path, cancel), cancel);
        }

        static WordBook LoadPackage(string path, CancellationToken cancel)
        {
            try
            {
                byte[] original;
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var copy = new MemoryStream())
                {
                    file.CopyTo(copy);
                    original = copy.ToArray();
                }
                return ReadData(original, cancel);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException("无法读取 Word 正文。请确认文件是有效的 .docx，且未设置打开密码。", error);
            }
        }

        static WordBook ReadData(byte[] data, CancellationToken cancel)
        {
            using (var package = new ZipArchive(new MemoryStream(data, false), ZipArchiveMode.Read))
                return new WordBook(package, data, cancel);
        }

        internal static FlowDocument ForPrint(byte[] snapshot)
        {
            var book = ReadData(snapshot, CancellationToken.None);
            book.SplitPageBreaks();
            var document = book.CreateDocument();
            foreach (var p in document.Blocks.OfType<Paragraph>())
            {
                XElement xml;
                if (!book.Source.TryGetValue(p, out xml)) continue;
                if (WordHeading.Level(p).HasValue) p.KeepWithNext = true;
                if (book.Enabled(xml.Elements(book.w + "pPr").ToArray(), "pageBreakBefore") ||
                    (!p.Inlines.Any() && xml.Descendants(book.w + "br").Any(book.IsPageBreak))) p.BreakPageBefore = true;
            }
            return document;
        }

        // Preserve explicit breaks in imported paragraphs for paginated output
        // while leaving the live continuous reader untouched.
        void SplitPageBreaks()
        {
            var breaks = body.Elements(w + "p").Elements(w + "r").Elements(w + "br")
                .Where(br => (string)br.Attribute(w + "type") == "page").ToArray();
            foreach (var br in breaks)
            {
                var run = br.Parent;
                var paragraph = run.Parent;
                var after = br.ElementsAfterSelf().ToArray();
                var following = run.ElementsAfterSelf().ToArray();
                var next = new XElement(w + "p", paragraph.Element(w + "pPr"));
                if (next.Element(w + "pPr") == null) next.Add(new XElement(w + "pPr"));
                next.Element(w + "pPr").SetElementValue(w + "pageBreakBefore", "");
                next.Element(w + "pPr").Element(w + "pageBreakBefore").SetAttributeValue(w + "val", 1);
                after.Remove();
                following.Remove();
                br.Remove();
                if (after.Length > 0) next.Add(new XElement(w + "r", run.Element(w + "rPr"), after));
                next.Add(following);
                paragraph.AddAfterSelf(next);
                if (!paragraph.Descendants().Any(t => t.Name == w + "t" || t.Name == w + "drawing" || t.Name == w + "pict")) paragraph.Remove();
                if (!next.Descendants().Any(t => t.Name == w + "t" || t.Name == w + "drawing" || t.Name == w + "pict"))
                    next.Add(new XElement(w + "r", new XElement(w + "br", new XAttribute(w + "type", "page"))));
            }
        }

        static Task<WordBook> LoadLegacyAsync(string path, CancellationToken cancel)
        {
            var result = new TaskCompletionSource<WordBook>();
            var thread = new Thread(() =>
            {
                string output = Path.Combine(Path.GetTempPath(), "Moqi-" + Guid.NewGuid().ToString("N") + ".docx");
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    ConvertLegacy(path, output);
                    result.SetResult(LoadPackage(output, cancel));
                }
                catch (OperationCanceledException) { result.SetCanceled(); }
                catch (Exception error) { result.SetException(error); }
                finally
                {
                    try { if (File.Exists(output)) File.Delete(output); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }

        static void ConvertLegacy(string path, string output)
        {
            var type = Type.GetTypeFromProgID("Word.Application");
            if (type == null)
                throw new NotSupportedException("旧版 .doc 需要桌面版 Microsoft Word。可以先将文件另存为 .docx，再用墨栖文档打开。");

            dynamic word = null, documents = null, document = null, options = null;
            bool? updateLinks = null;
            try
            {
                word = Activator.CreateInstance(type);
                word.Visible = false;
                word.DisplayAlerts = 0;
                word.AutomationSecurity = 3;
                options = word.Options;
                updateLinks = (bool)options.UpdateLinksAtOpen;
                options.UpdateLinksAtOpen = false;
                documents = word.Documents;
                document = documents.Open(FileName: path, ConfirmConversions: false, ReadOnly: true,
                    AddToRecentFiles: false, Visible: false, NoEncodingDialog: true, PasswordDocument: Guid.NewGuid().ToString("N"));
                document.SaveAs2(FileName: output, FileFormat: 12, AddToRecentFiles: false);
            }
            catch (COMException error)
            {
                throw new InvalidDataException("Microsoft Word 无法转换此 .doc 文件。请在 Word 中确认文件可打开，并将它另存为 .docx。", error);
            }
            finally
            {
                if (document != null) { try { document.Close(0); } catch (COMException) { } }
                if (updateLinks.HasValue)
                {
                    try { options.UpdateLinksAtOpen = updateLinks.Value; }
                    catch (COMException) { }
                }
                if (word != null) { try { word.Quit(0); } catch (COMException) { } }
                foreach (object value in new object[] { document, documents, options, word })
                    if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
            }
        }

        internal static XElement ReadPart(ZipArchive package, string part)
        {
            var entry = package.GetEntry(part);
            if (entry == null) return null;
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 48000000
            }))
                return XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }

        internal static string InternalPart(XElement relationship, string source)
        {
            if (String.Equals((string)relationship.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase))
                return null;
            string target = (string)relationship.Attribute("Target");
            Uri uri;
            if (String.IsNullOrEmpty(target) || !Uri.TryCreate(new Uri(PackageRoot, source), target, out uri) ||
                uri.GetLeftPart(UriPartial.Authority) != PackageRoot.GetLeftPart(UriPartial.Authority))
                return null;
            return Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        }

        internal static string RelatedPart(XElement relationships, string source, string type)
        {
            if (relationships == null) return null;
            var match = relationships.Elements().FirstOrDefault(item =>
                ((string)item.Attribute("Type") ?? "").EndsWith("/" + type, StringComparison.Ordinal));
            return match == null ? null : InternalPart(match, source);
        }

        Dictionary<string, XElement> Lookup(XElement part, string item, string key)
        {
            var map = new Dictionary<string, XElement>();
            if (part == null) return map;
            foreach (var element in part.Elements(w + item))
            {
                string id = (string)element.Attribute(w + key);
                if (id != null) map[id] = element;
            }
            return map;
        }

        static string ImageId(XElement element)
        {
            var attribute = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "embed" ||
                (a.Name.LocalName == "id" && a.Name.NamespaceName.EndsWith("/relationships", StringComparison.Ordinal)));
            return attribute == null ? null : attribute.Value;
        }

        static BitmapSource ReadImage(ZipArchiveEntry entry)
        {
            if (entry == null || entry.Length > 32000000) return null;
            try
            {
                using (var memory = new MemoryStream())
                {
                    using (var stream = entry.Open()) stream.CopyTo(memory);
                    memory.Position = 0;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 1600;
                    image.StreamSource = memory;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (NotSupportedException) { return null; }
            catch (FileFormatException) { return null; }
            catch (IOException) { return null; }
        }

        public static FlowDocument EmptyDocument()
        {
            return new FlowDocument
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 16,
                Foreground = BodyColor,
                Background = Brushes.White,
                PagePadding = new Thickness(48, 32, 48, 42),
                LineHeight = 27,
                ColumnWidth = double.PositiveInfinity,
                IsHyphenationEnabled = false
            };
        }

        public FlowDocument CreateDocument()
        {
            var document = EmptyDocument();
            listPositions.Clear();
            ReadBlocks(body, document.Blocks);
            if (document.Blocks.Count == 0) document.Blocks.Add(new Paragraph());
            return document;
        }

        internal void CaptureOriginal(FlowDocument document)
        {
            // RichTextBox applies inherited properties when it hosts a document.
            // Record formatting only after the control has finished doing so.
            foreach (var paragraph in WordNavigation.EnumerateParagraphs(document.Blocks))
                if (Source.ContainsKey(paragraph)) OriginalParagraphs[paragraph] = WordWriter.Signature(paragraph);
        }

        internal int OriginalNumber(List list)
        {
            int id;
            if (!listNumbers.TryGetValue(list, out id)) return 0;
            string format = ListFormat(id.ToString(CultureInfo.InvariantCulture), "0");
            return list.MarkerStyle == (format == "bullet" ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal) ? id : 0;
        }

        void ReadBlocks(XElement container, BlockCollection blocks)
        {
            List list = null;
            string activeNumber = null;
            foreach (var element in container.Elements())
            {
                if (element.Name == w + "p")
                {
                    var num = element.Elements(w + "pPr").Elements(w + "numPr").FirstOrDefault();
                    if (num == null)
                        num = StyleChain(Property(element.Element(w + "pPr"), "pStyle"))
                            .Elements(w + "pPr").Elements(w + "numPr").LastOrDefault();
                    string id = Property(num, "numId");
                    string format = ListFormat(id, Property(num, "ilvl"));
                    int number;
                    bool editableList = Int32.TryParse(id, out number) && number > 0 && (format == "bullet" || format == "decimal");
                    var paragraph = ReadParagraph(element, editableList);
                    Source[paragraph] = element;
                    if (editableList)
                    {
                        ListParagraphs[paragraph] = number;
                        if (activeNumber != id)
                        {
                            list = new List { MarkerStyle = format == "bullet" ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal,
                                Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(25, 0, 0, 0) };
                            blocks.Add(list);
                            listNumbers[list] = number;
                            activeNumber = id;
                        }
                        list.ListItems.Add(new ListItem(paragraph));
                    }
                    else
                    {
                        activeNumber = null;
                        blocks.Add(paragraph);
                    }
                }
                else if (element.Name == w + "tbl")
                {
                    activeNumber = null;
                    var table = ReadTable(element);
                    if (table.RowGroups.Count != 0) blocks.Add(table);
                }
                else if (IsContentWrapper(element) || element.Name == w + "sdtContent")
                {
                    activeNumber = null;
                    ReadBlocks(element, blocks);
                }
            }
        }

        bool IsContentWrapper(XElement element)
        {
            return element.Name == w + "sdt" || element.Name == w + "customXml" || element.Name == w + "ins" ||
                element.Name == w + "moveTo";
        }

        string Property(XElement parent, string name)
        {
            var element = parent == null ? null : parent.Element(w + name);
            return element == null ? null : (string)element.Attribute(w + "val");
        }

        IEnumerable<XElement> StyleChain(string name)
        {
            var chain = new Stack<XElement>();
            var seen = new HashSet<string>();
            XElement style;
            while (name != null && seen.Add(name) && styles.TryGetValue(name, out style))
            {
                chain.Push(style);
                name = Property(style, "basedOn");
            }
            return chain;
        }

        internal static double LineUnit(Paragraph paragraph)
        {
            return 1.35 * paragraph.Inlines.OfType<Run>().Select(run => run.FontSize).DefaultIfEmpty(paragraph.FontSize).Max();
        }

        Paragraph ReadParagraph(XElement element, bool editableList)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 12) };
            var direct = element.Element(w + "pPr");
            string styleId = Property(direct, "pStyle");
            var chain = StyleChain(styleId).ToArray();
            var properties = chain.Select(style => style.Element(w + "pPr")).Concat(new[] { direct })
                .Where(property => property != null).ToArray();
            string alignment = properties.Select(property => Property(property, "jc")).LastOrDefault(value => value != null);
            switch (alignment)
            {
                case "center": paragraph.TextAlignment = TextAlignment.Center; break;
                case "right": case "end": paragraph.TextAlignment = TextAlignment.Right; break;
                case "both": paragraph.TextAlignment = TextAlignment.Justify; break;
            }
            var ind = properties.Select(property => property.Element(w + "ind")).LastOrDefault(value => value != null);
            if (ind != null)
            {
                double left = ToDip((string)(ind.Attribute(w + "left") ?? ind.Attribute(w + "start")), 15, 180);
                double right = ToDip((string)(ind.Attribute(w + "right") ?? ind.Attribute(w + "end")), 15, 120);
                paragraph.Margin = new Thickness(left, 0, right, 12);
                paragraph.TextIndent = ToDip((string)ind.Attribute(w + "firstLine"), 15, 500);
            }
            int level;
            string outline = properties.Select(property => Property(property, "outlineLvl")).LastOrDefault(value => value != null);
            bool heading = Int32.TryParse(outline, out level) && level >= 0 && level < 9;
            if (!heading && styleId != null && styleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase))
                heading = Int32.TryParse(styleId.Substring(7), out level) && --level >= 0;

            var runStyles = new[] { defaultRunStyle }.Concat(chain.Select(style => style.Element(w + "rPr"))).ToArray();
            string marker = editableList ? null : ListMarker(properties.Select(property => property.Element(w + "numPr")).LastOrDefault(value => value != null));
            if (marker != null)
            {
                var margin = paragraph.Margin;
                paragraph.Margin = new Thickness(Math.Max(19, margin.Left), 0, margin.Right, 8);
                paragraph.Inlines.Add(new Run(marker + "  ") { FontWeight = FontWeights.SemiBold });
            }
            ReadInlines(element, paragraph.Inlines, runStyles, heading);
            if (paragraph.Inlines.Count == 0 && element.Descendants(w + "br").Any(IsPageBreak))
            {
                paragraph.Margin = new Thickness(0);
                paragraph.FontSize = paragraph.LineHeight = 1;
                return paragraph;
            }
            bool title = String.Equals(styleId, "Title", StringComparison.OrdinalIgnoreCase);
            if (heading || title)
            {
                WordHeading.SetLevel(paragraph, title ? 0 : level);
                paragraph.FontSize = heading ? Math.Max(18, 28 - 3 * level) : 32;
                paragraph.LineHeight = paragraph.FontSize * 1.43;
                paragraph.FontWeight = FontWeights.SemiBold;
                paragraph.Margin = new Thickness(paragraph.Margin.Left, level == 0 ? 14 : 7, paragraph.Margin.Right, 12);
            }
            else
            {
                double maxSize = paragraph.Inlines.OfType<Run>().Select(run => run.FontSize).DefaultIfEmpty(16).Max();
                if (maxSize > 19) paragraph.LineHeight = maxSize * 1.42;
            }
            var spacing = properties.Select(item => item.Element(w + "spacing")).LastOrDefault(item => item != null);
            if (spacing != null && IsNativeDocument)
            {
                var margins = paragraph.Margin;
                if (spacing.Attribute(w + "before") != null) margins.Top = ToDip((string)spacing.Attribute(w + "before"), 15, 500);
                if (spacing.Attribute(w + "after") != null) margins.Bottom = ToDip((string)spacing.Attribute(w + "after"), 15, 500);
                paragraph.Margin = margins;
            }
            int line;
            if (spacing != null && (string)spacing.Attribute(w + "lineRule") == "auto" &&
                Int32.TryParse((string)spacing.Attribute(w + "line"), out line) && line >= 240 && line <= 960)
                paragraph.LineHeight = LineUnit(paragraph) * line / 240;
            if (spacing != null && (string)spacing.Attribute(w + "lineRule") == "exact" &&
                Int32.TryParse((string)spacing.Attribute(w + "line"), out line) && line >= 15 && line <= 30000)
                paragraph.LineHeight = line / 15.0;
            return paragraph;
        }

        void ReadInlines(XElement container, InlineCollection target, XElement[] paragraphStyles, bool heading)
        {
            foreach (var element in container.Elements())
            {
                if (element.Name == w + "r") ReadRun(element, target, paragraphStyles, heading);
                else if (element.Name == w + "hyperlink")
                {
                    var span = new Span { Foreground = Brushes.DarkSlateGray, TextDecorations = TextDecorations.Underline };
                    ReadInlines(element, span.Inlines, paragraphStyles, heading);
                    target.Add(span);
                }
                else if (IsContentWrapper(element) || element.Name == w + "sdtContent" || element.Name == w + "fldSimple")
                    ReadInlines(element, target, paragraphStyles, heading);
            }
        }

        bool IsPageBreak(XElement element)
        {
            string type = (string)element.Attribute(w + "type");
            return type == "page" || type == "column";
        }

        void ReadRun(XElement element, InlineCollection target, XElement[] paragraphStyles, bool heading)
        {
            var direct = element.Element(w + "rPr");
            var properties = paragraphStyles.Concat(StyleChain(Property(direct, "rStyle")).Select(style => style.Element(w + "rPr")))
                .Concat(new[] { direct }).Where(property => property != null).ToArray();
            if (Enabled(properties, "vanish")) return;
            foreach (var content in element.Elements())
            {
                if (content.Name == w + "t" || content.Name == w + "tab" || content.Name == w + "noBreakHyphen")
                {
                    string value = content.Name == w + "t" ? content.Value : content.Name == w + "tab" ? "\t" : "\u2011";
                    var run = new Run(value);
                    StyleRun(run, properties, direct, heading);
                    target.Add(run);
                }
                else if (content.Name == w + "cr" || (content.Name == w + "br" && !IsPageBreak(content)))
                    target.Add(new LineBreak());
                else if (content.Name == w + "drawing" || content.Name == w + "pict" || content.Name.LocalName == "AlternateContent")
                    AddPicture(content, target);
            }
        }

        bool Enabled(XElement[] properties, string name)
        {
            var element = properties.Select(property => property.Element(w + name)).LastOrDefault(value => value != null);
            if (element == null) return false;
            string valueText = (string)element.Attribute(w + "val");
            return valueText != "0" && valueText != "false" && valueText != "off";
        }

        void StyleRun(Run run, XElement[] properties, XElement direct, bool heading)
        {
            var font = properties.Select(property => property.Element(w + "rFonts")).LastOrDefault(item => item != null);
            if (font != null)
            {
                string name = (string)(font.Attribute(w + "eastAsia") ?? font.Attribute(w + "ascii"));
                if (!String.IsNullOrWhiteSpace(name)) run.FontFamily = new FontFamily(name);
            }
            if (Enabled(properties, "b")) run.FontWeight = FontWeights.Bold;
            else if (direct != null && direct.Element(w + "b") != null) run.FontWeight = FontWeights.Normal;
            if (Enabled(properties, "i")) run.FontStyle = FontStyles.Italic;
            var underlined = properties.Select(property => property.Element(w + "u")).LastOrDefault(value => value != null);
            if (underlined != null && (string)underlined.Attribute(w + "val") != "none")
                run.TextDecorations = TextDecorations.Underline;
            if (Enabled(properties, "strike"))
                run.TextDecorations = run.TextDecorations == null || run.TextDecorations.Count == 0 ? TextDecorations.Strikethrough :
                    new TextDecorationCollection { TextDecorations.Underline[0], TextDecorations.Strikethrough[0] };
            string size = heading ? Property(direct, "sz") : properties.Select(property => Property(property, "sz")).LastOrDefault(value => value != null);
            int halfPoints;
            if (Int32.TryParse(size, out halfPoints))
                run.FontSize = Math.Max(9, Math.Min(84, halfPoints * 2.0 / 3.0));

            string color = properties.Select(property => Property(property, "color")).LastOrDefault(value => value != null);
            uint rgb;
            if (color != null && color.Length == 6 && UInt32.TryParse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
            {
                run.Foreground = FrozenBrush((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            }
            string baseline = properties.Select(property => Property(property, "vertAlign")).LastOrDefault(value => value != null);
            if (baseline == "superscript") run.BaselineAlignment = BaselineAlignment.Superscript;
            if (baseline == "subscript") run.BaselineAlignment = BaselineAlignment.Subscript;
        }

        static Brush FrozenBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        void AddPicture(XElement container, InlineCollection target)
        {
            foreach (var blip in container.Descendants().Where(child =>
                child.Name.LocalName == "blip" || child.Name.LocalName == "imagedata"))
            {
                string id = ImageId(blip);
                BitmapSource bitmap;
                if (id == null || !pictures.TryGetValue(id, out bitmap)) continue;
                var extent = container.Descendants().FirstOrDefault(child =>
                    child.Name.LocalName == "extent" && child.Attribute("cx") != null);
                double desired = extent == null ? 460 : ToDip((string)extent.Attribute("cx"), 9525, 600);
                var image = new Image
                {
                    Source = bitmap, MaxWidth = Math.Max(1, desired), MaxHeight = 700,
                    Stretch = Stretch.Uniform, Margin = new Thickness(0, 7, 0, 7)
                };
                Source[image] = container;
                target.Add(ObjectFrame.Wrap(image));
                return;
            }
        }

        static double ToDip(string value, double unitsPerDip, double maximum)
        {
            double number;
            return Double.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
                ? Math.Max(0, Math.Min(maximum, number / unitsPerDip)) : 0;
        }

        Table ReadTable(XElement element)
        {
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 3, 0, 16), Tag = Guid.NewGuid() };
            Source[table] = element;
            var rowGroup = new TableRowGroup();
            foreach (var sourceRow in element.Elements(w + "tr"))
            {
                var row = new TableRow();
                Source[row] = sourceRow;
                if (sourceRow.Elements(w + "trPr").Elements(w + "tblHeader").Any())
                    row.Background = new SolidColorBrush(Color.FromRgb(237, 244, 237));
                foreach (var sourceCell in sourceRow.Elements(w + "tc"))
                {
                    var cell = new TableCell { Tag = Guid.NewGuid(), Padding = new Thickness(9, 5, 9, 2),
                        BorderBrush = TableLine, BorderThickness = new Thickness(.5) };
                    Source[cell] = sourceCell;
                    string fill = (string)sourceCell.Elements(w + "tcPr").Elements(w + "shd").Attributes(w + "fill").FirstOrDefault();
                    uint rgb;
                    if (fill != null && fill.Length == 6 && UInt32.TryParse(fill, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                        cell.Background = FrozenBrush((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
                    int span;
                    if (Int32.TryParse(Property(sourceCell.Element(w + "tcPr"), "gridSpan"), out span))
                        cell.ColumnSpan = Math.Max(1, Math.Min(128, span));
                    ReadBlocks(sourceCell, cell.Blocks);
                    if (cell.Blocks.Count == 0) cell.Blocks.Add(new Paragraph());
                    foreach (var paragraph in cell.Blocks.OfType<Paragraph>())
                        paragraph.Margin = new Thickness(paragraph.Margin.Left, 0, paragraph.Margin.Right, 4);
                    row.Cells.Add(cell);
                }
                if (row.Cells.Count > 0) rowGroup.Rows.Add(row);
            }
            if (rowGroup.Rows.Count > 0) table.RowGroups.Add(rowGroup);
            return table;
        }

        string ListFormat(string id, string level)
        {
            XElement instance, definition;
            if (id == null || id == "0" || (level != null && level != "0") || !numbering.TryGetValue(id, out instance)) return null;
            string key = Property(instance, "abstractNumId");
            if (key == null || !abstractNumbering.TryGetValue(key, out definition)) return null;
            return Property(definition.Elements(w + "lvl").FirstOrDefault(lvl => (string)lvl.Attribute(w + "ilvl") == "0"), "numFmt");
        }

        string ListMarker(XElement properties)
        {
            if (properties == null) return null;
            string id = Property(properties, "numId");
            if (id == null || id == "0") return null;
            XElement instance, definition;
            if (!numbering.TryGetValue(id, out instance)) return "•";
            string definitionId = Property(instance, "abstractNumId");
            if (definitionId == null || !abstractNumbering.TryGetValue(definitionId, out definition)) return "•";
            int level;
            Int32.TryParse(Property(properties, "ilvl"), out level);
            level = Math.Max(0, Math.Min(8, level));
            string levelId = level.ToString(CultureInfo.InvariantCulture);
            var levelOverride = instance.Elements(w + "lvlOverride").FirstOrDefault(item => (string)item.Attribute(w + "ilvl") == levelId);
            var format = (levelOverride == null ? null : levelOverride.Element(w + "lvl")) ??
                definition.Elements(w + "lvl").FirstOrDefault(item => (string)item.Attribute(w + "ilvl") == levelId);
            string kind = Property(format, "numFmt");
            if (kind == "none") return null;
            if (kind == null || kind == "bullet") return level % 2 == 0 ? "•" : "◦";

            int[] counters;
            if (!listPositions.TryGetValue(id, out counters)) listPositions[id] = counters = new int[9];
            int start;
            if (!Int32.TryParse(Property(levelOverride, "startOverride") ?? Property(format, "start"), out start)) start = 1;
            counters[level] = counters[level] == 0 ? Math.Max(1, start) : counters[level] + 1;
            Array.Clear(counters, level + 1, counters.Length - level - 1);
            string text = Property(format, "lvlText") ?? ("%" + (level + 1) + ".");
            for (int i = 0; i <= level; i++)
            {
                int number = Math.Max(1, counters[i]);
                string value = number.ToString(CultureInfo.InvariantCulture);
                if (i == level && number <= 26 && (kind == "upperLetter" || kind == "lowerLetter"))
                    value = ((char)((kind == "upperLetter" ? 'A' : 'a') + number - 1)).ToString();
                text = text.Replace("%" + (i + 1), value);
            }
            return text;
        }
    }
}

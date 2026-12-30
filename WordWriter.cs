using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace Moqi
{
    // Work from the opened package so styles, headers, footers and drawing parts
    // referenced by the original XML remain available after a save.
    sealed partial class WordWriter
    {
        static readonly XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        static readonly XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        static readonly XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        static readonly XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        static readonly XNamespace pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
        const string WordType = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
        readonly XNamespace w;
        readonly ZipArchive zip;
        readonly WordBook source;
        readonly XElement types, rootLinks, links;
        readonly string main, folder, linksPath;
        XElement numbering;
        string numberingPath;
        int drawingId;

        WordWriter(ZipArchive package, WordBook book)
        {
            zip = package;
            source = book;
            main = book == null ? "word/document.xml" : book.MainPart;
            w = book == null ? (XNamespace)"http://schemas.openxmlformats.org/wordprocessingml/2006/main" : book.OriginalBody.Name.Namespace;
            folder = main.Substring(0, main.LastIndexOf('/') + 1);
            linksPath = folder + "_rels/" + main.Substring(folder.Length) + ".rels";
            types = WordBook.ReadPart(zip, "[Content_Types].xml") ?? new XElement(ct + "Types");
            rootLinks = WordBook.ReadPart(zip, "_rels/.rels") ?? new XElement(rel + "Relationships");
            links = WordBook.ReadPart(zip, linksPath) ?? new XElement(rel + "Relationships");
            if (book != null)
                drawingId = book.OriginalBody.Descendants(wp + "docPr")
                    .Concat(book.ObjectPart == null ? Enumerable.Empty<XElement>() : book.ObjectPart.Descendants(wp + "docPr"))
                    .Select(d => (int?)d.Attribute("id") ?? 0).DefaultIfEmpty().Max();
        }

        static void WritePackage(FlowDocument document, WordBook book, Stream stream, PageLayout layout, ReviewState review = null)
        {
            if (book != null) stream.Write(book.PackageData, 0, book.PackageData.Length);
            stream.Position = 0;
            using (var package = new ZipArchive(stream, ZipArchiveMode.Update, true))
                new WordWriter(package, book) { review = review }.Write(document, layout);
        }

        internal static byte[] Snapshot(FlowDocument document, WordBook book)
        {
            using (var stream = new MemoryStream())
            {
                WritePackage(document, book, stream, book == null ? new PageLayout() : book.Layout);
                return stream.ToArray();
            }
        }

        public static void Save(FlowDocument document, WordBook book, string path, PageLayout layout, DateTime? expectedTime = null, ReviewState review = null)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path), ".moqi-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    WritePackage(document, book, stream, layout, review);
                    stream.Position = 0;
                    using (var check = new ZipArchive(stream, ZipArchiveMode.Read, true))
                    {
                        string part = WordBook.RelatedPart(WordBook.ReadPart(check, "_rels/.rels"), "", "officeDocument");
                        var xml = part == null ? null : WordBook.ReadPart(check, part);
                        if (xml == null || xml.Element(xml.Name.Namespace + "body") == null)
                            throw new InvalidDataException("无法验证生成的文档。");
                    }
                    stream.Flush(true);
                }
                if (expectedTime.HasValue && File.GetLastWriteTimeUtc(path) != expectedTime.Value)
                    throw new IOException("保存期间原文件已在其他位置修改，请另存为副本。");
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        void Put(string path, XElement xml)
        {
            var previous = zip.GetEntry(path);
            if (previous != null) previous.Delete();
            using (var stream = zip.CreateEntry(path).Open()) xml.Save(stream, SaveOptions.DisableFormatting);
        }

        void ContentType(string key, string value, bool extension = false)
        {
            string attribute = extension ? "Extension" : "PartName";
            if (!extension) key = "/" + key;
            var entry = types.Elements().FirstOrDefault(t => (string)t.Attribute(attribute) == key);
            if (entry == null)
            {
                entry = new XElement(ct + (extension ? "Default" : "Override"), new XAttribute(attribute, key));
                if (extension) types.AddFirst(entry);
                else types.Add(entry);
            }
            entry.SetAttributeValue("ContentType", value);
        }

        static string AddLink(XElement collection, string type, string target)
        {
            string id = "rIdLY" + Guid.NewGuid().ToString("N");
            collection.Add(new XElement(rel + "Relationship", new XAttribute("Id", id),
                new XAttribute("Type", r.NamespaceName + "/" + type), new XAttribute("Target", target)));
            return id;
        }

        XElement Value(string name, object value)
        {
            return new XElement(w + name, new XAttribute(w + "val", value));
        }

        void Write(FlowDocument document, PageLayout layout)
        {
            ContentType("rels", "application/vnd.openxmlformats-package.relationships+xml", true);
            ContentType("xml", "application/xml", true);
            ContentType(main, WordType + "document.main+xml");
            if (WordBook.RelatedPart(rootLinks, "", "officeDocument") == null) AddLink(rootLinks, "officeDocument", main);
            var appPath = WordBook.RelatedPart(rootLinks, "", "extended-properties");
            if (appPath == null)
            {
                appPath = "docProps/app.xml";
                AddLink(rootLinks, "extended-properties", appPath);
            }
            var app = WordBook.ReadPart(zip, appPath) ??
                new XElement(XName.Get("Properties", "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"));
            app.SetElementValue(app.Name.Namespace + "Application", "Moqi Writer");
            Put(appPath, app);
            ContentType(appPath, "application/vnd.openxmlformats-officedocument.extended-properties+xml");
            if (source == null) CreateStyles();

            var previous = source == null ? null : source.OriginalBody;
            var root = previous == null
                ? new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w), new XAttribute(XNamespace.Xmlns + "r", r))
                : new XElement(previous.Parent.Name, previous.Parent.Attributes(), previous.Parent.Elements().Where(e => e != previous));
            var body = new XElement(w + "body");
            if (previous != null) body.Add(previous.Attributes());
            WriteBlocks(document.Blocks, body, 0);
            if (!body.HasElements) body.Add(new XElement(w + "p"));
            if (previous != null) body.Add(previous.Element(w + "sectPr"));
            WriteLayout(body, layout);
            WritePageChange(body);
            SaveReviewParts();
            WriteObjectHistory(document, body);
            root.Add(body);
            Put(main, root);
            if (numbering != null) Put(numberingPath, numbering);
            Put(linksPath, links);
            Put("_rels/.rels", rootLinks);
            Put("[Content_Types].xml", types);
        }

        void CreateStyles()
        {
            var styles = new XElement(w + "styles", new XAttribute(XNamespace.Xmlns + "w", w));
            for (int i = 0; i <= 3; i++)
            {
                var style = new XElement(w + "style", new XAttribute(w + "type", "paragraph"),
                    new XAttribute(w + "styleId", i == 0 ? "Normal" : "Heading" + i),
                    Value("name", i == 0 ? "Normal" : "heading " + i));
                if (i == 0) style.SetAttributeValue(w + "default", 1);
                else style.Add(Value("basedOn", "Normal"), Value("next", "Normal"));
                style.Add(new XElement(w + "qFormat"));
                if (i != 0) style.Add(new XElement(w + "pPr", new XElement(w + "keepNext"), Value("outlineLvl", i - 1)));
                style.Add(new XElement(w + "rPr", i == 0 ? null : new XElement(w + "b"),
                    Value("sz", new[] { 24, 42, 38, 33 }[i])));
                styles.Add(style);
            }
            AddLink(links, "styles", "styles.xml");
            ContentType(folder + "styles.xml", WordType + "styles+xml");
            Put(folder + "styles.xml", styles);
        }

        // Content and visible formatting are compared independently of WPF's
        // selection and undo history. Untouched paragraphs keep their full XML.
        internal static string Signature(Paragraph paragraph)
        {
            var text = new StringBuilder();
            text.Append(ParagraphFormat(paragraph));
            Describe(text, paragraph.Inlines);
            return text.ToString();
        }

        static string ParagraphFormat(Paragraph paragraph)
        {
            // Framework String.Join(object[]) returns an empty string when its first value is null.
            return String.Join("|", WordHeading.Level(paragraph) ?? -1, paragraph.TextAlignment,
                paragraph.Margin, paragraph.TextIndent, paragraph.LineHeight) + "|";
        }

        static void Describe(StringBuilder text, InlineCollection inlines)
        {
            foreach (Inline inline in inlines)
            {
                var span = inline as Span;
                var run = inline as Run;
                if (span != null) Describe(text, span.Inlines);
                else if (run != null)
                {
                    text.Append("R").Append(run.Text.Length).Append(':').Append(run.Text)
                        .Append('|').Append(run.FontFamily.Source).Append('|').Append(run.FontSize)
                        .Append('|').Append(run.FontWeight).Append('|').Append(run.FontStyle)
                        .Append('|').Append(run.Foreground).Append('|').Append(run.BaselineAlignment);
                    if (run.TextDecorations != null)
                        foreach (var item in run.TextDecorations) text.Append('|').Append(item.Location);
                }
                else if (inline is LineBreak) text.Append("B");
                else text.Append("I").Append(RuntimeHelpers.GetHashCode(inline));
            }
        }

        XElement Original(DependencyObject item)
        {
            XElement xml;
            return source != null && source.Source.TryGetValue(item, out xml) ? xml : null;
        }

        void WriteBlocks(BlockCollection blocks, XElement parent, int number)
        {
            foreach (Block block in blocks)
            {
                if (block is Paragraph) parent.Add(WriteParagraph((Paragraph)block, number));
                else if (block is Table) parent.Add(WriteTable((Table)block));
                else if (block is Section) WriteBlocks(((Section)block).Blocks, parent, number);
                else if (block is List)
                {
                    var list = (List)block;
                    int id = source == null ? 0 : source.OriginalNumber(list);
                    if (id == 0) id = AddList(list);
                    foreach (var item in list.ListItems) WriteBlocks(item.Blocks, parent, id);
                }
                else if (block is BlockUIContainer)
                    parent.Add(new XElement(w + "p", Picture(((BlockUIContainer)block).Child as Image)));
                else throw new InvalidDataException("文档含有暂不支持的对象。");
                number = 0;
            }
        }

        XElement WriteParagraph(Paragraph paragraph, int number)
        {
            ReviewParagraph part = ReviewedParagraph(paragraph);
            XElement result = ParagraphXml(paragraph, number, part != null);
            if (part != null) AddReviewMarks(result, part);
            return result;
        }

        XElement ParagraphXml(Paragraph paragraph, int number, bool rebuild)
        {
            XElement old = Original(paragraph);
            string signature = null;
            int originalNumber = 0;
            if (old != null)
            {
                source.OriginalParagraphs.TryGetValue(paragraph, out signature);
                source.ListParagraphs.TryGetValue(paragraph, out originalNumber);
            }
            bool unchanged = !rebuild && signature != null && signature == Signature(paragraph);
            if (unchanged && originalNumber == number) return old;
            var oldProps = old == null ? null : old.Element(w + "pPr");
            if (signature != null && originalNumber == number && signature.StartsWith(ParagraphFormat(paragraph), StringComparison.Ordinal)
                && (oldProps == null || oldProps.Element(w + "numPr") == null || number > 0))
            {
                var edited = new XElement(w + "p", old.Attributes(), oldProps);
                WriteInlines(paragraph.Inlines, edited);
                return edited;
            }
            int? level = WordHeading.Level(paragraph);
            var props = new XElement(w + "pPr");
            if (level.HasValue && level < 3 && (source == null || source.IsNativeDocument))
                props.Add(Value("pStyle", "Heading" + (level + 1)));
            if (number > 0) props.Add(new XElement(w + "numPr", Value("ilvl", 0), Value("numId", number)));
            if (oldProps != null) props.Add(oldProps.Element(w + "pBdr"), oldProps.Element(w + "shd"), oldProps.Element(w + "tabs"));
            int line = Double.IsNaN(paragraph.LineHeight) ? 300 :
                (int)Math.Round(240 * paragraph.LineHeight / WordBook.LineUnit(paragraph));
            props.Add(new XElement(w + "spacing", new XAttribute(w + "before", Twips(paragraph.Margin.Top)), new XAttribute(w + "after", Twips(paragraph.Margin.Bottom)),
                new XAttribute(w + "line", Math.Max(240, Math.Min(960, line))), new XAttribute(w + "lineRule", "auto")));
            if (number == 0 && (paragraph.TextIndent > 0 || paragraph.Margin.Left > 0 || paragraph.Margin.Right > 0))
                props.Add(new XElement(w + "ind", new XAttribute(w + "left", Twips(paragraph.Margin.Left)),
                    new XAttribute(w + "right", Twips(paragraph.Margin.Right)), new XAttribute(w + "firstLine", Twips(paragraph.TextIndent))));
            string align = paragraph.TextAlignment == TextAlignment.Center ? "center" :
                paragraph.TextAlignment == TextAlignment.Right ? "right" : paragraph.TextAlignment == TextAlignment.Justify ? "both" : "left";
            props.Add(Value("jc", align));
            if (level.HasValue) props.Add(Value("outlineLvl", level.Value));
            if (oldProps != null) props.Add(oldProps.Element(w + "sectPr"));
            var result = new XElement(w + "p", props);
            if (unchanged) result.Add(old.Elements().Where(e => e != oldProps));
            else WriteInlines(paragraph.Inlines, result);
            return result;
        }

        static int Twips(double value)
        {
            return Double.IsNaN(value) ? 0 : (int)Math.Round(Math.Max(0, value) * 15);
        }

        void WriteInlines(InlineCollection inlines, XElement paragraph)
        {
            foreach (Inline inline in inlines)
            {
                if (inline is Span) WriteInlines(((Span)inline).Inlines, paragraph);
                else if (inline is LineBreak) paragraph.Add(new XElement(w + "r", new XElement(w + "br")));
                else if (inline is InlineUIContainer) paragraph.Add(Picture(ObjectFrame.PictureOf((InlineUIContainer)inline)));
                else if (inline is Run) paragraph.Add(WriteRun((Run)inline));
                else throw new InvalidDataException("段落中含有暂不支持的对象。");
            }
        }

        XElement WriteRun(Run run)
        {
            string font = run.FontFamily.Source;
            var props = new XElement(w + "rPr",
                new XElement(w + "rFonts", new XAttribute(w + "ascii", font), new XAttribute(w + "hAnsi", font), new XAttribute(w + "eastAsia", font)),
                Value("b", run.FontWeight >= FontWeights.SemiBold ? 1 : 0), Value("i", run.FontStyle != FontStyles.Normal ? 1 : 0));
            if (run.TextDecorations != null && run.TextDecorations.Any(t => t.Location == TextDecorationLocation.Strikethrough))
                props.Add(new XElement(w + "strike"));
            var brush = run.Foreground as SolidColorBrush;
            if (brush != null) props.Add(Value("color", String.Format("{0:X2}{1:X2}{2:X2}", brush.Color.R, brush.Color.G, brush.Color.B)));
            props.Add(Value("sz", Math.Max(2, (int)Math.Round(run.FontSize * 1.5))));
            if (run.TextDecorations != null && run.TextDecorations.Any(t => t.Location == TextDecorationLocation.Underline))
                props.Add(Value("u", "single"));
            if (run.BaselineAlignment == BaselineAlignment.Superscript) props.Add(Value("vertAlign", "superscript"));
            if (run.BaselineAlignment == BaselineAlignment.Subscript) props.Add(Value("vertAlign", "subscript"));
            var result = new XElement(w + "r", props);
            string text = run.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            int start = 0;
            for (int i = 0; i <= text.Length; i++)
            {
                if (i != text.Length && text[i] != '\n' && text[i] != '\t') continue;
                if (i > start) result.Add(new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text.Substring(start, i - start)));
                if (i < text.Length) result.Add(new XElement(w + (text[i] == '\t' ? "tab" : "br")));
                start = i + 1;
            }
            return result;
        }

        int NextNumber(string name, string attr)
        {
            return numbering.Elements(w + name).Select(t => (int?)t.Attribute(w + attr) ?? 0).DefaultIfEmpty().Max() + 1;
        }

        int AddList(List list)
        {
            if (numbering == null)
            {
                numberingPath = WordBook.RelatedPart(links, main, "numbering");
                if (numberingPath == null)
                {
                    numberingPath = folder + "numbering.xml";
                    AddLink(links, "numbering", "numbering.xml");
                }
                numbering = WordBook.ReadPart(zip, numberingPath) ?? new XElement(w + "numbering", new XAttribute(XNamespace.Xmlns + "w", w));
                ContentType(numberingPath, WordType + "numbering+xml");
            }
            bool bullet = list.MarkerStyle == TextMarkerStyle.Disc || list.MarkerStyle == TextMarkerStyle.Circle || list.MarkerStyle == TextMarkerStyle.Square;
            int id = NextNumber("num", "numId");
            int definition = NextNumber("abstractNum", "abstractNumId");
            var abstractList = new XElement(w + "abstractNum", new XAttribute(w + "abstractNumId", definition),
                Value("multiLevelType", "singleLevel"),
                new XElement(w + "lvl", new XAttribute(w + "ilvl", 0), Value("start", list.StartIndex),
                    Value("numFmt", bullet ? "bullet" : "decimal"), Value("lvlText", bullet ? "•" : "%1."),
                    new XElement(w + "pPr", new XElement(w + "ind", new XAttribute(w + "left", 720), new XAttribute(w + "hanging", 360)))));
            var first = numbering.Element(w + "num");
            if (first == null) numbering.Add(abstractList);
            else first.AddBeforeSelf(abstractList);
            numbering.Add(new XElement(w + "num", new XAttribute(w + "numId", id), Value("abstractNumId", definition)));
            return id;
        }

        XElement WriteTable(Table table)
        {
            var old = Original(table);
            var rows = table.RowGroups.SelectMany(g => g.Rows);
            int columns = Math.Max(1, rows.Select(row => row.Cells.Sum(c => c.ColumnSpan)).DefaultIfEmpty().Max());
            var result = new XElement(w + "tbl");
            bool sameColumns = old != null && old.Elements(w + "tblGrid").Elements(w + "gridCol").Count() == columns;
            if (old != null)
            {
                result.Add(old.Element(w + "tblPr"));
                if (sameColumns) result.Add(old.Element(w + "tblGrid"));
                else result.Add(new XElement(w + "tblGrid", Enumerable.Range(0, columns)
                    .Select(i => new XElement(w + "gridCol", new XAttribute(w + "w", 9026 / columns)))));
            }
            else
            {
                var borders = new XElement(w + "tblBorders");
                foreach (string side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
                    borders.Add(new XElement(w + side, new XAttribute(w + "val", "single"), new XAttribute(w + "sz", 5), new XAttribute(w + "color", "9AAFA5")));
                result.Add(new XElement(w + "tblPr", new XElement(w + "tblW", new XAttribute(w + "type", "pct"), new XAttribute(w + "w", 5000)), borders),
                    new XElement(w + "tblGrid", Enumerable.Range(0, columns).Select(i => new XElement(w + "gridCol", new XAttribute(w + "w", 9026 / columns)))));
            }
            foreach (var row in rows)
            {
                var tr = new XElement(w + "tr");
                if (Original(row) != null) tr.Add(Original(row).Element(w + "trPr"));
                foreach (var cell in row.Cells)
                {
                    var tc = new XElement(w + "tc");
                    if (Original(cell) != null)
                    {
                        var oldProps = Original(cell).Element(w + "tcPr");
                        var props = oldProps == null ? new XElement(w + "tcPr") : new XElement(oldProps);
                        if (!sameColumns)
                        {
                            props.Elements(w + "tcW").Remove();
                            props.AddFirst(new XElement(w + "tcW", new XAttribute(w + "type", "dxa"),
                                new XAttribute(w + "w", 9026 * cell.ColumnSpan / columns)));
                        }
                        tc.Add(props);
                    }
                    else
                    {
                        var fill = cell.Background as SolidColorBrush;
                        var props = new XElement(w + "tcPr",
                            new XElement(w + "tcW", new XAttribute(w + "type", "dxa"),
                                new XAttribute(w + "w", 9026 * cell.ColumnSpan / columns)),
                            cell.ColumnSpan > 1 ? Value("gridSpan", cell.ColumnSpan) : null);
                        if (fill != null && fill.Color.A == 255)
                            props.Add(new XElement(w + "shd", new XAttribute(w + "val", "clear"),
                                new XAttribute(w + "fill", String.Format("{0:X2}{1:X2}{2:X2}", fill.Color.R, fill.Color.G, fill.Color.B))));
                        tc.Add(props);
                    }
                    WriteBlocks(cell.Blocks, tc, 0);
                    if (tc.Elements().LastOrDefault() == null || tc.Elements().Last().Name != w + "p") tc.Add(new XElement(w + "p"));
                    tr.Add(tc);
                }
                result.Add(tr);
            }
            return result;
        }

        XElement Picture(Image image)
        {
            if (image == null || !(image.Source is BitmapSource)) throw new InvalidDataException("无法保存这个嵌入对象。");
            if (Original(image) != null) return new XElement(w + "r", Original(image));
            var bitmap = (BitmapSource)image.Source;
            string name = "media/ly" + Guid.NewGuid().ToString("N") + ".png";
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = zip.CreateEntry(folder + name).Open()) png.Save(stream);
            ContentType("png", "image/png", true);
            string link = AddLink(links, "image", name);
            double scale = Math.Min(Math.Min(580, image.MaxWidth) / bitmap.Width, Math.Min(700, image.MaxHeight) / bitmap.Height);
            int width = Math.Max(1, (int)Math.Round(bitmap.Width * scale * 9525));
            int height = Math.Max(1, (int)Math.Round(bitmap.Height * scale * 9525));
            string title = "图片 " + (++drawingId);
            var picture = new XElement(pic + "pic",
                new XElement(pic + "nvPicPr", new XElement(pic + "cNvPr", new XAttribute("id", 0), new XAttribute("name", title)), new XElement(pic + "cNvPicPr")),
                new XElement(pic + "blipFill", new XElement(a + "blip", new XAttribute(r + "embed", link)),
                    new XElement(a + "stretch", new XElement(a + "fillRect"))),
                new XElement(pic + "spPr", new XElement(a + "xfrm",
                    new XElement(a + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                    new XElement(a + "ext", new XAttribute("cx", width), new XAttribute("cy", height))),
                    new XElement(a + "prstGeom", new XAttribute("prst", "rect"), new XElement(a + "avLst"))));
            var drawing = new XElement(wp + "inline", new XAttribute(XNamespace.Xmlns + "wp", wp),
                new XAttribute(XNamespace.Xmlns + "pic", pic), new XAttribute(XNamespace.Xmlns + "a", a),
                new XElement(wp + "extent", new XAttribute("cx", width), new XAttribute("cy", height)),
                new XElement(wp + "docPr", new XAttribute("id", drawingId), new XAttribute("name", title)),
                new XElement(a + "graphic", new XElement(a + "graphicData", new XAttribute("uri", pic), picture)));
            return new XElement(w + "r", new XElement(w + "drawing", drawing));
        }
    }
}

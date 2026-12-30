using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Printing;
using System.Text;
using System.Windows;
using System.Xml.Linq;

namespace Moqi
{
    sealed class Paper
    {
        internal readonly string Name;
        internal readonly double Width, Height;
        internal readonly PageMediaSizeName? Media;

        internal Paper(string name, double width, double height, PageMediaSizeName? media)
        {
            Name = name;
            Width = width;
            Height = height;
            Media = media;
        }

        public override string ToString()
        {
            return String.Format(CultureInfo.InvariantCulture, "{0}    {1:0.#} × {2:0.#} mm", Name, Width, Height);
        }

        internal static readonly Paper[] Supported =
        {
            new Paper("A4", 210, 297, PageMediaSizeName.ISOA4),
            new Paper("A3", 297, 420, PageMediaSizeName.ISOA3),
            new Paper("A5", 148, 210, PageMediaSizeName.ISOA5),
            new Paper("B5 (JIS)", 182, 257, PageMediaSizeName.JISB5),
            new Paper("Letter", 215.9, 279.4, PageMediaSizeName.NorthAmericaLetter),
            new Paper("Legal", 215.9, 355.6, PageMediaSizeName.NorthAmericaLegal)
        };

        internal static Paper Match(double w, double h)
        {
            double width = Math.Min(w,h), height = Math.Max(w,h);
            return Supported.FirstOrDefault(p => Math.Abs(p.Width - width) < .4 && Math.Abs(p.Height - height) < .4)
                ?? new Paper("原稿", width, height, null);
        }
    }

    enum NumberLocation { None, FooterRight, FooterCenter, HeaderRight }
    enum NumberFormat { Page, Fraction, Plain }

    sealed class PageLayout
    {
        internal const double Dip = 96.0 / 25.4;
        internal Paper PaperSize = Paper.Supported[0];
        internal bool Landscape;
        internal Thickness Margins = new Thickness(25.4);
        internal string Header = "", Footer = "";
        internal NumberLocation Location;
        internal NumberFormat Format;
        internal int Start = 1;

        internal PageLayout Copy() { return (PageLayout)MemberwiseClone(); }

        internal Size Sheet
        {
            get
            {
                return Landscape ? new Size(PaperSize.Height * Dip, PaperSize.Width * Dip)
                                 : new Size(PaperSize.Width * Dip, PaperSize.Height * Dip);
            }
        }

        internal Thickness Padding
        {
            get { return new Thickness(Margins.Left * Dip, Margins.Top * Dip, Margins.Right * Dip, Margins.Bottom * Dip); }
        }

        internal bool NumberOn(bool header)
        {
            return Location != NumberLocation.None && (Location == NumberLocation.HeaderRight) == header;
        }

        internal string Label(int index, int count)
        {
            string value = (Start + index).ToString(CultureInfo.InvariantCulture);
            if (Format == NumberFormat.Fraction) return value + " / " + count;
            if (Format == NumberFormat.Plain) return value;
            return "第 " + value + " 页";
        }

        internal bool SameBand(PageLayout other, bool header)
        {
            if ((header ? Header != other.Header : Footer != other.Footer) || NumberOn(header) != other.NumberOn(header)) return false;
            return !NumberOn(header) || (Location == other.Location && Format == other.Format);
        }

        internal bool SameGeometry(PageLayout other)
        {
            return Sheet == other.Sheet && Margins == other.Margins;
        }

        internal bool SameAs(PageLayout other)
        {
            return SameGeometry(other) && SameBand(other, true) && SameBand(other, false) &&
                (Location == NumberLocation.None || Start == other.Start);
        }

        internal void SetTicket(PrintTicket ticket)
        {
            ticket.PageMediaSize = PaperSize.Media.HasValue ? new PageMediaSize(PaperSize.Media.Value)
                : new PageMediaSize(PaperSize.Width * Dip, PaperSize.Height * Dip);
            ticket.PageOrientation = Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        }

        internal void Validate()
        {
            var p = Padding;
            if (p.Top < 0 || p.Bottom < 0 || p.Left < 0 || p.Right < 0 ||
                Sheet.Width - p.Left - p.Right < 40 * Dip || Sheet.Height - p.Top - p.Bottom < 40 * Dip)
                throw new InvalidOperationException("请调整页边距，正文的宽和高需至少保留 40 毫米。");
            if ((Header.Length > 0 || NumberOn(true)) && Margins.Top < 10)
                throw new InvalidOperationException("有页眉或顶部页码时，上边距至少需要 10 毫米。");
            if ((Footer.Length > 0 || NumberOn(false)) && Margins.Bottom < 10)
                throw new InvalidOperationException("有页脚或底部页码时，下边距至少需要 10 毫米。");
        }

        static double ReadMm(XElement node, string key, double fallback)
        {
            int twips;
            if (node == null || !Int32.TryParse((string)node.Attribute(node.Name.Namespace + key), out twips)) return fallback;
            return Math.Round(Math.Abs((double)twips) * 25.4 / 1440, 1);
        }

        internal static PageLayout Read(ZipArchive zip, XElement section, XElement relations, string main)
        {
            var result = new PageLayout();
            if (section == null) return result;
            var w = section.Name.Namespace;
            var size = section.Element(w + "pgSz");
            double width = ReadMm(size, "w", 210), height = ReadMm(size, "h", 297);
            if (width >= 50 && height >= 50 && width <= 1200 && height <= 1200)
            {
                result.PaperSize = Paper.Match(width, height);
                result.Landscape = width > height || (size != null && (string)size.Attribute(w + "orient") == "landscape");
            }
            var margin = section.Element(w + "pgMar");
            result.Margins = new Thickness(ReadMm(margin, "left", 25.4), ReadMm(margin, "top", 25.4),
                ReadMm(margin, "right", 25.4), ReadMm(margin, "bottom", 25.4));
            var numbering = section.Element(w + "pgNumType");
            int first;
            if (numbering != null && Int32.TryParse((string)numbering.Attribute(w + "start"), out first) && first >= 1 && first <= 9999)
                result.Start = first;
            if (relations != null)
            {
                result.Header = result.ReadBand(zip, section, relations, main, true);
                result.Footer = result.ReadBand(zip, section, relations, main, false);
            }
            return result;
        }

        string ReadBand(ZipArchive zip, XElement section, XElement relations, string main, bool header)
        {
            var w = section.Name.Namespace;
            string kind = header ? "header" : "footer";
            var reference = section.Elements(w + (kind + "Reference")).FirstOrDefault(e => (string)e.Attribute(w + "type") == "default");
            if (reference == null) return "";
            string id = (string)reference.Attributes().FirstOrDefault(a => a.Name.LocalName == "id");
            var rel = relations.Elements().FirstOrDefault(e => (string)e.Attribute("Id") == id &&
                ((string)e.Attribute("Type") ?? "").EndsWith("/" + kind, StringComparison.Ordinal));
            string path = rel == null ? null : WordBook.InternalPart(rel, main);
            if (path == null) return "";
            var band = WordBook.ReadPart(zip, path);
            if (band == null) return "";
            var parts = new List<string>();
            foreach (var p in band.Descendants(w + "p"))
            {
                var content = new StringBuilder();
                int fieldDepth = 0;
                bool page = false, total = false;
                foreach (var node in p.Descendants())
                {
                    if (node.Name == w + "fldChar")
                    {
                        string token = (string)node.Attribute(w + "fldCharType");
                        if (token == "begin") fieldDepth++;
                        if (token == "end" && fieldDepth > 0) fieldDepth--;
                    }
                    if (node.Name == w + "instrText" || node.Name == w + "fldSimple")
                    {
                        string instruction = node.Name == w + "instrText" ? node.Value : (string)node.Attribute(w + "instr") ?? "";
                        string keyword = instruction.Trim().Split(' ', '\\')[0].ToUpperInvariant();
                        if (keyword == "PAGE") page = true;
                        if (keyword == "NUMPAGES") total = true;
                    }
                    if (node.Name == w + "tab" && node.Parent.Name == w + "r") content.Append('\t');
                    if (node.Name == w + "t" && fieldDepth == 0 && !node.Ancestors(w + "fldSimple").Any()) content.Append(node.Value);
                }
                string text = content.ToString();
                if (page)
                {
                    var pos = p.Descendants(w + "tab").FirstOrDefault(t => t.Parent.Name == w + "tabs");
                    var alignment = p.Elements(w + "pPr").Elements(w + "jc").FirstOrDefault();
                    bool center = (pos != null && (string)pos.Attribute(w + "val") == "center") ||
                        (alignment != null && (string)alignment.Attribute(w + "val") == "center");
                    Location = header ? NumberLocation.HeaderRight : center ? NumberLocation.FooterCenter : NumberLocation.FooterRight;
                    int split = text.LastIndexOf('\t');
                    string suffix = text.Substring(split + 1);
                    Format = total ? NumberFormat.Fraction : suffix.Contains("第") && suffix.Contains("页") ? NumberFormat.Page : NumberFormat.Plain;
                    text = split >= 0 ? text.Substring(0, split) : suffix.Replace("第", "").Replace("页", "").Replace("/", "").Trim();
                }
                if (!String.IsNullOrWhiteSpace(text)) parts.Add(text.Replace('\t', ' '));
            }
            return String.Join("  ", parts);
        }
    }
}

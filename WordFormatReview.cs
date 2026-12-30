using System;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml.Linq;

namespace Moqi
{
    sealed partial class ReviewState
    {
        internal static readonly XNamespace LayoutData = "urn:lianye:review:page:1";

        void ImportStyle(XElement change, ReviewParagraph part, int start, int end, StyleSet prior, StyleSet current, bool paragraph)
        {
            OriginalMarks.Add(part.Block);
            if (!prior.Different(current).Any()) return;
            var mark = ReadAuthor(change, start);
            mark.Anchor = part.Block;
            mark.Length = end - start;
            mark.ParagraphStyle = paragraph;
            mark.Prior = prior;
            mark.Latest = current;
            AddStyle(mark);
        }
    }

    sealed partial class WordBook
    {
        internal readonly PageLayout PreviousLayout;

        PageLayout ReadPreviousLayout(ZipArchive zip, XElement links)
        {
            var change = body.Elements(w + "sectPr").Elements(w + "sectPrChange").FirstOrDefault();
            var section = change == null ? null : change.Element(w + "sectPr");
            if (section == null) return null;
            var result = PageLayout.Read(zip, section, links, MainPart);
            if (section.Element(w + "pgSz") == null)
            {
                result.PaperSize = Layout.PaperSize;
                result.Landscape = Layout.Landscape;
            }
            if (section.Element(w + "pgMar") == null) result.Margins = Layout.Margins;
            var ly = ReviewState.LayoutData;
            int location, format;
            if (Int32.TryParse((string)change.Attribute(ly + "position"), out location) && location >= 0 && location <= 3 &&
                Int32.TryParse((string)change.Attribute(ly + "format"), out format) && format >= 0 && format <= 2)
            {
                result.Location = (NumberLocation)location;
                result.Format = (NumberFormat)format;
                result.Header = (string)change.Attribute(ly + "header") ?? "";
                result.Footer = (string)change.Attribute(ly + "footer") ?? "";
            }
            else
            {
                result.Location = Layout.Location;
                result.Format = Layout.Format;
                result.Header = Layout.Header;
                result.Footer = Layout.Footer;
                if (section.Element(w + "pgNumType") == null) result.Start = Layout.Start;
            }
            return result;
        }

        internal StyleSet PreviousFont(XElement prior, Paragraph p)
        {
            var run = new Run { FontFamily = p.FontFamily, FontSize = p.FontSize, FontWeight = p.FontWeight, Foreground = p.Foreground };
            var inherited = new[] { defaultRunStyle }.Concat(StyleChain(Property(Source[p].Element(w + "pPr"), "pStyle"))
                .Select(style => style.Element(w + "rPr"))).Concat(new[] { prior }).Where(s => s != null).ToArray();
            StyleRun(run, inherited, prior, WordHeading.Level(p).HasValue);
            return StyleSet.Character(run);
        }

        internal StyleSet PreviousParagraph(XElement prior, Paragraph current)
        {
            var p = ReadParagraph(new XElement(w + "p", prior), true);
            if (Double.IsNaN(p.LineHeight)) p.LineHeight = 27;
            var spacing = prior.Element(w + "spacing");
            int line;
            if (spacing != null && (string)spacing.Attribute(w + "lineRule") == "auto" &&
                Int32.TryParse((string)spacing.Attribute(w + "line"), out line) && line >= 240 && line <= 960)
                p.LineHeight = LineUnit(current) * line / 240;
            var result = StyleSet.ParagraphStyle(p);
            var num = prior.Element(w + "numPr");
            var kind = ListFormat(Property(num, "numId"), Property(num, "ilvl"));
            result["列表"] = kind == "bullet" ? 1 : kind == "decimal" ? 2 : 0;
            return result;
        }
    }

    sealed partial class WordWriter
    {
        XElement PreviousFontXml(StyleSet style)
        {
            var r = new Run {
                FontFamily = new FontFamily((string)style["字体"]), FontSize = (double)style["字号"],
                FontWeight = (bool)style["加粗"] ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = (bool)style["斜体"] ? FontStyles.Italic : FontStyles.Normal,
                Foreground = new SolidColorBrush((Color)style["字色"]),
                TextDecorations = style.Decorations(), BaselineAlignment = (BaselineAlignment)style["上下标"]
            };
            return WriteRun(r).Element(w + "rPr");
        }

        void WriteParagraphChange(XElement paragraph, ReviewMark change)
        {
            var props = paragraph.Element(w + "pPr");
            if (props != null) props.Elements(w + "pPrChange").Remove();
            if (change == null) return;
            if (props == null) { props = new XElement(w + "pPr"); paragraph.AddFirst(props); }
            var old = new Paragraph();
            change.Prior.ApplyParagraph(old);
            int kind = (int)change.Prior["列表"];
            int num = kind == 0 ? 0 : AddList(new List { MarkerStyle = kind == 1 ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal });
            var prior = ParagraphXml(old, num, true).Element(w + "pPr");
            // Preserve the previous physical line height even if the largest font also changed.
            if (!Double.IsNaN(old.LineHeight))
            {
                var spacing = prior.Element(w + "spacing");
                spacing.SetAttributeValue(w + "lineRule", "exact");
                spacing.SetAttributeValue(w + "line", Twips(old.LineHeight));
            }
            props.Add(ChangeXml("pPrChange", change, prior));
        }

        void WritePageChange(XElement body)
        {
            if (review == null) return;
            var section = body.Element(w + "sectPr");
            if (section == null) return;
            section.Elements(w + "sectPrChange").Remove();
            var mark = review.PageChange;
            if (mark == null) return;
            var old = mark.OldPage;
            var pad = old.Padding;
            var prior = new XElement(w + "sectPr",
                new XElement(w + "pgSz", new XAttribute(w + "w", Twips(old.Sheet.Width)),
                    new XAttribute(w + "h", Twips(old.Sheet.Height)), new XAttribute(w + "orient", old.Landscape ? "landscape" : "portrait")),
                new XElement(w + "pgMar", new XAttribute(w + "top", Twips(pad.Top)), new XAttribute(w + "bottom", Twips(pad.Bottom)),
                    new XAttribute(w + "left", Twips(pad.Left)), new XAttribute(w + "right", Twips(pad.Right)),
                    new XAttribute(w + "header", Twips(pad.Top/2)), new XAttribute(w + "footer", Twips(pad.Bottom/2)),
                    new XAttribute(w + "gutter", 0)),
                new XElement(w + "pgNumType", new XAttribute(w + "start", old.Start), new XAttribute(w + "fmt", "decimal")));
            var change = ChangeXml("sectPrChange", mark, prior);
            // Section property history in Word does not store the previous header/footer text.
            // Keep that part on the change itself so accepting it removes the old values too.
            var ly = ReviewState.LayoutData;
            XNamespace mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
            change.SetAttributeValue(XNamespace.Xmlns + "ly", ly.NamespaceName);
            change.SetAttributeValue(XNamespace.Xmlns + "mc", mc.NamespaceName);
            change.SetAttributeValue(mc + "Ignorable", "ly");
            change.SetAttributeValue(ly + "header", old.Header);
            change.SetAttributeValue(ly + "footer", old.Footer);
            change.SetAttributeValue(ly + "position", (int)old.Location);
            change.SetAttributeValue(ly + "format", (int)old.Format);
            section.Add(change);
        }
    }
}

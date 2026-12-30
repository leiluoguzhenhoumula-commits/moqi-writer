using System;
using System.Linq;
using System.Xml.Linq;

namespace Moqi
{
    sealed partial class WordWriter
    {
        static readonly string[] SectionOrder = {
            "headerReference", "footerReference", "footnotePr", "endnotePr", "type", "pgSz", "pgMar",
            "paperSrc", "pgBorders", "lnNumType", "pgNumType", "cols", "formProt", "vAlign",
            "noEndnote", "titlePg", "textDirection", "bidi", "rtlGutter", "docGrid", "printerSettings", "sectPrChange"
        };

        XElement SectionItem(XElement section, string name, bool append = false)
        {
            var value = section.Element(w + name);
            if (value != null && !append) return value;
            value = new XElement(w + name);
            int order = Array.IndexOf(SectionOrder, name);
            var after = section.Elements().FirstOrDefault(item => Array.IndexOf(SectionOrder, item.Name.LocalName) > order);
            if (after == null) section.Add(value);
            else after.AddBeforeSelf(value);
            return value;
        }

        void WriteLayout(XElement body, PageLayout layout)
        {
            var original = source == null ? null : source.Layout;
            if (original != null && layout.SameAs(original)) return;
            if (body.Element(w + "sectPr") == null) body.Add(new XElement(w + "sectPr"));
            var sections = body.Descendants(w + "sectPr").Where(s => s.Parent == body || s.Parent.Name == w + "pPr").ToArray();
            bool resize = original == null || !layout.SameGeometry(original);
            var pad = layout.Padding;
            foreach (var section in sections)
            {
                if (resize || section.Element(w + "pgMar") == null)
                {
                    var sheet = SectionItem(section, "pgSz");
                    sheet.SetAttributeValue(w + "w", Twips(layout.Sheet.Width));
                    sheet.SetAttributeValue(w + "h", Twips(layout.Sheet.Height));
                    sheet.SetAttributeValue(w + "orient", layout.Landscape ? "landscape" : "portrait");
                    sheet.SetAttributeValue(w + "code", null);
                    var margin = SectionItem(section, "pgMar");
                    margin.SetAttributeValue(w + "left", Twips(pad.Left));
                    margin.SetAttributeValue(w + "right", Twips(pad.Right));
                    margin.SetAttributeValue(w + "top", Twips(pad.Top));
                    margin.SetAttributeValue(w + "bottom", Twips(pad.Bottom));
                    margin.SetAttributeValue(w + "header", Twips(pad.Top / 2));
                    margin.SetAttributeValue(w + "footer", Twips(pad.Bottom / 2));
                    if (margin.Attribute(w + "gutter") == null) margin.SetAttributeValue(w + "gutter", 0);
                }
                if (layout.Location != NumberLocation.None &&
                    (original == null || original.Location == NumberLocation.None || layout.Start != original.Start))
                {
                    var numbering = SectionItem(section, "pgNumType");
                    numbering.SetAttributeValue(w + "start", section == sections[0] ? (object)layout.Start : null);
                    numbering.SetAttributeValue(w + "fmt", "decimal");
                }
                else if (layout.Location == NumberLocation.None && original != null && original.Location != NumberLocation.None)
                    section.Elements(w + "pgNumType").Remove();
            }
            foreach (bool header in new[] { true, false })
            {
                string kind = header ? "header" : "footer";
                string reference = kind + "Reference";
                string text = header ? layout.Header : layout.Footer;
                string target = kind + "LianYe.xml";
                var defaults = sections.Elements(w + reference).Where(e => (string)e.Attribute(w + "type") == "default").ToArray();
                var ids = defaults.Select(item => (string)item.Attribute(r + "id")).Where(value => value != null).Distinct().ToArray();
                if (original != null && layout.SameBand(original, header))
                {
                    // Reposition our own tabs on resize, leaving imported rich content intact.
                    if (!resize || !layout.NumberOn(header) || !links.Elements().Any(e =>
                        ids.Contains((string)e.Attribute("Id")) && (string)e.Attribute("Target") == target)) continue;
                }
                defaults.Remove();
                foreach (string oldId in ids)
                    if (!body.Descendants(w + reference).Any(e => (string)e.Attribute(r + "id") == oldId))
                        RemoveBand(oldId, kind);
                if (text.Length == 0 && !layout.NumberOn(header)) continue;
                if (zip.GetEntry(folder + target) != null) target = kind + Guid.NewGuid().ToString("N") + ".xml";
                string id = AddLink(links, kind, target);
                ContentType(folder + target, WordType + kind + "+xml");
                Put(folder + target, BandXml(layout, header, text));
                foreach (var section in sections)
                {
                    var item = SectionItem(section, reference, true);
                    item.SetAttributeValue(w + "type", "default");
                    item.SetAttributeValue(r + "id", id);
                }
            }
        }

        void RemoveBand(string id, string kind)
        {
            var link = links.Elements().FirstOrDefault(e => (string)e.Attribute("Id") == id &&
                (string)e.Attribute("Type") == r.NamespaceName + "/" + kind);
            if (link == null) return;
            string part = WordBook.InternalPart(link, main);
            link.Remove();
            if (part == null || links.Elements().Any(e => WordBook.InternalPart(e, main) == part)) return;
            var record = types.Elements(ct + "Override").FirstOrDefault(e =>
                (string)e.Attribute("PartName") == "/" + part && (string)e.Attribute("ContentType") == WordType + kind + "+xml");
            if (record == null) return;
            record.Remove();
            int split = part.LastIndexOf('/') + 1;
            var rels = part.Substring(0, split) + "_rels/" + part.Substring(split) + ".rels";
            foreach (string path in new[] { part, rels })
            {
                var entry = zip.GetEntry(path);
                if (entry != null) entry.Delete();
            }
        }

        XElement BandText(string text)
        {
            return new XElement(w + "r", new XElement(w + "rPr", Value("color", "485650"), Value("sz", 20)),
                new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));
        }

        XElement BandField(string name, int fallback)
        {
            return new XElement(w + "fldSimple", new XAttribute(w + "instr", " " + name + " "),
                new XAttribute(w + "dirty", "true"), BandText(fallback.ToString()));
        }

        XElement BandXml(PageLayout layout, bool header, string text)
        {
            var props = new XElement(w + "pPr");
            var paragraph = new XElement(w + "p", props);
            if (text.Length > 0) paragraph.Add(BandText(text));
            if (layout.NumberOn(header))
            {
                bool center = layout.Location == NumberLocation.FooterCenter;
                double width = layout.Sheet.Width - layout.Padding.Left - layout.Padding.Right;
                props.Add(new XElement(w + "tabs", new XElement(w + "tab",
                    new XAttribute(w + "val", center ? "center" : "right"),
                    new XAttribute(w + "pos", Twips(center ? width / 2 : width)))));
                paragraph.Add(new XElement(w + "r", new XElement(w + "tab")));
                if (layout.Format == NumberFormat.Page) paragraph.Add(BandText("第 "));
                paragraph.Add(BandField("PAGE", layout.Start));
                if (layout.Format == NumberFormat.Page) paragraph.Add(BandText(" 页"));
                if (layout.Format == NumberFormat.Fraction) paragraph.Add(BandText(" / "), BandField("NUMPAGES", 1));
            }
            props.Add(new XElement(w + "spacing", new XAttribute(w + "before", 0), new XAttribute(w + "after", 0)));
            return new XElement(w + (header ? "hdr" : "ftr"), new XAttribute(XNamespace.Xmlns + "w", w), paragraph);
        }
    }
}

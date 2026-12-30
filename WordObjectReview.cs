using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Documents;
using System.Xml.Linq;

namespace Moqi
{
    sealed partial class WordBook
    {
        internal readonly XElement ObjectPart;

        internal ObjectFrame PriorPicture(XElement node)
        {
            var holder = new Paragraph();
            var drawing = node.Descendants(w + "drawing").FirstOrDefault() ?? node.Descendants(w + "pict").FirstOrDefault();
            if (drawing == null) return null;
            AddPicture(drawing, holder.Inlines);
            var container = holder.Inlines.FirstInline as InlineUIContainer;
            return container == null ? null : ObjectFrame.Photo(container);
        }

        internal ObjectFrame PriorTable(XElement node, ObjectFrame live)
        {
            var xml = node.Element(w + "tbl");
            if (xml == null) return null;
            var table = ReadTable(xml);
            var grid = ObjectFrame.Grid(table);
            var current = live == null ? new TableCell[0] : live.Cells.SelectMany(r => r).ToArray();
            var used = new HashSet<int>();
            if (grid.Rows == 0) return null;
            for (int r = 0; r < grid.Rows; r++)
                for (int c = 0; c < grid.Cells[r].Length; c++)
                {
                    var sourceCell = Source[grid.Cells[r][c]];
                    var refId = sourceCell.Attribute("live");
                    if (refId == null) continue;
                    int id;
                    if (!Int32.TryParse(refId.Value, out id) || id < 0 || id >= current.Length || !used.Add(id)) return null;
                    grid.Cells[r][c] = current[id];
                    grid.Spans[r][c] = current[id].ColumnSpan;
                }
            return grid;
        }
    }

    sealed partial class ReviewState
    {
        internal const string ObjectRelation = "urn:lianye:relationships/objects";
        internal const string ObjectFile = "lianyeObjects.xml";
        internal static readonly XNamespace ObjectNs = "urn:lianye:objects:1";

        static int Number(XElement node, string key)
        {
            int value;
            return Int32.TryParse((string)node.Attribute(key), out value) ? value : -1;
        }

        internal void LoadObjects(FlowDocument document, WordBook book)
        {
            var taken = new HashSet<object>();
            var blocks = document.Blocks.Cast<Block>().ToArray();
            foreach (var xml in book.ObjectPart.Elements(ObjectNs + "edit"))
            {
                bool table = (string)xml.Attribute("kind") == "table";
                int id = Number(xml, "current");
                var current = id < 0 ? null : Index.Objects.Where(o => o.IsTable == table).ElementAtOrDefault(id);
                if (id >= 0 && (current == null || taken.Contains(current.Identity))) continue;
                if (current != null && table && (current.Rows != Number(xml, "rows") || current.Columns != Number(xml, "cols"))) continue;
                var priorXml = xml.Element(ObjectNs + "prior");
                ObjectFrame before = null;
                if (priorXml != null)
                {
                    before = table ? book.PriorTable(priorXml, current) : book.PriorPicture(priorXml);
                    if (before == null) continue;
                }
                if (current == null && before == null) continue;
                var mark = ReadAuthor(xml, 0);
                mark.ObjectEdit = new ObjectDelta { Before = before, Current = current, Split = Number(xml, "split") == 1,
                    Resize = Number(xml, "resize") == 1 };
                if (current != null)
                {
                    mark.Start = current.Start;
                    mark.Anchor = current.Anchor;
                    taken.Add(current.Identity);
                }
                else if (table)
                {
                    int slot = Number(xml, "block");
                    if (slot < 0 || slot > blocks.Length) continue;
                    before.BlockIndex = slot;
                    before.Following = slot < blocks.Length ? blocks[slot] : null;
                    before.Preceding = slot == 0 ? null : blocks[slot - 1];
                    mark.Start = before.Following == null ? Index.Text.Length : Index.Position(before.Following.ContentStart);
                }
                else
                {
                    int p = Number(xml, "paragraph"), offset = Number(xml, "offset");
                    if (p < 0 || p >= Index.Parts.Count || offset < 0 || offset > Index.Parts[p].Text.Length) continue;
                    mark.Anchor = Index.Parts[p].Block;
                    mark.Start = Index.Parts[p].Start + offset;
                }
                Objects.Add(mark);
            }
        }
    }

    sealed partial class WordWriter
    {
        // Keep structural history outside the printable body. Unchanged cells are
        // referenced, so later edits to those cells survive rejection of a row/column.
        XElement PreviousGrid(ObjectFrame before, ObjectFrame current)
        {
            var refs = new Dictionary<TableCell, int>();
            if (current != null)
                foreach (var cell in current.Cells.SelectMany(row => row)) refs[cell] = refs.Count;
            var result = new XElement(w + "tbl");
            var activeReview = review;
            review = null;
            try
            {
                for (int r = 0; r < before.Rows; r++)
                {
                    var row = new XElement(w + "tr");
                    for (int c = 0; c < before.Cells[r].Length; c++)
                    {
                        var cell = before.Cells[r][c];
                        var props = new XElement(w + "tcPr");
                        if (before.Spans[r][c] > 1) props.Add(Value("gridSpan", before.Spans[r][c]));
                        var shade = cell.Background as System.Windows.Media.SolidColorBrush;
                        if (shade != null && shade.Color.A == 255) props.Add(new XElement(w + "shd",
                            new XAttribute(w + "fill", shade.Color.ToString().Substring(3))));
                        var tc = new XElement(w + "tc", props);
                        int position;
                        if (refs.TryGetValue(cell, out position))
                        {
                            tc.SetAttributeValue("live", position);
                            tc.Add(new XElement(w + "p"));
                        }
                        else WriteBlocks(cell.Blocks, tc, 0);
                        row.Add(tc);
                    }
                    result.Add(row);
                }
            }
            finally { review = activeReview; }
            return result;
        }

        void WriteObjectHistory(FlowDocument document, XElement body)
        {
            if (review == null) return;
            string path = folder + ReviewState.ObjectFile;
            var ns = ReviewState.ObjectNs;
            var root = new XElement(ns + "objects", new XAttribute(XNamespace.Xmlns + "w", w), new XAttribute(XNamespace.Xmlns + "r", r));
            foreach (var mark in review.Objects)
            {
                var edit = mark.ObjectEdit;
                int current = edit.Current == null ? -1 : review.Index.Objects.Where(x => x.IsTable == edit.IsTable).ToList().IndexOf(edit.Current);
                if (current < 0 && edit.Current != null) throw new InvalidDataException("无法定位图片或表格修订。");
                var node = new XElement(ns + "edit", new XAttribute("kind", edit.IsTable ? "table" : "image"),
                    new XAttribute("current", current), new XAttribute(w + "author", mark.Author), new XAttribute(w + "date", Stamp(mark)));
                if (edit.Split) node.SetAttributeValue("split", 1);
                if (edit.Resize) node.SetAttributeValue("resize", 1);
                if (edit.Current != null && edit.IsTable)
                {
                    node.SetAttributeValue("rows", edit.Current.Rows);
                    node.SetAttributeValue("cols", edit.Current.Columns);
                }
                if (edit.Current == null && edit.IsTable)
                {
                    var slot = review.TableLocation(document, edit.Before);
                    node.SetAttributeValue("block", slot == null ? document.Blocks.Count : document.Blocks.Cast<Block>().TakeWhile(b => b != slot).Count());
                }
                if (edit.Current == null && !edit.IsTable)
                {
                    var part = review.Index.StartPart(mark);
                    if (part == null) throw new InvalidDataException("无法定位已删除的图片。");
                    node.SetAttributeValue("paragraph", review.Index.Parts.IndexOf(part));
                    node.SetAttributeValue("offset", mark.Start - part.Start);
                }
                if (edit.Before != null) node.Add(new XElement(ns + "prior",
                    edit.IsTable ? PreviousGrid(edit.Before, edit.Current) : Picture(edit.Before.Picture)));
                root.Add(node);
            }
            var existing = links.Elements().FirstOrDefault(item => (string)item.Attribute("Type") == ReviewState.ObjectRelation);
            if (root.HasElements)
            {
                if (existing == null)
                    links.Add(new XElement(rel + "Relationship", new XAttribute("Id", "rIdLY" + Guid.NewGuid().ToString("N")),
                        new XAttribute("Type", ReviewState.ObjectRelation), new XAttribute("Target", ReviewState.ObjectFile)));
                Put(path, root);
            }
            else if (existing != null)
            {
                existing.Remove();
                var old = zip.GetEntry(path);
                if (old != null) old.Delete();
            }
            if (source != null) RemoveRetiredPictures(body, root);
        }

        static IEnumerable<string> ImageLinks(XElement node)
        {
            if (node == null) yield break;
            foreach (var a in node.DescendantsAndSelf().Attributes().Where(attr => attr.Name.NamespaceName.EndsWith("/relationships")))
                yield return a.Value;
        }

        void RemoveRetiredPictures(XElement body, XElement history)
        {
            var retired = new HashSet<string>(ImageLinks(source.OriginalBody).Concat(ImageLinks(source.ObjectPart)));
            retired.ExceptWith(ImageLinks(body));
            retired.ExceptWith(ImageLinks(history));
            var obsolete = links.Elements().Where(x => retired.Contains((string)x.Attribute("Id")) &&
                ((string)x.Attribute("Type") ?? "").EndsWith("/image")).ToArray();
            if (obsolete.Length == 0) return;
            var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries.Where(e => e.FullName != linksPath && e.FullName.EndsWith(".rels")).ToArray())
            {
                int i = entry.FullName.LastIndexOf("_rels/", StringComparison.Ordinal);
                if (i < 0) continue;
                string owner = entry.FullName.Remove(i, 6);
                owner = owner.Substring(0, owner.Length - 5);
                var xml = WordBook.ReadPart(zip, entry.FullName);
                foreach (var link in xml.Elements()) shared.Add(WordBook.InternalPart(link, owner));
            }
            foreach (var link in obsolete)
            {
                var file = WordBook.InternalPart(link, main);
                link.Remove();
                if (file == null || !file.StartsWith(folder + "media/", StringComparison.Ordinal) || shared.Contains(file) ||
                    links.Elements().Any(other => WordBook.InternalPart(other, main) == file)) continue;
                var entry = zip.GetEntry(file);
                if (entry != null) entry.Delete();
                types.Elements(ct + "Override").Where(t => (string)t.Attribute("PartName") == "/" + file).Remove();
            }
        }
    }
}

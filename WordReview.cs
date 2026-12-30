using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Documents;
using System.Xml.Linq;

namespace Moqi
{
    sealed partial class ReviewState
    {
        internal static ReviewState Load(FlowDocument document, WordBook book)
        {
            var state = new ReviewState();
            if (book == null) return state;
            state.Tracking = book.TrackChanges;
            var w = book.OriginalBody.Name.Namespace;
            if (!state.Tracking && book.CommentPart == null && book.ObjectPart == null && !book.OriginalBody.Descendants().Any(e =>
                e.Name == w + "ins" || e.Name == w + "del" || e.Name == w + "rPrChange" ||
                e.Name == w + "pPrChange" || e.Name == w + "sectPrChange")) return state;
            state.Index = new ReviewIndex(document);
            if (book.ObjectPart != null) state.LoadObjects(document, book);
            if (book.PreviousLayout != null && !book.PreviousLayout.SameAs(book.Layout))
            {
                var xmlPage = book.OriginalBody.Element(w + "sectPr").Element(w + "sectPrChange");
                state.PageChange = ReadAuthor(xmlPage, 0);
                state.PageChange.OldPage = book.PreviousLayout.Copy();
                state.PageChange.NewPage = book.Layout.Copy();
            }
            var starts = new Dictionary<string, int>();
            var ends = new Dictionary<string, int>();
            var refs = new Dictionary<string, int>();
            var anchors = new Dictionary<string, Paragraph>();
            foreach (var part in state.Index.Parts)
            {
                XElement xml;
                if (!book.Source.TryGetValue(part.Block, out xml)) continue;
                foreach (var node in xml.Descendants().Where(n => n.Name == w + "commentRangeStart" || n.Name == w + "commentReference"))
                {
                    string key = (string)node.Attribute(w + "id") ?? "";
                    if (!anchors.ContainsKey(key)) anchors[key] = part.Block;
                }
                var paragraphChange = xml.Elements(w + "pPr").Elements(w + "pPrChange").FirstOrDefault();
                if (paragraphChange != null && paragraphChange.Element(w + "pPr") != null)
                    state.ImportStyle(paragraphChange, part, part.Start, part.End,
                        book.PreviousParagraph(paragraphChange.Element(w + "pPr"), part.Block), part.Style, true);
                int pos = part.Start;
                foreach (var child in xml.Elements())
                    state.ReadMark(book, child, part, ref pos, starts, ends, refs);
            }
            if (book.CommentPart != null)
                foreach (var c in book.CommentPart.Elements(w + "comment"))
                {
                    string id = (string)c.Attribute(w + "id") ?? "";
                    int start, end;
                    if (!starts.TryGetValue(id, out start) && !refs.TryGetValue(id, out start)) continue;
                    if (!ends.TryGetValue(id, out end)) end = start;
                    var item = ReadAuthor(c, start);
                    anchors.TryGetValue(id, out item.Anchor);
                    item.Length = Math.Max(0, end - start);
                    item.Note = String.Join("\n", c.Elements(w + "p").Select(p => String.Concat(p.Descendants(w + "t").Select(t => t.Value))));
                    state.Comments.Add(item);
                }
            return state;
        }

        static ReviewMark ReadAuthor(XElement node, int start)
        {
            var w = node.Name.Namespace;
            var result = new ReviewMark { Start = start, Author = (string)node.Attribute(w + "author") ?? "作者" };
            DateTime date;
            if (DateTime.TryParse((string)node.Attribute(w + "date"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out date)) result.Time = date;
            return result;
        }

        void ReadMark(WordBook book, XElement node, ReviewParagraph part, ref int pos, Dictionary<string,int> starts,
            Dictionary<string,int> ends, Dictionary<string,int> refs)
        {
            var w = node.Name.Namespace;
            string id = (string)node.Attribute(w + "id") ?? "";
            string name = node.Name.LocalName;
            if (name == "pPr" || name == "rPr" || name == "moveFrom") return;
            if (name == "commentRangeStart" || name == "commentRangeEnd" || name == "commentReference")
            {
                OriginalMarks.Add(part.Block);
                if (name == "commentRangeStart") starts[id] = pos;
                else if (name == "commentRangeEnd") ends[id] = pos;
                else refs[id] = pos;
                return;
            }
            if (name == "t" || name == "tab" || name == "br" || name == "cr" || name == "drawing" ||
                name == "pict" || name == "AlternateContent" || name == "noBreakHyphen")
            {
                if (name != "br" || ((string)node.Attribute(w + "type") != "page" && (string)node.Attribute(w + "type") != "column"))
                    pos = Math.Min(part.End, pos + (name == "t" ? node.Value.Length : 1));
                return;
            }
            int start = pos;
            if (name != "del")
                foreach (var child in node.Elements()) ReadMark(book, child, part, ref pos, starts, ends, refs);
            if (name == "r" && pos > start)
            {
                var change = node.Elements(w + "rPr").Elements(w + "rPrChange").FirstOrDefault();
                if (change != null && change.Element(w + "rPr") != null)
                {
                    var prior = book.PreviousFont(change.Element(w + "rPr"), part.Block);
                    int limit = pos;
                    foreach (var run in part.Fonts.Where(f => f.Start < limit && f.End > start))
                        ImportStyle(change, part, Math.Max(start, run.Start), Math.Min(pos, run.End), prior, run.Value, false);
                }
            }
            if (name != "ins" && name != "del") return;
            var item = ReadAuthor(node, start);
            item.Anchor = part.Block;
            if (name == "del") item.Removed = String.Concat(node.Descendants(w + "delText").Select(t => t.Value));
            item.Length = pos - start;
            if (item.Length == 0 && item.Removed.Length == 0) return;
            if (item.Length > 0 && part.Text.Substring(start - part.Start, item.Length).Contains("\ufffc")) return;
            OriginalMarks.Add(part.Block);
            var last = Changes.LastOrDefault();
            if (last != null && last.End == item.Start && last.Author == item.Author && last.Time == item.Time && last.Anchor == part.Block)
            {
                last.Removed += item.Removed;
                last.Length += item.Length;
            }
            else Changes.Add(item);
        }
    }

    sealed partial class WordWriter
    {
        ReviewState review;
        int revisionId;
        readonly HashSet<int> writtenDeletions = new HashSet<int>();

        ReviewParagraph ReviewedParagraph(Paragraph paragraph)
        {
            ReviewParagraph part;
            if (review == null || review.Index == null || !review.Index.Blocks.TryGetValue(paragraph, out part)) return null;
            if (review.OriginalMarks.Contains(paragraph) || review.Formats.Any(m => m.Anchor == paragraph)) return part;
            if (review.Comments.Any(c => review.Index.StartPart(c) == part ||
                (c.Length > 0 && review.Index.At(c.End, true) == part))) return part;
            if (review.Changes.Any(c => c.Length == 0 ? review.Index.StartPart(c) == part :
                c.End > part.Start && c.Start < part.End)) return part;
            return null;
        }

        static string Stamp(ReviewMark item)
        {
            return item.Time.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        }

        XElement ChangeXml(string type, ReviewMark mark, XElement run)
        {
            return new XElement(w + type, new XAttribute(w + "id", ++revisionId),
                new XAttribute(w + "author", mark.Author), new XAttribute(w + "date", Stamp(mark)), run);
        }

        void AddReviewMarks(XElement paragraph, ReviewParagraph part)
        {
            var cuts = new SortedSet<int> { part.Start, part.End };
            var styles = review.Formats.Where(m => m.Anchor == part.Block).ToArray();
            WriteParagraphChange(paragraph, styles.FirstOrDefault(m => m.ParagraphStyle));
            foreach (var style in styles) { cuts.Add(style.Start); cuts.Add(style.End); }
            var open = new Dictionary<int, List<XElement>>();
            var close = new Dictionary<int, List<XElement>>();
            Action<Dictionary<int,List<XElement>>, int, XElement> insert = (map, at, value) =>
            {
                cuts.Add(at);
                if (!map.ContainsKey(at)) map[at] = new List<XElement>();
                map[at].Add(value);
            };
            for (int i = 0; i < review.Comments.Count; i++)
            {
                var note = review.Comments[i];
                if (review.Index.StartPart(note) == part)
                    insert(open, note.Start, new XElement(w + "commentRangeStart", new XAttribute(w + "id", i)));
                if ((note.Length == 0 ? review.Index.StartPart(note) : review.Index.At(note.End, true)) == part)
                {
                    var dest = note.Length == 0 ? open : close;
                    insert(dest, note.End, new XElement(w + "commentRangeEnd", new XAttribute(w + "id", i)));
                    insert(dest, note.End, new XElement(w + "r", new XElement(w + "commentReference", new XAttribute(w + "id", i))));
                }
            }
            var revisions = review.Changes.Where(c => c.End >= part.Start && c.Start <= part.End).ToArray();
            foreach (var mark in revisions)
            {
                cuts.Add(Math.Max(mark.Start, part.Start));
                cuts.Add(Math.Min(mark.End, part.End));
                if (mark.Removed.Length != 0 && review.Index.StartPart(mark) == part &&
                    writtenDeletions.Add(review.Changes.IndexOf(mark)))
                    insert(open, mark.Start, ChangeXml("del", mark, new XElement(w + "r",
                        new XElement(w + "delText", new XAttribute(XNamespace.Xml + "space", "preserve"), mark.Removed))));
            }
            int position = part.Start;
            Action boundaries = () =>
            {
                if (close.ContainsKey(position)) paragraph.Add(close[position]);
                if (open.ContainsKey(position)) paragraph.Add(open[position]);
            };
            var runs = paragraph.Elements(w + "r").ToArray();
            runs.Remove();
            boundaries();
            foreach (var run in runs)
            {
                var props = run.Element(w + "rPr");
                foreach (var node in run.Elements().Where(n => n != props))
                {
                    string value = node.Name == w + "t" ? node.Value : null;
                    int length = value == null ? 1 : value.Length;
                    int start = position;
                    int end = start + length;
                    if (length == 0) continue;
                    foreach (var next in cuts.GetViewBetween(start + 1, end).Concat(new[] { end }).Distinct())
                    {
                        var content = value == null ? node : new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"),
                            value.Substring(position - start, next - position));
                        var segment = new XElement(w + "r", props, content);
                        var font = styles.FirstOrDefault(m => !m.ParagraphStyle && m.Start <= position && position < m.End);
                        if (font != null && segment.Element(w + "rPr") != null)
                            segment.Element(w + "rPr").Add(ChangeXml("rPrChange", font, PreviousFontXml(font.Prior)));
                        var added = revisions.FirstOrDefault(c => c.Start <= position && position < c.End);
                        paragraph.Add(added == null ? segment : ChangeXml("ins", added, segment));
                        position = next;
                        boundaries();
                    }
                }
            }
        }

        string ReviewPart(string kind)
        {
            string path = WordBook.RelatedPart(links, main, kind);
            if (path == null)
            {
                path = folder + kind + ".xml";
                AddLink(links, kind, kind + ".xml");
            }
            ContentType(path, WordType + kind + "+xml");
            return path;
        }

        void SaveReviewParts()
        {
            if (review == null) return;
            if (review.Tracking || (source != null && source.TrackChanges))
            {
                string path = ReviewPart("settings");
                var settings = WordBook.ReadPart(zip, path) ?? new XElement(w + "settings", new XAttribute(XNamespace.Xmlns + "w", w));
                settings.Elements(w + "trackRevisions").Remove();
                if (review.Tracking) settings.AddFirst(new XElement(w + "trackRevisions"));
                Put(path, settings);
            }
            if (review.Comments.Count == 0 && (source == null || source.CommentPart == null)) return;
            string commentsPath = ReviewPart("comments");
            var comments = new XElement(w + "comments", new XAttribute(XNamespace.Xmlns + "w", w));
            for (int i = 0; i < review.Comments.Count; i++)
            {
                var note = review.Comments[i];
                var content = new XElement(w + "comment", new XAttribute(w + "id", i),
                    new XAttribute(w + "author", note.Author), new XAttribute(w + "date", Stamp(note)));
                foreach (string line in note.Note.Replace("\r\n", "\n").Split('\n'))
                    content.Add(new XElement(w + "p", new XElement(w + "r",
                        new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), line))));
                comments.Add(content);
            }
            Put(commentsPath, comments);
        }
    }
}

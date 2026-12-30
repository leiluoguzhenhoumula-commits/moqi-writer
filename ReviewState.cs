using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Documents;

namespace Moqi
{
    // Offsets count visible UTF-16 text, not WPF formatting boundaries. Splitting
    // a run or changing the font cannot move an annotation.
    sealed class ReviewParagraph
    {
        internal Paragraph Block;
        internal TableCell ParentCell;
        internal int Start;
        internal string Text;
        internal StyleSet Style;
        internal readonly List<StyledRun> Fonts = new List<StyledRun>();
        internal int End { get { return Start + Text.Length; } }

        internal static IEnumerable<Inline> Leaves(InlineCollection inlines)
        {
            foreach (var inline in inlines)
            {
                var span = inline as Span;
                if (span == null) yield return inline;
                else foreach (var child in Leaves(span.Inlines)) yield return child;
            }
        }

        internal void Capture()
        {
            var result = new StringBuilder();
            Style = StyleSet.ParagraphStyle(Block);
            for (TextElement ancestor = Block.Parent as TextElement; ancestor != null; ancestor = ancestor.Parent as TextElement)
                if (ancestor is TableCell) { ParentCell = (TableCell)ancestor; break; }
            foreach (var inline in Leaves(Block.Inlines))
            {
                if (inline is Run)
                {
                    var run = (Run)inline;
                    int start = Start + result.Length;
                    result.Append(run.Text);
                    if (result.Length + Start > start)
                        Fonts.Add(new StyledRun { Start = start, End = Start + result.Length, Value = StyleSet.Character(run) });
                }
                else result.Append(inline is LineBreak ? '\n' : '\ufffc');
            }
            Text = result.ToString();
        }

        internal TextPointer Point(int offset, bool end)
        {
            int index = offset - Start;
            foreach (var inline in Leaves(Block.Inlines))
            {
                var run = inline as Run;
                int length = run == null ? 1 : run.Text.Length;
                if (index < length || (end && index == length))
                {
                    if (run != null) return run.ContentStart.GetPositionAtOffset(Math.Max(0, index),
                        end ? LogicalDirection.Backward : LogicalDirection.Forward);
                    return index == 0 ? inline.ElementStart : inline.ElementEnd;
                }
                index -= length;
            }
            return Block.ContentEnd;
        }

        internal int Position(TextPointer point)
        {
            int offset = Start;
            foreach (var inline in Leaves(Block.Inlines))
            {
                if (point.CompareTo(inline.ElementStart) <= 0) break;
                var run = inline as Run;
                if (run != null && point.CompareTo(run.ContentEnd) <= 0)
                    return offset + Math.Max(0, run.ContentStart.GetOffsetToPosition(point));
                offset += run == null ? 1 : run.Text.Length;
            }
            return offset;
        }
    }

    sealed class ReviewIndex
    {
        internal readonly List<ReviewParagraph> Parts = new List<ReviewParagraph>();
        internal readonly Dictionary<Paragraph, ReviewParagraph> Blocks = new Dictionary<Paragraph, ReviewParagraph>();
        internal readonly string Text;
        internal readonly List<ObjectFrame> Objects;

        internal ReviewIndex(FlowDocument document)
        {
            var all = new StringBuilder();
            foreach (var block in WordNavigation.EnumerateParagraphs(document.Blocks))
            {
                var part = new ReviewParagraph { Block = block, Start = all.Length };
                part.Capture();
                Parts.Add(part);
                Blocks[block] = part;
                all.Append(part.Text);
            }
            Text = all.ToString();
            Objects = ObjectFrame.Capture(document, this);
        }

        internal ReviewParagraph At(int pos, bool end)
        {
            if (Parts.Count == 0) return null;
            int lo = 0, hi = Parts.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (Parts[mid].End < pos || (!end && Parts[mid].End == pos)) lo = mid + 1;
                else hi = mid;
            }
            return Parts[lo];
        }

        internal int Position(TextPointer pointer)
        {
            ReviewParagraph part;
            if (pointer.Paragraph != null && Blocks.TryGetValue(pointer.Paragraph, out part)) return part.Position(pointer);
            var next = Parts.FirstOrDefault(p => pointer.CompareTo(p.Block.ContentStart) <= 0);
            return next == null ? Text.Length : next.Start;
        }

        internal TextRange Range(int start, int length)
        {
            if (start < 0 || length < 0 || start + length > Text.Length || Parts.Count == 0) return null;
            var a = At(start, false).Point(start, false);
            var b = length == 0 ? a : At(start + length, true).Point(start + length, true);
            return new TextRange(a, b);
        }

        // Paragraphs, including empty table cells, may share the same text offset.
        internal ReviewParagraph StartPart(ReviewMark mark)
        {
            ReviewParagraph part;
            if (mark.Length == 0 && mark.Anchor != null && Blocks.TryGetValue(mark.Anchor, out part) &&
                part.Start <= mark.Start && mark.Start <= part.End) return part;
            return At(mark.Start, false);
        }

        internal TextRange MarkRange(ReviewMark mark)
        {
            if (mark.Length != 0) return Range(mark.Start, mark.Length);
            var part = StartPart(mark);
            if (part == null) return null;
            var point = part.Point(mark.Start, mark.Start == part.End);
            return new TextRange(point, point);
        }
    }

    sealed partial class ReviewMark
    {
        internal int Start, Length;
        internal Paragraph Anchor;
        internal string Note, Removed = "";
        internal string Author = "墨栖用户";
        internal DateTime Time = DateTime.UtcNow;
        internal int End { get { return Start + Length; } }
    }

    sealed partial class ReviewState
    {
        internal bool Tracking;
        internal readonly List<ReviewMark> Comments = new List<ReviewMark>();
        internal readonly List<ReviewMark> Changes = new List<ReviewMark>();
        internal readonly HashSet<Paragraph> OriginalMarks = new HashSet<Paragraph>();
        internal ReviewIndex Index;
        internal bool HasReview { get { return Tracking || Comments.Count + Pending > 0; } }
        internal bool SuppressTracking;

        internal void Sync(FlowDocument document)
        {
            var now = new ReviewIndex(document);
            var old = Index;
            Index = now;
            if (old == null || !HasReview) return;
            bool objectsChanged = CompareObjects(old, now);
            if (old.Text != now.Text && objectsChanged) DiffStructure(old, now);
            else if (old.Text != now.Text && old.Parts.Count == now.Parts.Count)
            {
                // Apply changes from right to left, including bulk replacements in tables.
                for (int i = now.Parts.Count - 1; i >= 0; i--)
                {
                    var a = old.Parts[i];
                    var b = now.Parts[i];
                    if (a.Text != b.Text) Diff(old.Text, a.Start, a.Text, b.Text, b.Block);
                }
            }
            else if (old.Text != now.Text) Diff(old.Text, 0, old.Text, now.Text, null);
            foreach (var item in Objects) item.Start = Math.Max(0, Math.Min(item.Start, now.Text.Length));
            CompareStyles(old, now);
        }

        void Diff(string original, int origin, string before, string after, Paragraph block, bool structural = false)
        {
            if (before == after) return;
            int prefix = 0, suffix = 0;
            while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix]) prefix++;
            if (prefix > 0 && Char.IsHighSurrogate(before[prefix - 1])) prefix--;
            while (suffix < before.Length - prefix && suffix < after.Length - prefix &&
                before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix]) suffix++;
            if (suffix > 0 && Char.IsLowSurrogate(before[before.Length - suffix])) suffix--;
            int start = origin + prefix, end = origin + before.Length - suffix;
            int added = after.Length - prefix - suffix, delta = added - (end - start);
            MoveFormatRanges(start, end, added);
            ShiftRemovedObjects(start, end, added);
            if (block == null)
            {
                var part = Index.At(start, added == 0);
                if (part != null) block = part.Block;
            }
            // An anchor at the end of an earlier paragraph stays there when
            // typing at the beginning of the next one.
            Func<ReviewMark, bool> earlier = m => m.Length == 0 && m.Start == start && m.Anchor != null &&
                m.Anchor != block && block != null && Index.Blocks.ContainsKey(m.Anchor) &&
                m.Anchor.ContentStart.CompareTo(block.ContentStart) < 0;
            foreach (var note in Comments)
            {
                if ((note.End <= start && note.Start < start) || earlier(note)) continue;
                if (note.Start >= end) { note.Start += delta; continue; }
                int newEnd = note.End >= end ? note.End + delta : start + added;
                note.Start = Math.Min(note.Start, start);
                note.Length = Math.Max(0, newEnd - note.Start);
                if (note.Length == 0) note.Anchor = block;
            }

            if (structural)
            {
                foreach (var mark in Changes.ToArray())
                {
                    if (mark.End <= start) continue;
                    if (mark.Start >= end) { mark.Start += delta; continue; }
                    int leftLength = Math.Max(0, start - mark.Start), rightLength = Math.Max(0, mark.End - end);
                    if (rightLength > 0) Changes.Add(new ReviewMark { Start = start + added, Length = rightLength,
                        Removed = leftLength > 0 ? "" : mark.Removed, Author = mark.Author, Time = mark.Time });
                    if (leftLength > 0) mark.Length = leftLength;
                    else Changes.Remove(mark);
                }
                return;
            }
            bool track = Tracking && !SuppressTracking;
            var affected = Changes.Where(m => (m.Start < end && m.End > start) ||
                (track && (m.Start == end || m.End == start) && m.Start >= origin && m.End <= origin + before.Length &&
                 (m.Length != 0 || m.Anchor == null || m.Anchor == block) && m.Author == "墨栖用户" &&
                 (DateTime.UtcNow - m.Time).TotalSeconds < 90)).OrderBy(m => m.Start).ToArray();
            int left = start, right = end;
            if (affected.Length > 0)
            {
                left = Math.Min(left, affected[0].Start);
                right = Math.Max(right, affected[affected.Length - 1].End);
            }
            var deleted = new StringBuilder(original.Substring(left, right - left));
            for (int i = affected.Length - 1; i >= 0; i--)
            {
                var mark = affected[i];
                deleted.Remove(mark.Start - left, mark.Length).Insert(mark.Start - left, mark.Removed);
                Changes.Remove(mark);
            }
            foreach (var mark in Changes)
                if (mark.Start >= end && !earlier(mark)) mark.Start += delta;
            if (!track && affected.Length == 0) return;
            string replaced = original.Substring(left, start - left) + after.Substring(prefix, added) +
                original.Substring(end, right - end);
            string prior = deleted.ToString();
            if (prior == replaced) return;
            // Embedded objects and paragraph structure are outside text review.
            if (prior.IndexOf('\ufffc') >= 0 || replaced.IndexOf('\ufffc') >= 0) return;
            Changes.Add(new ReviewMark { Start = left, Length = replaced.Length, Removed = prior, Anchor = block });
        }

        internal void Resolve(FlowDocument document, ReviewMark mark, bool reject)
        {
            if (!Changes.Contains(mark)) return;
            if (!reject) { Changes.Remove(mark); return; }
            var range = Index.MarkRange(mark);
            if (range == null) throw new InvalidOperationException("无法定位这条修订。");
            Changes.Remove(mark);
            SuppressTracking = true;
            try
            {
                // Do not merge table cells or unrelated paragraphs when rejecting
                // an insertion that spans multiple paragraphs.
                var parts = Index.Parts.Where(p => p.End > mark.Start && p.Start < mark.End).ToArray();
                if (parts.Length < 2) range.Text = mark.Removed;
                else
                {
                    for (int i = parts.Length - 1; i >= 0; i--)
                    {
                        int a = Math.Max(mark.Start, parts[i].Start);
                        int b = Math.Min(mark.End, parts[i].End);
                        if (b > a) Index.Range(a, b - a).Text = i == 0 ? mark.Removed : "";
                    }
                }
                Sync(document);
            }
            finally { SuppressTracking = false; }
        }
    }
}

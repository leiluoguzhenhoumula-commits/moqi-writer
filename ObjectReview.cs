using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Moqi
{
    // A frame retains the identities of cells even when a row leaves the visual
    // tree. Surviving cells can be reused, including text edited after the change.
    sealed class ObjectFrame
    {
        internal Table Table, ParentTable;
        internal TableCell[][] Cells;
        internal int[][] Spans;
        internal Image Picture;
        internal InlineUIContainer Container;
        internal BitmapSource Bitmap;
        internal double Width;
        internal Paragraph Anchor;
        internal int Start, BlockIndex;
        internal Block Following, Preceding;
        internal bool IsTable { get { return Table != null; } }
        internal object Identity { get { return IsTable ? (object)Table : Container; } }
        internal int Rows { get { return Cells.Length; } }
        internal int Columns { get { return Spans.Select(row => row.Sum()).DefaultIfEmpty().Max(); } }
        internal string SizeLabel
        {
            get { return IsTable ? Rows + " 行 × " + Columns + " 列" : "宽 " + Math.Round(Width * 25.4 / 96, 1) + " 毫米"; }
        }

        internal static ObjectFrame Grid(Table table)
        {
            var cells = table.RowGroups.SelectMany(g => g.Rows).Select(r => r.Cells.ToArray()).ToArray();
            return new ObjectFrame { Table = table, Cells = cells, Following = table.NextBlock, Preceding = table.PreviousBlock,
                Spans = cells.Select(row => row.Select(c => c.ColumnSpan).ToArray()).ToArray() };
        }

        // WPF undo may replace an embedded control by an empty Grid. Keep the
        // immutable source on its text element and repopulate that visual only.
        internal static Image PictureOf(InlineUIContainer node)
        {
            var image = node.Child as Image;
            var grid = node.Child as Grid;
            if (grid == null) return image;
            image = grid.Children.OfType<Image>().FirstOrDefault();
            var backup = node.Tag as Tuple<BitmapSource, double>;
            if (image == null && backup != null)
            {
                image = Reader.MakePicture(backup.Item1, backup.Item2);
                grid.Children.Add(image);
            }
            return image;
        }

        internal static InlineUIContainer Wrap(Image image, TextPointer position = null)
        {
            var node = position == null ? new InlineUIContainer(image) : new InlineUIContainer(image, position);
            node.BaselineAlignment = BaselineAlignment.Center;
            node.Tag = Tuple.Create((BitmapSource)image.Source, image.MaxWidth);
            return node;
        }

        internal static ObjectFrame Photo(InlineUIContainer node)
        {
            var image = PictureOf(node);
            if (image == null || !(image.Source is BitmapSource)) return null;
            return new ObjectFrame { Container = node, Picture = image, Bitmap = (BitmapSource)image.Source,
                Width = Double.IsNaN(image.Width) ? image.MaxWidth : image.Width };
        }

        internal static List<ObjectFrame> Capture(FlowDocument document, ReviewIndex index)
        {
            var result = new List<ObjectFrame>();
            int n = 0;
            foreach (var b in document.Blocks)
            {
                var table = b as Table;
                if (table != null)
                {
                    var item = Grid(table);
                    item.BlockIndex = n;
                    item.Anchor = item.Cells.SelectMany(r => r).SelectMany(c => WordNavigation.EnumerateParagraphs(c.Blocks)).FirstOrDefault();
                    item.Start = item.Anchor == null ? index.Position(table.ContentStart) : index.Blocks[item.Anchor].Start;
                    result.Add(item);
                }
                n++;
            }
            foreach (var p in index.Parts)
            {
                if (p.Text.IndexOf('\ufffc') < 0) continue;
                foreach (var node in ReviewParagraph.Leaves(p.Block.Inlines).OfType<InlineUIContainer>())
                {
                    var frame = Photo(node);
                    if (frame == null) continue;
                    frame.Anchor = p.Block;
                    frame.ParentTable = ReviewState.OwningTable(p.Block);
                    frame.Start = p.Position(node.ElementStart);
                    result.Add(frame);
                }
            }
            return result;
        }

        internal bool Same(ObjectFrame other)
        {
            if (other == null || IsTable != other.IsTable) return false;
            if (!IsTable) return Bitmap == other.Bitmap && Math.Abs(Width - other.Width) < .1;
            if (Rows != other.Rows) return false;
            for (int r = 0; r < Rows; r++)
            {
                if (!Spans[r].SequenceEqual(other.Spans[r])) return false;
                for (int c = 0; c < Cells[r].Length; c++)
                    if (Cells[r][c] != other.Cells[r][c] && (Cells[r][c].Tag == null ||
                        !Object.Equals(Cells[r][c].Tag, other.Cells[r][c].Tag))) return false;
            }
            return true;
        }

        // Native redo can empty the removed WPF cells before TextChanged fires.
        // Rebuild those detached cells from the previous immutable text/style index.
        internal void RecoverRemovedCells(ReviewIndex prior)
        {
            foreach (var row in Cells)
                for (int i = 0; i < row.Length; i++)
                {
                    var cell = row[i];
                    if (cell.Blocks.Count != 0) continue;
                    var replacement = new TableCell { Tag = cell.Tag, Background = cell.Background, Padding = cell.Padding,
                        BorderThickness = cell.BorderThickness, BorderBrush = cell.BorderBrush };
                    foreach (var part in prior.Parts.Where(p => p.ParentCell == cell))
                    {
                        var p = new Paragraph();
                        part.Style.ApplyParagraph(p);
                        int pos = part.Start;
                        foreach (var run in part.Fonts)
                        {
                            while (pos < run.Start) AddSymbol(p, prior, pos++);
                            var style = run.Value;
                            p.Inlines.Add(new Run(part.Text.Substring(run.Start - part.Start, run.End - run.Start)) {
                                FontFamily = new FontFamily((string)style["字体"]), FontSize = (double)style["字号"],
                                FontWeight = (bool)style["加粗"] ? FontWeights.Bold : FontWeights.Normal,
                                FontStyle = (bool)style["斜体"] ? FontStyles.Italic : FontStyles.Normal,
                                Foreground = new SolidColorBrush((Color)style["字色"]), TextDecorations = style.Decorations(),
                                BaselineAlignment = (BaselineAlignment)style["上下标"] });
                            pos = run.End;
                        }
                        while (pos < part.End) AddSymbol(p, prior, pos++);
                        replacement.Blocks.Add(p);
                    }
                    if (replacement.Blocks.Count > 0) row[i] = replacement;
                }
        }

        static void AddSymbol(Paragraph p, ReviewIndex index, int pos)
        {
            var photo = index.Objects.FirstOrDefault(o => !o.IsTable && o.Start == pos);
            if (photo != null) p.Inlines.Add(Wrap(Reader.MakePicture(photo.Bitmap, photo.Width)));
            else p.Inlines.Add(new LineBreak());
        }
    }

    sealed class ObjectDelta
    {
        internal ObjectFrame Before, Current;
        internal bool Split, Resize;
        internal bool IsTable { get { return (Before ?? Current).IsTable; } }
        internal string Description
        {
            get
            {
                string kind = IsTable ? "表格" : "图片";
                if (Before == null) return "插入" + kind + "　" + Current.SizeLabel;
                if (Current == null) return "删除" + kind + "　" + Before.SizeLabel;
                string label;
                if (!IsTable) label = Resize ? "调整图片大小" : "替换图片";
                else if (Before.Rows != Current.Rows && Before.Columns != Current.Columns) label = "调整行列";
                else if (Before.Rows != Current.Rows || Before.Columns != Current.Columns)
                {
                    bool row = Before.Rows != Current.Rows;
                    int change = row ? Current.Rows - Before.Rows : Current.Columns - Before.Columns;
                    label = (change > 0 ? "插入 " : "删除 ") + Math.Abs(change) + (row ? " 行" : " 列");
                }
                else
                {
                    int diff = Current.Cells.Sum(r => r.Length) - Before.Cells.Sum(r => r.Length);
                    for (int i = 0; i < Before.Rows; i++)
                        if (!Before.Spans[i].SequenceEqual(Current.Spans[i]))
                            return (diff == 0 ? "调整单元格" : diff < 0 ? "合并单元格" : "拆分单元格") +
                                "\n第 " + (i+1) + " 行　" + Before.Cells[i].Length + " 格 → " + Current.Cells[i].Length + " 格";
                    label = "调整表格结构";
                }
                return label + "\n" + Before.SizeLabel + " → " + Current.SizeLabel;
            }
        }
    }

    sealed partial class ReviewMark
    {
        internal ObjectDelta ObjectEdit;
    }

    sealed partial class ReviewState
    {
        internal readonly List<ReviewMark> Objects = new List<ReviewMark>();

        internal static Table OwningTable(DependencyObject node)
        {
            while (node is TextElement && !(node is Table)) node = ((TextElement)node).Parent;
            return node as Table;
        }

        bool CompareObjects(ReviewIndex old, ReviewIndex now)
        {
            var was = old.Objects.ToDictionary(x => x.Identity);
            var live = now.Objects.ToDictionary(x => x.Identity);
            var added = now.Objects.Where(x => !was.ContainsKey(x.Identity)).ToList();
            var changedTables = new HashSet<Table>();
            var operations = new List<Tuple<ObjectFrame, ObjectFrame>>();
            foreach (var frame in old.Objects)
            {
                ObjectFrame next;
                if (!live.TryGetValue(frame.Identity, out next) && !frame.IsTable)
                {
                    next = added.FirstOrDefault(x => !x.IsTable && x.Anchor == frame.Anchor && x.Start == frame.Start);
                    if (next != null) added.Remove(next);
                }
                if (frame.Same(next)) continue;
                operations.Add(Tuple.Create(frame, next));
                if (frame.IsTable) changedTables.Add(frame.Table);
            }
            foreach (var item in added)
            {
                operations.Add(Tuple.Create<ObjectFrame, ObjectFrame>(null, item));
                if (item.IsTable) changedTables.Add(item.Table);
            }

            foreach (var pair in operations)
            {
                var before = pair.Item1;
                var after = pair.Item2;
                var frame = before ?? after;
                var existing = before == null ? Objects.FirstOrDefault(m => m.ObjectEdit.Current == null &&
                    (m.ObjectEdit.Before.Identity == after.Identity ||
                     (after.IsTable && m.ObjectEdit.IsTable && after.Table.Tag != null && Object.Equals(m.ObjectEdit.Before.Table.Tag, after.Table.Tag)) ||
                     (!after.IsTable && !m.ObjectEdit.IsTable && m.Start == after.Start && m.Anchor == after.Anchor))) :
                    Objects.FirstOrDefault(m => m.ObjectEdit.Current != null && m.ObjectEdit.Current.Identity == before.Identity);
                if (!frame.IsTable && changedTables.Count != 0 &&
                    (changedTables.Contains(frame.ParentTable) || (after != null && changedTables.Contains(after.ParentTable))))
                {
                    if (existing != null) Objects.Remove(existing);
                    continue;
                }
                if (existing == null && (!Tracking || SuppressTracking)) continue;
                var edit = existing == null ? new ObjectDelta { Before = before,
                    Split = before == null && after.IsTable && (after.Table.Tag as string ?? "").StartsWith("LY:split:") } : existing.ObjectEdit;
                if (edit.Before != null && after != null && frame.IsTable)
                {
                    // Undo recreates removed cells. Rebind them to preserve any
                    // further edits made before the whole structure is reviewed.
                    var active = after.Cells.SelectMany(row => row).Where(cell => cell.Tag is Guid).ToLookup(cell => cell.Tag);
                    foreach (var row in edit.Before.Cells)
                        for (int c = 0; c < row.Length; c++)
                            if (row[c].Tag is Guid && active[row[c].Tag].Count() == 1)
                                row[c] = active[row[c].Tag].First();
                }
                edit.Current = after;
                if (edit.Before != null && frame.IsTable) edit.Before.RecoverRemovedCells(old);
                if (edit.Before != null && after != null && !frame.IsTable)
                    edit.Resize = edit.Before.Bitmap == after.Bitmap || (edit.Resize && before != null && before.Bitmap == after.Bitmap);
                if ((edit.Before == null && after == null) || (edit.Before != null && edit.Before.Same(after)))
                {
                    if (existing != null) Objects.Remove(existing);
                    continue;
                }
                var mark = existing ?? new ReviewMark { ObjectEdit = edit };
                if (existing == null) Objects.Add(mark);
                if (after == null)
                {
                    mark.Start = before.Start;
                    mark.Anchor = before.Anchor;
                    if (before.IsTable)
                    {
                        edit.Before.Following = before.Following;
                        edit.Before.Preceding = before.Preceding;
                        edit.Before.BlockIndex = before.BlockIndex;
                    }
                }
                if (Tracking && !SuppressTracking) mark.Time = DateTime.UtcNow;
            }

            foreach (var m in Objects)
            {
                var d = m.ObjectEdit;
                ObjectFrame actual;
                if (d.Current != null && live.TryGetValue(d.Current.Identity, out actual))
                {
                    d.Current = actual;
                    m.Start = actual.Start;
                    m.Anchor = actual.Anchor;
                }
            }
            return operations.Count != 0;
        }

        void ShiftRemovedObjects(int start, int end, int added)
        {
            foreach (var m in Objects.Where(x => x.ObjectEdit.Current == null))
            {
                if (m.Start <= start) continue;
                if (m.Start >= end) m.Start += added - (end - start);
                else m.Start = start;
            }
        }

        // Column removal can delete several disjoint ranges. Align surviving
        // paragraphs by identity, so adjacent, untouched revisions stay put.
        void DiffStructure(ReviewIndex old, ReviewIndex now)
        {
            int a = old.Text.Length, b = now.Text.Length;
            for (int i = old.Parts.Count - 1; i >= 0; i--)
            {
                var previous = old.Parts[i];
                ReviewParagraph current;
                if (!now.Blocks.TryGetValue(previous.Block, out current) || previous.Text != current.Text ||
                    current.End > b || previous.End > a) continue;
                if (previous.End != a || current.End != b)
                    Diff(old.Text, previous.End, old.Text.Substring(previous.End, a - previous.End),
                        now.Text.Substring(current.End, b - current.End), null, true);
                a = previous.Start;
                b = current.Start;
            }
            if (a != 0 || b != 0) Diff(old.Text, 0, old.Text.Substring(0, a), now.Text.Substring(0, b), null, true);
        }

        internal Block TableLocation(FlowDocument doc, ObjectFrame old)
        {
            if (old.Following != null && old.Following.Parent == doc) return old.Following;
            if (old.Preceding != null && old.Preceding.Parent == doc) return old.Preceding.NextBlock;
            return doc.Blocks.Cast<Block>().ElementAtOrDefault(old.BlockIndex);
        }

        internal TextPointer DeletedPictureLocation(ReviewMark mark)
        {
            var part = Index.StartPart(mark);
            if (part == null) return null;
            return part.Point(mark.Start, mark.Start == part.End);
        }

        internal static void RemovePicture(InlineUIContainer container)
        {
            var span = container.Parent as Span;
            if (span != null) span.Inlines.Remove(container);
            else if (container.Parent is Paragraph) ((Paragraph)container.Parent).Inlines.Remove(container);
        }

        internal void ResolveObject(RichTextBox editor, WordBook book, ReviewMark mark, bool reject)
        {
            if (!Objects.Contains(mark)) return;
            var delta = mark.ObjectEdit;
            var old = delta.Before;
            var current = delta.Current;
            var doc = editor.Document;
            if (!reject) { Objects.Remove(mark); return; }
            SuppressTracking = true;
            try
            {
                using (editor.DeclareChangeBlock())
                {
                    if (!delta.IsTable)
                    {
                        var at = current != null ? current.Container.ElementStart.GetPositionAtOffset(0, LogicalDirection.Backward)
                            : DeletedPictureLocation(mark);
                        if (at == null) { doc.Blocks.Add(new Paragraph()); at = doc.Blocks.LastBlock.ContentStart; }
                        if (current != null) RemovePicture(current.Container);
                        if (old != null)
                        {
                            var restored = Reader.MakePicture(old.Bitmap, old.Width);
                            if (book != null && book.Source.ContainsKey(old.Picture))
                                book.Source[restored] = book.Source[old.Picture];
                            ObjectFrame.Wrap(restored, at);
                        }
                    }
                    else if (old == null)
                    {
                        var left = current.Table.PreviousBlock as Paragraph;
                        var right = current.Table.NextBlock as Paragraph;
                        doc.Blocks.Remove(current.Table);
                        if (delta.Split && left != null && right != null) new TextRange(left.ContentEnd, right.ContentStart).Text = "";
                    }
                    else
                    {
                        var table = current == null ? old.Table : current.Table;
                        if (current == null)
                        {
                            var next = TableLocation(doc, old);
                            if (next == null) doc.Blocks.Add(table);
                            else doc.Blocks.InsertBefore(next, table);
                        }
                        table.RowGroups.Clear();
                        var rows = new TableRowGroup();
                        table.RowGroups.Add(rows);
                        for (int r = 0; r < old.Rows; r++)
                        {
                            var row = new TableRow();
                            rows.Rows.Add(row);
                            for (int c = 0; c < old.Cells[r].Length; c++)
                            {
                                var cell = old.Cells[r][c];
                                var parent = cell.Parent as TableRow;
                                if (parent != null) parent.Cells.Remove(cell);
                                cell.ColumnSpan = old.Spans[r][c];
                                row.Cells.Add(cell);
                            }
                        }
                    }
                    if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph());
                    Objects.Remove(mark);
                }
                Sync(doc);
            }
            finally { SuppressTracking = false; }
        }
    }
}

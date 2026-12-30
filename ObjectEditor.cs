using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Moqi
{
    sealed partial class Reader
    {
        internal static Image MakePicture(BitmapSource bitmap, double width)
        {
            double actual = Math.Max(1, Math.Min(Math.Min(580, width), 700 * bitmap.Width / Math.Max(1, bitmap.Height)));
            return new Image { Source = bitmap, Width = actual, MaxWidth = actual, MaxHeight = 700,
                Stretch = Stretch.Uniform, Margin = new Thickness(0, 7, 0, 7) };
        }

        ObjectFrame HitPicture(MouseButtonEventArgs args)
        {
            if (!Editing) return null;
            var image = args.OriginalSource as Image;
            if (image == null)
            {
                var hit = VisualTreeHelper.HitTest(wordScroll, args.GetPosition(wordScroll));
                if (hit != null) image = hit.VisualHit as Image;
            }
            if (image == null) return null;
            EnsureReview();
            return review.Index.Objects.FirstOrDefault(o => o.Picture == image);
        }

        void InitializeObjectTools()
        {
            wordScroll.PreviewMouseLeftButtonDown += (sender, args) =>
            {
                var photo = HitPicture(args);
                if (photo == null) return;
                args.Handled = true;
                SelectPicture(photo.Container);
                if (args.ClickCount == 2) PictureMenu();
            };
            wordScroll.PreviewMouseRightButtonDown += (sender, args) =>
            {
                var photo = HitPicture(args);
                if (photo == null) return;
                args.Handled = true;
                SelectPicture(photo.Container);
                PictureMenu();
            };
        }

        void SelectPicture(InlineUIContainer image)
        {
            wordScroll.Focus();
            wordScroll.Selection.Select(image.ElementStart, image.ElementEnd);
            image.BringIntoView();
        }

        static void MenuAction(ContextMenu menu, string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled, Padding = new Thickness(7, 5, 10, 5) };
            item.Click += (s, e) => action();
            menu.Items.Add(item);
        }

        void PictureMenu()
        {
            EnsureReview();
            var menu = new ContextMenu { PlacementTarget = Find<Button>("InsertImage"), Placement = PlacementMode.Bottom,
                FontFamily = window.FontFamily, MinWidth = 165 };
            int pos = review.Index.Position(wordScroll.Selection.Start);
            var frame = review.Index.Objects.FirstOrDefault(o => !o.IsTable && o.Anchor == wordScroll.Selection.Start.Paragraph &&
                (o.Start == pos || (wordScroll.Selection.IsEmpty && o.Start + 1 == pos)));
            MenuAction(menu, "插入新图片…", () =>
            {
                if (frame != null) wordScroll.CaretPosition = frame.Container.ElementEnd;
                ChoosePicture();
            });
            if (frame != null)
            {
                menu.Items.Add(new Separator());
                MenuAction(menu, "替换图片…", () => ChoosePicture(frame.Container));
                MenuAction(menu, "放大 25%", () => ReplacePicture(frame.Container, frame.Bitmap, frame.Width * 1.25), frame.Width < 580);
                MenuAction(menu, "缩小 20%", () => ReplacePicture(frame.Container, frame.Bitmap, frame.Width * .8), frame.Width > 8);
                MenuAction(menu, "适应正文宽度", () => ReplacePicture(frame.Container, frame.Bitmap, 580));
                MenuAction(menu, "删除图片", () => ReplacePicture(frame.Container, null, 0));
            }
            menu.IsOpen = true;
        }

        void ReplacePicture(InlineUIContainer target, BitmapSource bitmap, double width)
        {
            if (!Editing || target.Parent == null) return;
            EnsureReview();
            using (wordScroll.DeclareChangeBlock())
            {
                var at = target.ElementStart.GetPositionAtOffset(0, LogicalDirection.Backward);
                ReviewState.RemovePicture(target);
                if (bitmap != null)
                {
                    var replacement = ObjectFrame.Wrap(MakePicture(bitmap, width), at);
                    SelectPicture(replacement);
                }
                else wordScroll.CaretPosition = at;
            }
            RefreshReview();
        }

        TableCell SelectedCell()
        {
            DependencyObject node = wordScroll.Selection.Start.Paragraph;
            while (node is TextElement && !(node is TableCell)) node = ((TextElement)node).Parent;
            return node as TableCell;
        }

        static TableCell EmptyCell()
        {
            return new TableCell(new Paragraph { Margin = new Thickness(0) }) { Tag = Guid.NewGuid(), Padding = new Thickness(7, 4, 7, 4),
                BorderThickness = new Thickness(.5), BorderBrush = Brushes.LightSlateGray };
        }

        static bool SimpleGrid(Table table)
        {
            if (table.RowGroups.Count != 1 || table.RowGroups[0].Rows.Count == 0) return false;
            var rows = table.RowGroups[0].Rows;
            int count = rows[0].Cells.Count;
            return rows.All(r => r.Cells.Count == count && r.Cells.All(c => c.ColumnSpan == 1 && c.RowSpan == 1));
        }

        void TableActions(ContextMenu menu, TableCell cell)
        {
            var row = cell.Parent as TableRow;
            var table = ReviewState.OwningTable(cell);
            if (table == null || !(table.Parent is FlowDocument) || row == null) return;
            bool simple = SimpleGrid(table);
            int c = row.Cells.IndexOf(cell);
            MenuAction(menu, "在上方插入行", () => ChangeTable(cell, "rowBefore"));
            MenuAction(menu, "在下方插入行", () => ChangeTable(cell, "rowAfter"));
            MenuAction(menu, "删除当前行", () => ChangeTable(cell, "removeRow"), table.RowGroups[0].Rows.Count > 1);
            menu.Items.Add(new Separator());
            MenuAction(menu, "在左侧插入列", () => ChangeTable(cell, "colBefore"), simple);
            MenuAction(menu, "在右侧插入列", () => ChangeTable(cell, "colAfter"), simple);
            MenuAction(menu, "删除当前列", () => ChangeTable(cell, "removeCol"), simple && row.Cells.Count > 1);
            menu.Items.Add(new Separator());
            MenuAction(menu, "与右侧单元格合并", () => ChangeTable(cell, "merge"), c + 1 < row.Cells.Count);
            MenuAction(menu, "拆分合并的单元格", () => ChangeTable(cell, "split"), cell.ColumnSpan > 1);
            if (!simple) menu.Items.Add(new MenuItem { Header = "增删列前请先拆分合并单元格", IsEnabled = false });
            menu.Items.Add(new Separator());
            MenuAction(menu, "删除整张表格", () => ChangeTable(cell, "removeTable"));
        }

        static Paragraph CopyCellLine(Paragraph source)
        {
            var result = new Paragraph { FontFamily = source.FontFamily, FontSize = source.FontSize,
                FontWeight = source.FontWeight, Foreground = source.Foreground };
            StyleSet.ParagraphStyle(source).ApplyParagraph(result);
            foreach (var item in ReviewParagraph.Leaves(source.Inlines))
            {
                var run = item as Run;
                if (run != null)
                    result.Inlines.Add(new Run(run.Text) { FontFamily = run.FontFamily, FontWeight = run.FontWeight,
                        FontStyle = run.FontStyle, FontSize = run.FontSize, Foreground = run.Foreground,
                        Background = run.Background, BaselineAlignment = run.BaselineAlignment, TextDecorations = run.TextDecorations });
                else if (item is LineBreak) result.Inlines.Add(new LineBreak());
                else if (item is InlineUIContainer)
                {
                    var photo = ObjectFrame.Photo((InlineUIContainer)item);
                    if (photo != null) result.Inlines.Add(ObjectFrame.Wrap(MakePicture(photo.Bitmap, photo.Width)));
                }
            }
            return result;
        }

        void ChangeTable(TableCell cell, string command)
        {
            if (!Editing || cell == null) return;
            var table = ReviewState.OwningTable(cell);
            if (table == null || table.Parent != wordScroll.Document || table.RowGroups.Count != 1) return;
            if (originalBook != null && originalBook.Source.ContainsKey(table) &&
                originalBook.Source[table].Descendants().Any(e => e.Name.LocalName == "vMerge" || e.Name.LocalName == "hMerge"))
            {
                Notice("这张表使用了复杂的合并方式，暂不支持结构编辑。");
                return;
            }
            var rows = table.RowGroups[0].Rows;
            var row = (TableRow)cell.Parent;
            int r = rows.IndexOf(row), c = row.Cells.IndexOf(cell);
            int width = row.Cells.Sum(x => x.ColumnSpan);
            bool column = command == "colBefore" || command == "colAfter" || command == "removeCol";
            if (column && !SimpleGrid(table)) { Notice("请先拆分合并单元格，再增删列。"); return; }
            if (command == "merge" && c + 1 >= row.Cells.Count || command == "split" && cell.ColumnSpan < 2 ||
                command == "removeCol" && width <= 1 || command == "removeRow" && rows.Count <= 1) return;
            if (width > 256 || rows.Any(x => x.Cells.Any(tc => tc.RowSpan != 1)) ||
                (command == "merge" || command == "split") &&
                row.Cells.Skip(c).Take(command == "merge" ? 2 : 1).Any(tc => tc.Blocks.Any(b => !(b is Paragraph))))
            {
                Notice("这张表含有复杂结构，暂时不能执行此操作。");
                return;
            }
            EnsureReview();
            wordScroll.Focus();
            using (wordScroll.DeclareChangeBlock())
            {
                TableCell focus = null;
                if (command == "removeTable")
                {
                    var next = table.NextBlock ?? table.PreviousBlock;
                    wordScroll.Document.Blocks.Remove(table);
                    if (next == null) { next = new Paragraph(); wordScroll.Document.Blocks.Add(next); }
                    wordScroll.CaretPosition = next.ContentStart;
                }
                else if (command == "rowBefore" || command == "rowAfter")
                {
                    var added = new TableRow();
                    for (int i = 0; i < width; i++) added.Cells.Add(EmptyCell());
                    rows.Insert(r + (command == "rowAfter" ? 1 : 0), added);
                    focus = added.Cells[Math.Min(c, width - 1)];
                }
                else if (command == "removeRow")
                {
                    rows.RemoveAt(r);
                    var nearest = rows[Math.Min(r, rows.Count - 1)];
                    focus = nearest.Cells[Math.Min(c, nearest.Cells.Count - 1)];
                }
                else if (column)
                {
                    int pos = c + (command == "colAfter" ? 1 : 0);
                    foreach (var current in rows)
                    {
                        if (command == "removeCol") current.Cells.RemoveAt(pos);
                        else current.Cells.Insert(pos, EmptyCell());
                    }
                    focus = row.Cells[Math.Min(pos, row.Cells.Count - 1)];
                }
                else if (command == "merge" || command == "split")
                {
                    bool merge = command == "merge";
                    var old = row.Cells.Skip(c).Take(merge ? 2 : 1).ToArray();
                    int count = merge ? 1 : cell.ColumnSpan;
                    var cells = Enumerable.Range(0, count).Select(i => EmptyCell()).ToArray();
                    foreach (var dest in cells) { dest.Blocks.Clear(); dest.Background = cell.Background; }
                    if (merge) cells[0].ColumnSpan = old.Sum(x => x.ColumnSpan);
                    int index = 0;
                    foreach (var p in old.SelectMany(x => x.Blocks.OfType<Paragraph>()))
                        cells[Math.Min(count - 1, index++)].Blocks.Add(CopyCellLine(p));
                    foreach (var dest in cells) if (dest.Blocks.Count == 0) dest.Blocks.Add(new Paragraph());
                    foreach (var original in old) row.Cells.Remove(original);
                    for (int i = 0; i < count; i++) row.Cells.Insert(c + i, cells[i]);
                    focus = cells[0];
                }
                if (focus != null) wordScroll.CaretPosition = focus.Blocks.FirstBlock.ContentStart;
            }
            RefreshReview();
        }

        void ShowObjectChange(StackPanel card, ReviewMark mark)
        {
            var d = mark.ObjectEdit;
            card.Children.Add(ReviewText(d.Description, Brushes.DarkSlateGray));
            if (!d.IsTable)
            {
                var strip = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var frame in new[] { d.Before, d.Current }.Where(f => f != null))
                {
                    var panel = new StackPanel { Margin = new Thickness(1, 2, 10, 3) };
                    panel.Children.Add(new Image { Source = frame.Bitmap, Width = 91, Height = 54, Stretch = Stretch.Uniform });
                    panel.Children.Add(ReviewText(frame == d.Before ? "修改前" : "当前", Brushes.DimGray));
                    strip.Children.Add(panel);
                }
                card.Children.Add(strip);
            }
            else
            {
                if (d.Before != null && d.Current != null)
                    card.Children.Add(ReviewText("拒绝将还原结构，保留未被移除的原单元格。新增或合并单元格中的编辑也会撤回。", Brushes.DimGray));
                else if (d.Current != null) card.Children.Add(ReviewText("拒绝将移除整张表和其中的内容。", Brushes.DimGray));
            }
            ActionButton(card, d.Current == null ? "定位删除处" : "定位" + mark.Kind, () =>
            {
                EnsureReview();
                if (!review.Objects.Contains(mark)) { RefreshReview(); return; }
                if (d.Current != null && !d.IsTable) { SelectPicture(d.Current.Container); return; }
                TextPointer point;
                if (!d.IsTable) point = review.DeletedPictureLocation(mark);
                else if (d.Current != null) point = d.Current.Table.ContentStart;
                else
                {
                    var next = review.TableLocation(wordScroll.Document, d.Before);
                    point = next == null ? wordScroll.Document.ContentEnd : next.ContentStart;
                }
                if (point == null) return;
                wordScroll.Focus();
                wordScroll.CaretPosition = point;
                ScrollToWord(point, point.Paragraph);
            });
        }
    }
}

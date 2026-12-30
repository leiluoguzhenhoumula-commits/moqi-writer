using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Moqi
{
    // Store effective values, independent of the run boundaries created by RichTextBox.
    sealed class StyleSet : Dictionary<string, object>
    {
        internal static StyleSet Character(Run r)
        {
            var brush = r.Foreground as SolidColorBrush;
            var lines = r.TextDecorations;
            return new StyleSet {
                { "字体", r.FontFamily.Source }, { "字号", r.FontSize },
                { "加粗", r.FontWeight >= FontWeights.SemiBold }, { "斜体", r.FontStyle != FontStyles.Normal },
                { "下划线", lines != null && lines.Any(l => l.Location == TextDecorationLocation.Underline) },
                { "删除线", lines != null && lines.Any(l => l.Location == TextDecorationLocation.Strikethrough) },
                { "字色", brush == null ? Colors.Black : brush.Color }, { "上下标", r.BaselineAlignment }
            };
        }

        internal static int ListKind(Paragraph p)
        {
            var item = p.Parent as ListItem;
            var list = item == null ? null : item.Parent as List;
            if (list == null) return 0;
            return list.MarkerStyle == TextMarkerStyle.Disc || list.MarkerStyle == TextMarkerStyle.Square ||
                list.MarkerStyle == TextMarkerStyle.Circle ? 1 : 2;
        }

        internal static StyleSet ParagraphStyle(Paragraph p)
        {
            return new StyleSet {
                { "标题级别", WordHeading.Level(p) ?? -1 }, { "对齐", p.TextAlignment },
                { "首行缩进", p.TextIndent }, { "行距", p.LineHeight }, { "列表", ListKind(p) },
                { "左缩进", p.Margin.Left }, { "右缩进", p.Margin.Right },
                { "段前", p.Margin.Top }, { "段后", p.Margin.Bottom }
            };
        }

        internal static bool Same(object a, object b)
        {
            return Object.Equals(a,b) || (a is double && b is double && Math.Abs((double)a - (double)b) < .06);
        }

        internal IEnumerable<string> Different(StyleSet other)
        {
            return Keys.Where(key => !Same(this[key], other[key]));
        }

        internal static string Describe(string key, object value)
        {
            if (value is bool) return (bool)value ? "开" : "关";
            if (key == "标题级别") return (int)value < 0 ? "正文" : "标题 " + ((int)value + 1);
            if (key == "列表") return new[] { "无", "项目符号", "编号" }[(int)value];
            if (key == "对齐") return new[] { "左对齐", "右对齐", "居中", "两端对齐" }[(int)(TextAlignment)value];
            if (key == "上下标") return (BaselineAlignment)value == BaselineAlignment.Superscript ? "上标" :
                (BaselineAlignment)value == BaselineAlignment.Subscript ? "下标" : "普通";
            if (key == "字色") return "#" + ((Color)value).ToString().Substring(3);
            if (value is double) return Double.IsNaN((double)value) ? "自动" : ((double)value * .75).ToString("0.##") + " 磅";
            return value.ToString();
        }

        internal void ApplyFont(TextRange range, StyleSet current)
        {
            foreach (string key in current == null ? (IEnumerable<string>)Keys : Different(current))
            {
                object value = this[key];
                switch (key)
                {
                    case "字体": range.ApplyPropertyValue(TextElement.FontFamilyProperty, new FontFamily((string)value)); break;
                    case "字号": range.ApplyPropertyValue(TextElement.FontSizeProperty, value); break;
                    case "加粗": range.ApplyPropertyValue(TextElement.FontWeightProperty, (bool)value ? FontWeights.Bold : FontWeights.Normal); break;
                    case "斜体": range.ApplyPropertyValue(TextElement.FontStyleProperty, (bool)value ? FontStyles.Italic : FontStyles.Normal); break;
                    case "字色": range.ApplyPropertyValue(TextElement.ForegroundProperty, new SolidColorBrush((Color)value)); break;
                    case "上下标": range.ApplyPropertyValue(Inline.BaselineAlignmentProperty, value); break;
                    case "下划线":
                    case "删除线":
                        range.ApplyPropertyValue(Inline.TextDecorationsProperty, Decorations());
                        break;
                }
            }
        }

        internal TextDecorationCollection Decorations()
        {
            var result = new TextDecorationCollection();
            if ((bool)this["下划线"]) result.Add(TextDecorations.Underline[0]);
            if ((bool)this["删除线"]) result.Add(TextDecorations.Strikethrough[0]);
            return result;
        }

        internal void ApplyParagraph(Paragraph p)
        {
            int level = (int)this["标题级别"];
            WordHeading.SetLevel(p, level < 0 ? (int?)null : level);
            p.TextAlignment = (TextAlignment)this["对齐"];
            p.TextIndent = (double)this["首行缩进"];
            p.LineHeight = (double)this["行距"];
            p.Margin = new Thickness((double)this["左缩进"], (double)this["段前"], (double)this["右缩进"], (double)this["段后"]);
        }
    }

    sealed class StyledRun
    {
        internal int Start, End;
        internal StyleSet Value;
    }

    sealed partial class ReviewMark
    {
        internal StyleSet Prior, Latest;
        internal bool ParagraphStyle;
        internal PageLayout OldPage, NewPage;
        internal string Kind { get { return ObjectEdit != null ? (ObjectEdit.IsTable ? "表格" : "图片") :
            OldPage != null ? "页面设置" : ParagraphStyle ? "段落格式" : Prior != null ? "字体格式" : "文字"; } }

        internal IEnumerable<string> Description()
        {
            if (OldPage == null)
            {
                foreach (string key in Prior.Different(Latest))
                {
                    if (ParagraphStyle && !Prior["列表"].Equals(Latest["列表"]) &&
                        (key == "段前" || key == "段后" || key == "左缩进" || key == "右缩进")) continue;
                    yield return key + "  " + StyleSet.Describe(key, Prior[key]) + " → " + StyleSet.Describe(key, Latest[key]);
                }
                yield break;
            }
            var a = OldPage;
            var b = NewPage;
            if (a.PaperSize.Width != b.PaperSize.Width || a.PaperSize.Height != b.PaperSize.Height)
                yield return "纸张  " + a.PaperSize.Name + " → " + b.PaperSize.Name;
            if (a.Landscape != b.Landscape) yield return b.Landscape ? "方向  纵向 → 横向" : "方向  横向 → 纵向";
            if (a.Margins != b.Margins)
            {
                var before = new[] { a.Margins.Top, a.Margins.Bottom, a.Margins.Left, a.Margins.Right };
                var after = new[] { b.Margins.Top, b.Margins.Bottom, b.Margins.Left, b.Margins.Right };
                for (int i = 0; i < 4; i++)
                    if (before[i] != after[i]) yield return "上下左右"[i] + "边距  " + before[i] + " → " + after[i] + " 毫米";
            }
            if (a.Header != b.Header) yield return "页眉  " + Band(a.Header) + " → " + Band(b.Header);
            if (a.Footer != b.Footer) yield return "页脚  " + Band(a.Footer) + " → " + Band(b.Footer);
            if (PageNumber(a) != PageNumber(b)) yield return "页码  " + PageNumber(a) + " → " + PageNumber(b);
        }

        static string Band(string value) { return value.Length == 0 ? "空" : "“" + value + "”"; }
        static string PageNumber(PageLayout layout)
        {
            if (layout.Location == NumberLocation.None) return "无";
            string position = new[] { "", "页脚右侧", "页脚居中", "页眉右侧" }[(int)layout.Location];
            return position + " " + (layout.Format == NumberFormat.Fraction ? "页码 / 总页数" : layout.Label(0, 1));
        }
    }

    sealed partial class ReviewState
    {
        internal readonly List<ReviewMark> Formats = new List<ReviewMark>();
        internal ReviewMark PageChange;
        internal int Pending { get { return Changes.Count + Formats.Count + Objects.Count + (PageChange == null ? 0 : 1); } }
        internal IEnumerable<ReviewMark> AllChanges()
        {
            return Changes.Concat(Formats).Concat(Objects).Concat(PageChange == null ? new ReviewMark[0] : new[] { PageChange });
        }

        internal void RecordPage(PageLayout old, PageLayout now)
        {
            if (!Tracking && PageChange == null) return;
            var before = PageChange == null ? old.Copy() : PageChange.OldPage;
            if (!Tracking)
            {
                // Edits made after tracking is switched off should survive rejection.
                if (old.PaperSize != now.PaperSize) before.PaperSize = now.PaperSize;
                if (old.Landscape != now.Landscape) before.Landscape = now.Landscape;
                if (old.Margins != now.Margins) before.Margins = now.Margins;
                if (old.Header != now.Header) before.Header = now.Header;
                if (old.Footer != now.Footer) before.Footer = now.Footer;
                if (old.Location != now.Location || old.Start != now.Start || old.Format != now.Format)
                { before.Location = now.Location; before.Format = now.Format; before.Start = now.Start; }
            }
            PageChange = before.SameAs(now) ? null : new ReviewMark { OldPage = before, NewPage = now.Copy() };
        }

        void MoveFormatRanges(int start, int end, int added)
        {
            int delta = added - (end - start);
            foreach (var m in Formats)
            {
                if (m.ParagraphStyle || m.End <= start) continue;
                if (m.Start >= end) { m.Start += delta; continue; }
                int right = m.End > end ? m.End + delta : start + added;
                m.Start = Math.Min(start, m.Start);
                m.Length = Math.Max(0, right - m.Start);
            }
            Formats.RemoveAll(m => !m.ParagraphStyle && m.Length == 0);
        }

        void CompareStyles(ReviewIndex old, ReviewIndex now)
        {
            if (!Tracking && Formats.Count == 0) return;
            var paragraphs = Formats.Where(m => m.ParagraphStyle).ToDictionary(m => m.Anchor);
            var pending = Formats.Where(m => !m.ParagraphStyle).OrderBy(m => m.Start).ToArray();
            Formats.Clear();
            int index = 0;
            for (int i = 0; i < now.Parts.Count; i++)
            {
                var part = now.Parts[i];
                ReviewParagraph prev;
                if (!old.Blocks.TryGetValue(part.Block, out prev) && old.Parts.Count == now.Parts.Count &&
                    old.Parts[i].Text == part.Text) prev = old.Parts[i];
                // A split creates a new paragraph, but existing pending font spans still
                // use the same document offsets and can be carried over.
                if (prev == null) prev = part;
                ReviewMark existing;
                paragraphs.TryGetValue(prev.Block, out existing);
                RecordStyle(part, part.Start, part.End, true, prev.Style, part.Style, existing);
                int priorIndex = 0;
                bool compare = prev.Text == part.Text;
                foreach (var run in part.Fonts)
                {
                    int pos = run.Start;
                    while (pos < run.End)
                    {
                        int next = run.End;
                        StyleSet before = run.Value;
                        if (compare)
                        {
                            int offset = pos + prev.Start - part.Start;
                            while (priorIndex < prev.Fonts.Count && prev.Fonts[priorIndex].End <= offset) priorIndex++;
                            if (priorIndex < prev.Fonts.Count && prev.Fonts[priorIndex].Start <= offset)
                            {
                                var original = prev.Fonts[priorIndex];
                                before = original.Value;
                                next = Math.Min(next, original.End + part.Start - prev.Start);
                            }
                        }
                        while (index < pending.Length && pending[index].End <= pos) index++;
                        var mark = index < pending.Length ? pending[index] : null;
                        if (mark != null) next = Math.Min(next, mark.Start <= pos ? mark.End : mark.Start);
                        RecordStyle(part, pos, next, false, before, run.Value, mark != null && mark.Start <= pos ? mark : null);
                        pos = next;
                    }
                }
            }
        }

        void RecordStyle(ReviewParagraph part, int start, int end, bool paragraph, StyleSet before, StyleSet after, ReviewMark mark)
        {
            bool track = Tracking && !SuppressTracking;
            bool edited = track && before.Different(after).Any();
            if (!edited && mark == null) return;
            var prior = new StyleSet();
            foreach (var key in after.Keys)
            {
                object oldValue = mark == null ? before[key] : mark.Prior[key];
                if (mark != null && !track && !StyleSet.Same(mark.Latest[key], after[key])) oldValue = after[key];
                prior[key] = oldValue;
            }
            if (!prior.Different(after).Any()) return;
            var change = new ReviewMark { Start = start, Length = end - start, Anchor = part.Block,
                Prior = prior, Latest = after, ParagraphStyle = paragraph };
            if (mark != null && !edited) { change.Time = mark.Time; change.Author = mark.Author; }
            AddStyle(change);
        }

        internal void AddStyle(ReviewMark change)
        {
            var last = Formats.LastOrDefault();
            if (!change.ParagraphStyle && last != null && !last.ParagraphStyle && last.Anchor == change.Anchor &&
                last.End == change.Start && last.Author == change.Author &&
                !last.Prior.Different(change.Prior).Any() && !last.Latest.Different(change.Latest).Any())
                last.Length += change.Length;
            else Formats.Add(change);
        }

        internal void ResolveStyle(RichTextBox editor, ReviewMark mark, bool reject)
        {
            if (!Formats.Contains(mark)) return;
            if (reject)
            {
                if (!mark.ParagraphStyle) mark.Prior.ApplyFont(Index.MarkRange(mark), mark.Latest);
                else
                {
                    var p = mark.Anchor;
                    int oldList = (int)mark.Prior["列表"], current = StyleSet.ListKind(p);
                    if (oldList != current)
                    {
                        editor.Selection.Select(p.ContentStart, p.ContentEnd);
                        var command = (oldList == 0 ? current : oldList) == 1 ? EditingCommands.ToggleBullets : EditingCommands.ToggleNumbering;
                        command.Execute(null, editor);
                    }
                    mark.Prior.ApplyParagraph(p);
                    if (!mark.Prior["标题级别"].Equals(mark.Latest["标题级别"]))
                    {
                        int level = (int)mark.Prior["标题级别"];
                        p.FontSize = level < 0 ? 16 : Math.Max(18, 28 - 3 * level);
                        p.FontWeight = level < 0 ? FontWeights.Normal : FontWeights.SemiBold;
                    }
                }
            }
            Formats.Remove(mark);
        }
    }
}

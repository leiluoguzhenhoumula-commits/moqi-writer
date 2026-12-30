using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;

namespace Moqi
{
    sealed class WordHeading
    {
        // Let RichTextBox track the outline level and visual changes together
        // in its native undo/redo history.
        static readonly DependencyProperty LevelProperty = DependencyProperty.RegisterAttached(
            "OutlineLevel", typeof(int?), typeof(WordHeading),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static int? Level(Paragraph paragraph)
        {
            return paragraph == null ? null : (int?)paragraph.GetValue(LevelProperty);
        }

        public static void SetLevel(Paragraph paragraph, int? level)
        {
            paragraph.SetValue(LevelProperty, level);
        }

        public readonly Paragraph Paragraph;
        public string Title { get; private set; }
        public Thickness Indent { get; private set; }

        public WordHeading(Paragraph paragraph)
        {
            Paragraph = paragraph;
            Title = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.Trim();
            Indent = new Thickness(12 + Math.Min(5, Level(paragraph).Value) * 13, 5, 8, 5);
        }
    }

    static class WordNavigation
    {
        struct Segment
        {
            public int Offset;
            public TextPointer Start;
        }

        public static WordHeading[] Headings(FlowDocument document)
        {
            return document.Blocks.OfType<Paragraph>().Where(paragraph => WordHeading.Level(paragraph).HasValue)
                .Select(paragraph => new WordHeading(paragraph)).Where(heading => heading.Title.Length > 0).ToArray();
        }

        public static async Task<List<TextRange>> FindAsync(FlowDocument document, string query, CancellationToken cancel)
        {
            var results = new List<TextRange>();
            if (String.IsNullOrEmpty(query)) return results;
            int paragraphs = 0;
            foreach (var paragraph in EnumerateParagraphs(document.Blocks))
            {
                cancel.ThrowIfCancellationRequested();
                FindInParagraph(paragraph, query, results);
                if (++paragraphs % 48 == 0)
                {
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    cancel.ThrowIfCancellationRequested();
                }
            }
            return results;
        }

        public static IEnumerable<Paragraph> EnumerateParagraphs(BlockCollection blocks)
        {
            foreach (var block in blocks)
            {
                var paragraph = block as Paragraph;
                if (paragraph != null) yield return paragraph;
                var list = block as List;
                if (list != null)
                    foreach (var item in list.ListItems)
                        foreach (var nested in EnumerateParagraphs(item.Blocks)) yield return nested;
                var section = block as Section;
                if (section != null)
                    foreach (var nested in EnumerateParagraphs(section.Blocks)) yield return nested;
                var table = block as Table;
                if (table == null) continue;
                foreach (var cell in table.RowGroups.SelectMany(group => group.Rows).SelectMany(row => row.Cells))
                    foreach (var nested in EnumerateParagraphs(cell.Blocks)) yield return nested;
            }
        }

        static void FindInParagraph(Paragraph paragraph, string query, List<TextRange> results)
        {
            var text = new StringBuilder();
            var segments = new List<Segment>();
            var position = paragraph.ContentStart;
            var end = paragraph.ContentEnd;
            const LogicalDirection forward = LogicalDirection.Forward;
            while (position != null && position.CompareTo(end) < 0)
            {
                switch (position.GetPointerContext(forward))
                {
                    case TextPointerContext.Text:
                        string run = position.GetTextInRun(forward);
                        segments.Add(new Segment { Offset = text.Length, Start = position });
                        text.Append(run);
                        break;
                    case TextPointerContext.ElementStart:
                        if (position.GetAdjacentElement(forward) is LineBreak) text.Append('\n');
                        break;
                    case TextPointerContext.EmbeddedElement:
                        text.Append('\ufffc');
                        break;
                }
                position = position.GetNextContextPosition(forward);
            }

            string content = text.ToString();
            int offset = 0, segment = 0;
            while (segments.Count > 0 && (offset = content.IndexOf(query, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var start = GetPosition(segments, ref segment, offset, false);
                offset += query.Length;
                var finish = GetPosition(segments, ref segment, offset - 1, true);
                results.Add(new TextRange(start, finish));
            }
        }

        static TextPointer GetPosition(List<Segment> segments, ref int index, int offset, bool end)
        {
            while (index + 1 < segments.Count && segments[index + 1].Offset <= offset) index++;
            var segment = segments[index];
            return segment.Start.GetPositionAtOffset(offset - segment.Offset + (end ? 1 : 0),
                end ? LogicalDirection.Backward : LogicalDirection.Forward);
        }
    }
}

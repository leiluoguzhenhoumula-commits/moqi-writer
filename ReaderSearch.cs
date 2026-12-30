using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Moqi
{
    sealed partial class Reader
    {
        TextBox searchInput;
        CancellationTokenSource search;
        List<PdfMatch> pdfMatches;
        List<TextRange> wordMatches;
        TextRange wordHit;
        Canvas searchMarker;
        bool markerPending;
        int matchIndex;
        string scanStatus;

        int MatchCount
        {
            get { return pdfMatches != null ? pdfMatches.Count : wordMatches != null ? wordMatches.Count : 0; }
        }

        bool SearchVisible { get { return Find<Border>("SearchBar").Visibility == Visibility.Visible; } }

        void InitializeNavigation()
        {
            searchMarker = Find<Canvas>("SearchMarker");
            wordScroll.AddHandler(ScrollViewer.ScrollChangedEvent,
                new ScrollChangedEventHandler((sender, args) => QueueMarker()));
            wordScroll.SizeChanged += (sender, args) => QueueMarker();
            wordScroll.IsKeyboardFocusWithinChanged += (sender, args) => QueueMarker();
            searchInput = Find<TextBox>("SearchInput");
            searchInput.TextChanged += async (sender, args) => await SearchAsync(searchInput.Text);
            Find<Button>("OpenSearch").Click += (sender, args) => OpenSearch();
            Find<Button>("CloseSearch").Click += (sender, args) => CloseSearch(true);
            Find<Button>("SearchPrevious").Click += (sender, args) => StepSearch(-1);
            Find<Button>("SearchNext").Click += (sender, args) => StepSearch(1);
            Find<Button>("OpenReplace").Click += (sender, args) => OpenReplace();
            Find<Button>("ReplaceOne").Click += (sender, args) => ReplaceMatches(false);
            Find<Button>("ReplaceAll").Click += (sender, args) => ReplaceMatches(true);
            Find<Button>("OpenOutline").Click += (sender, args) =>
            {
                CloseReview();
                SetVisible("OutlinePane", Find<Border>("OutlinePane").Visibility == Visibility.Collapsed);
            };
            Find<Button>("CloseOutline").Click += (sender, args) =>
            {
                SetVisible("OutlinePane", false);
                Keyboard.Focus(wordScroll);
            };
            Find<ItemsControl>("OutlineList").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnOutlineClick));
        }

        void ResetNavigation(FlowDocument wordDocument)
        {
            CloseSearch(false);
            SetVisible("OpenSearch", true);
            SetVisible("OutlinePane", false);
            SetVisible("OpenOutline", wordDocument != null);
            RefreshHeadings(wordDocument);
        }

        void RefreshHeadings(FlowDocument wordDocument)
        {
            var headings = wordDocument == null ? null : WordNavigation.Headings(wordDocument);
            Find<ItemsControl>("OutlineList").ItemsSource = headings;
            SetVisible("OutlineEmpty", headings != null && headings.Length == 0);
        }

        void OnOutlineClick(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var heading = button == null ? null : button.DataContext as WordHeading;
            if (heading != null) ScrollToWord(heading.Paragraph.ContentStart, heading.Paragraph);
        }

        void OpenSearch()
        {
            if (pdf == null && !HasWord) return;
            SetVisible("SearchBar", true);
            Keyboard.Focus(searchInput);
            searchInput.SelectAll();
        }

        void CloseSearch(bool focusReader)
        {
            SetVisible("SearchBar", false);
            SetVisible("ReplaceBar", false);
            Find<TextBox>("ReplaceInput").Clear();
            CancelSearch();
            ClearMatches();
            searchInput.Text = "";
            SetSearchStatus("输入关键词");
            if (focusReader) Keyboard.Focus(pdf == null ? (IInputElement)wordScroll : pdfScroll);
        }

        void CancelSearch()
        {
            if (search != null) search.Cancel();
        }

        void ClearMatches()
        {
            pdfMatches = null;
            wordMatches = null;
            matchIndex = 0;
            scanStatus = null;
            if (pdf != null) pdf.ClearMatches();
            HighlightWord(null);
        }

        async Task SearchAsync(string query, bool jump = true, int preferredIndex = 0)
        {
            if (!SearchVisible) return;
            CancelSearch();
            ClearMatches();
            // In Word, spaces are literal characters and may be the replacement target.
            if (pdf != null) query = query.Trim();
            if (query.Length == 0)
            {
                SetSearchStatus("输入关键词");
                return;
            }
            SetSearchStatus("正在查找…");

            var source = new CancellationTokenSource();
            var cancel = source.Token;
            search = source;
            var pdfView = pdf;
            var document = HasWord ? wordScroll.Document : null;
            try
            {
                await Task.Delay(160, cancel);
                cancel.ThrowIfCancellationRequested();
                if (pdfView != null)
                {
                    pdfMatches = new List<PdfMatch>();
                    var progress = new Progress<ScanProgress>(update =>
                    {
                        if (search != source || cancel.IsCancellationRequested) return;
                        scanStatus = "正在识别第 " + update.Page + " / " + pdfView.PageCount + " 页";
                        AddPdfResults(update.Added);
                    });
                    var result = await pdfView.FindAsync(query, progress, cancel);
                    cancel.ThrowIfCancellationRequested();
                    scanStatus = null;
                    if (result.MissingRecognizer)
                    {
                        scanStatus = "OCR 不可用";
                        Notice("请在 Windows 语言设置中安装对应语言的文字识别组件，再重试查找。");
                    }
                    else if (result.FailedPages > 0)
                        scanStatus = result.FailedPages + " 页未能检索";
                    AddPdfResults(result.Matches.GetRange(pdfMatches.Count, result.Matches.Count - pdfMatches.Count));
                    if (MatchCount == 0)
                        SetSearchStatus(scanStatus ?? (result.HasText ? "无匹配结果" : "未识别到文字"));
                    return;
                }
                else if (document != null)
                {
                    var results = await WordNavigation.FindAsync(document, query, cancel);
                    cancel.ThrowIfCancellationRequested();
                    wordMatches = results;
                    if (MatchCount == 0)
                    {
                        SetSearchStatus("无匹配结果");
                        return;
                    }
                }
                matchIndex = preferredIndex < MatchCount ? preferredIndex : 0;
                if (jump) ShowMatch();
                else SetSearchStatus("共 " + MatchCount + " 项");
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!closed && !cancel.IsCancellationRequested)
                {
                    ClearMatches();
                    SetSearchStatus("无法完成查找");
                    Debug.WriteLine(error.ToString());
                }
            }
            finally
            {
                if (search == source) search = null;
                source.Dispose();
            }
        }

        void AddPdfResults(ICollection<PdfMatch> matches)
        {
            bool first = pdfMatches.Count == 0;
            if (matches.Count > 0)
            {
                pdfMatches.AddRange(matches);
                pdf.AddMatches(matches);
                if (first)
                {
                    ShowMatch();
                    return;
                }
            }
            if (MatchCount > 0) UpdateMatchStatus();
            else if (scanStatus != null) SetSearchStatus(scanStatus);
        }

        void StepSearch(int direction)
        {
            if (MatchCount == 0) return;
            if (wordMatches != null && wordHit == null)
            {
                matchIndex = direction > 0 ? 0 : MatchCount - 1;
                ShowMatch();
                return;
            }
            if (MatchCount < 2) return;
            matchIndex = (matchIndex + direction + MatchCount) % MatchCount;
            ShowMatch();
        }

        void ShowMatch()
        {
            if (MatchCount == 0) return;
            if (pdfMatches != null)
            {
                pdfWheel.Stop();
                pdf.ShowMatch(pdfMatches[matchIndex]);
                UpdateIndicators();
            }
            else
            {
                var range = wordMatches[matchIndex];
                HighlightWord(range);
                ScrollToWord(range.Start, range.Start.Paragraph);
            }
            UpdateMatchStatus();
        }

        void UpdateMatchStatus()
        {
            string count = (matchIndex + 1) + " / " + MatchCount + " 项";
            SetSearchStatus(scanStatus == null ? count : count + " · " + scanStatus);
        }

        void HighlightWord(TextRange range)
        {
            // Selection highlights do not change the document or enter the undo stack.
            if (wordHit != null && wordScroll.Selection.Start.CompareTo(wordHit.Start) == 0 &&
                wordScroll.Selection.End.CompareTo(wordHit.End) == 0 && !wordScroll.IsKeyboardFocusWithin)
                wordScroll.Selection.Select(wordHit.End, wordHit.End);
            wordHit = range;
            if (range != null) wordScroll.Selection.Select(range.Start, range.End);
            QueueMarker();
        }

        void QueueMarker()
        {
            if (wordHit == null || wordScroll.IsKeyboardFocusWithin)
            {
                searchMarker.Children.Clear();
                return;
            }
            if (markerPending) return;
            markerPending = true;
            searchMarker.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(DrawMarker));
        }

        // Keep the current hit visible while the find/replace fields have focus.
        // The overlay never becomes part of the text, clipboard, or saved file.
        void DrawMarker()
        {
            markerPending = false;
            searchMarker.Children.Clear();
            if (closed || wordHit == null || wordViewport == null || wordScroll.IsKeyboardFocusWithin ||
                !wordScroll.IsVisible || !wordHit.Start.HasValidLayout) return;
            var transform = wordScroll.TransformToVisual(searchMarker);
            var position = wordHit.Start;
            var line = Rect.Empty;
            while (position != null && position.CompareTo(wordHit.End) < 0)
            {
                var next = position.GetNextInsertionPosition(LogicalDirection.Forward);
                if (next == null) break;
                var left = position.GetCharacterRect(LogicalDirection.Forward);
                var right = next.GetCharacterRect(LogicalDirection.Backward);
                if (!left.IsEmpty && !right.IsEmpty)
                {
                    if (!line.IsEmpty && left.Top >= line.Bottom - 1)
                    {
                        AddMarker(transform.TransformBounds(line));
                        line = Rect.Empty;
                    }
                    line.Union(left);
                    if (right.Top < left.Bottom) line.Union(right);
                }
                position = next;
            }
            if (!line.IsEmpty) AddMarker(transform.TransformBounds(line));
        }

        void AddMarker(Rect bounds)
        {
            var mark = new Border { Width = bounds.Width + 3, Height = bounds.Height, CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromArgb(113, 250, 185, 38)) };
            Canvas.SetLeft(mark, bounds.Left - 1.5);
            Canvas.SetTop(mark, bounds.Top);
            searchMarker.Children.Add(mark);
        }

        void ScrollToWord(TextPointer location, Paragraph paragraph)
        {
            if (wordViewport == null) return;
            wordWheel.Stop();
            wordScroll.UpdateLayout();
            var rect = location.GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty)
            {
                if (paragraph != null) paragraph.BringIntoView();
                return;
            }
            wordViewport.ScrollToVerticalOffset(wordViewport.VerticalOffset + rect.Top - Math.Min(100, wordViewport.ViewportHeight / 3));
        }

        void SetSearchStatus(string status)
        {
            Find<TextBlock>("SearchStatus").Text = status;
            Find<Button>("SearchPrevious").IsEnabled = MatchCount > 0;
            Find<Button>("SearchNext").IsEnabled = MatchCount > 0;
            Find<Button>("ReplaceOne").IsEnabled = Editing && MatchCount > 0;
            Find<Button>("ReplaceAll").IsEnabled = Editing && MatchCount > 0;
        }

        void OpenReplace()
        {
            if (!Editing) return;
            OpenSearch();
            SetVisible("ReplaceBar", true);
            SetSearchStatus(Find<TextBlock>("SearchStatus").Text);
            if (searchInput.Text.Length != 0) Find<TextBox>("ReplaceInput").Focus();
        }

        async void ReplaceMatches(bool all)
        {
            if (!Editing || wordMatches == null || wordMatches.Count == 0) return;
            var ranges = wordMatches;
            int index = matchIndex;
            string replacement = Find<TextBox>("ReplaceInput").Text;
            int count = all ? ranges.Count : 1;
            replacing = true;
            try
            {
                using (wordScroll.DeclareChangeBlock())
                {
                    for (int i = count - 1; i >= 0; i--)
                        ranges[all ? i : index].Text = replacement;
                }
            }
            finally { replacing = false; }
            await SearchAsync(searchInput.Text, !all, all ? 0 : index);
            if (SearchVisible && MatchCount == 0 && search == null)
                SetSearchStatus("已替换 " + count + " 项");
        }

        bool HandleSearchKey(KeyEventArgs args)
        {
            if (args.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                OpenSearch();
                return true;
            }
            if (!SearchVisible) return false;
            if (args.Key == Key.Escape)
            {
                CloseSearch(true);
                return true;
            }
            if (args.Key == Key.F3 || (args.Key == Key.Enter && searchInput.IsKeyboardFocused))
            {
                StepSearch((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                return true;
            }
            return false;
        }
    }
}

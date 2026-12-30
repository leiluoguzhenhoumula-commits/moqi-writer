using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Moqi
{
    sealed partial class Reader
    {
        enum ReviewTab { Closed, Notes, Changes, Spelling, Grammar }
        ReviewTab reviewTab;
        ReviewState review = new ReviewState();
        bool reviewStale;

        void InitializeWritingTools()
        {
            InitializeBrush();
            InitializeTemplates();
            InitializeObjectTools();
            Find<Button>("CloseReview").Click += (sender, args) => CloseReview();
            Find<Button>("NewComment").Click += (sender, args) => NewNote();
            Find<Button>("CommentsButton").Click += (sender, args) => OpenReview(ReviewTab.Notes);
            Find<Button>("TrackButton").Click += (sender, args) => ToggleTracking();
            Find<Button>("ChangesButton").Click += (sender, args) => OpenReview(ReviewTab.Changes);
            Find<Button>("SpellingButton").Click += (sender, args) => OpenReview(ReviewTab.Spelling);
            Find<Button>("GrammarButton").Click += (sender, args) => OpenReview(ReviewTab.Grammar);
        }

        void ResetWritingTools(FlowDocument document, WordBook book)
        {
            StopBrush();
            CloseReview();
            ignoredWords.Clear();
            ignoredGrammar.Clear();
            reviewStale = false;
            review = ReviewState.Load(document, book);
            if (document != null) UpdateReviewTools();
        }

        bool WritingToolKey(KeyEventArgs args)
        {
            if (args.Key == Key.Escape && brushFormat != null) { StopBrush(); return true; }
            if (args.Key == Key.Escape && reviewTab != ReviewTab.Closed && !SearchVisible)
            {
                CloseReview();
                wordScroll.Focus();
                return true;
            }
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && args.Key == Key.N)
            {
                TemplateMenu(Editing ? "TemplatesButton" : HasWord || pdf != null ? "NewButton" : "StartTemplate");
                return true;
            }
            if (!Editing) return false;
            Key key = args.Key == Key.System ? args.SystemKey : args.Key;
            if (key == Key.F7) { OpenReview(Keyboard.Modifiers == ModifierKeys.Control ? ReviewTab.Grammar : ReviewTab.Spelling); return true; }
            if (key == Key.M && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt)) { NewNote(); return true; }
            if (Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return false;
            if (key == Key.R) { ToggleTracking(); return true; }
            if (key == Key.C && wordScroll.IsKeyboardFocusWithin) { CaptureBrush(false); return true; }
            if (key == Key.V && brushFormat != null) { PaintFormat(); return true; }
            return false;
        }

        void ReviewTextChanged()
        {
            reviewStale = true;
            if (review.HasReview && !review.SuppressTracking && (review.Index == null || review.Index.Parts.Count < 400))
                EnsureReview();
        }

        void EnsureReview()
        {
            if (reviewStale || review.Index == null)
            {
                review.Sync(wordScroll.Document);
                reviewStale = false;
            }
        }

        ReviewState ReviewForSave()
        {
            if (review.HasReview || review.OriginalMarks.Count > 0) EnsureReview();
            return review;
        }

        void UpdateReviewTools()
        {
            var track = Find<Button>("TrackButton");
            track.Content = review.Tracking ? "● 正在修订" : "开启修订";
            track.Background = review.Tracking ? (Brush)window.Resources["ActiveTool"] : Brushes.Transparent;
            track.ToolTip = review.Tracking ? "停止记录后将保留待处理的修订  Ctrl+Shift+R" : "记录文字、格式、图片、表格结构与页面修改  Ctrl+Shift+R";
            Find<Button>("CommentsButton").Content = review.Comments.Count == 0 ? "查看批注" : "批注 " + review.Comments.Count;
            Find<Button>("ChangesButton").Content = review.Pending == 0 ? "查看修订" : "待审 " + review.Pending;
            SetActive("CommentsButton", reviewTab == ReviewTab.Notes);
            SetActive("ChangesButton", reviewTab == ReviewTab.Changes);
            SetActive("SpellingButton", reviewTab == ReviewTab.Spelling);
            SetActive("GrammarButton", reviewTab == ReviewTab.Grammar);
        }

        void CloseReview()
        {
            reviewTab = ReviewTab.Closed;
            SetVisible("ReviewPane", false);
            Find<StackPanel>("ReviewItems").Children.Clear();
            Find<WrapPanel>("ReviewActions").Children.Clear();
            if (HasWord) UpdateReviewTools();
        }

        void OpenReview(ReviewTab tab)
        {
            if (!Editing) return;
            StopBrush();
            SetVisible("OutlinePane", false);
            SetVisible("ReviewPane", true);
            reviewTab = tab;
            Find<ScrollViewer>("ReviewScroll").ScrollToTop();
            RefreshReview();
        }

        void RefreshReview()
        {
            if (!HasWord) return;
            if (review.HasReview || reviewTab != ReviewTab.Closed) EnsureReview();
            UpdateReviewTools();
            if (reviewTab == ReviewTab.Closed) return;
            var list = Find<StackPanel>("ReviewItems");
            var actions = Find<WrapPanel>("ReviewActions");
            list.Children.Clear();
            actions.Children.Clear();
            if (reviewTab == ReviewTab.Spelling) { ShowSpelling(list, actions); return; }
            if (reviewTab == ReviewTab.Grammar) { ShowGrammar(list, actions); return; }
            bool notes = reviewTab == ReviewTab.Notes;
            var entries = notes ? review.Comments : review.AllChanges().ToList();
            Find<TextBlock>("ReviewTitle").Text = (notes ? "批注" : "文档修订") + "  " + entries.Count;
            Find<TextBlock>("ReviewHint").Text = notes ? "选中文字后添加批注。点击摘录可定位原文。" :
                (review.Tracking ? "正在记录文字、格式、图片、表格结构与页面修改。点击摘录可定位原文。" : "记录已关闭。已有修订仍可接受或拒绝。");
            if (notes) ActionButton(actions, "＋ 添加批注", NewNote);
            else if (entries.Count > 0)
            {
                ActionButton(actions, "全部接受", () => ResolveChanges(null, false));
                ActionButton(actions, "全部拒绝", () => ResolveChanges(null, true));
            }
            else ActionButton(actions, review.Tracking ? "停止修订" : "开启修订", ToggleTracking);
            foreach (var item in entries.OrderBy(m => m.Start))
            {
                string current = review.Index.Text.Substring(item.Start, item.Length);
                var card = ReviewCard(list, (notes ? "" : item.Kind + "   ") + item.Author + "   " + item.Time.ToLocalTime().ToString("MM-dd HH:mm"));
                if (notes)
                {
                    Quote(card, current.Length == 0 ? "批注位置" : "“" + ShortText(current) + "”", item.Start, item.Length, item);
                    card.Children.Add(ReviewText(item.Note, Brushes.DarkSlateGray));
                }
                else if (item.ObjectEdit != null) ShowObjectChange(card, item);
                else if (item.OldPage != null || item.Prior != null)
                {
                    if (item.OldPage == null)
                        Quote(card, current.Length == 0 ? "空段落" : ShortText(current), item.Start, item.Length, item);
                    foreach (var value in item.Description()) card.Children.Add(ReviewText(value, Brushes.DarkSlateGray));
                    if (item.OldPage != null) ActionButton(card, "查看页面", PrintCurrent);
                }
                else
                {
                    var part = review.Index.StartPart(item);
                    int left = Math.Max(part.Start, item.Start - 9);
                    string before = review.Index.Text.Substring(left, item.Start - left);
                    string after = item.End >= part.End ? "" : review.Index.Text.Substring(item.End, Math.Min(9, part.End - item.End));
                    if (item.Removed.Length > 0)
                        card.Children.Add(ReviewText("删除  " + ShortText(item.Removed), Brushes.Firebrick));
                    var excerpt = Quote(card, "", item.Start, item.Length, item);
                    if (before.Length > 0) excerpt.Inlines.Add(new Run(before) { Foreground = Brushes.DimGray });
                    excerpt.Inlines.Add(new Run(current.Length == 0 ? "〔删除处〕" : ShortText(current)) {
                        FontWeight = FontWeights.Bold, TextDecorations = TextDecorations.Underline });
                    if (after.Length > 0) excerpt.Inlines.Add(new Run(after) { Foreground = Brushes.DimGray });
                }
                var buttons = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                card.Children.Add(buttons);
                if (notes)
                {
                    ActionButton(buttons, "编辑", () => EditNote(item));
                    ActionButton(buttons, "删除", () => { review.Comments.Remove(item); MarkModified(); RefreshReview(); });
                }
                else
                {
                    ActionButton(buttons, "接受", () => ResolveChanges(item, false));
                    ActionButton(buttons, "拒绝", () => ResolveChanges(item, true));
                }
            }
        }

        static string ShortText(string text)
        {
            return text.Length <= 130 ? text : text.Substring(0, 129) + "…";
        }

        StackPanel ReviewCard(Panel parent, string heading)
        {
            var panel = new StackPanel();
            parent.Children.Add(new Border { Background = Brushes.White, BorderBrush = (Brush)window.Resources["Line"],
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(11, 9, 11, 6),
                Margin = new Thickness(0, 0, 0, 9), Child = panel });
            var title = ReviewText(heading, (Brush)window.Resources["Muted"]);
            title.FontSize = 12;
            panel.Children.Add(title);
            return panel;
        }

        static TextBlock ReviewText(string text, Brush ink)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = ink,
                LineHeight = 20, Margin = new Thickness(0, 2, 0, 3) };
        }

        Button ActionButton(Panel panel, string label, Action action)
        {
            var button = new Button { Content = label, Style = (Style)window.Resources["ToolbarButton"],
                Padding = new Thickness(8, 3, 8, 3), Foreground = (Brush)window.Resources["Accent"],
                Margin = new Thickness(0, 0, 4, 0), MinHeight = 27 };
            button.Click += (sender, args) => action();
            panel.Children.Add(button);
            return button;
        }

        TextBlock Quote(Panel parent, string title, int start, int length, ReviewMark mark = null)
        {
            var button = ActionButton(parent, "", () =>
            {
                if (mark != null) { EnsureReview(); SelectReviewRange(review.Index.MarkRange(mark)); }
                else LocateReview(start, length);
            });
            button.Padding = new Thickness(5, 4, 5, 4);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            var excerpt = ReviewText(title, (Brush)window.Resources["Accent"]);
            button.Content = excerpt;
            button.Background = (Brush)window.Resources["ActiveTool"];
            button.ToolTip = "在正文中定位";
            return excerpt;
        }

        void LocateReview(int start, int length)
        {
            EnsureReview();
            SelectReviewRange(review.Index.Range(start, length));
        }

        void SelectReviewRange(TextRange range)
        {
            if (range == null) return;
            wordScroll.Focus();
            wordScroll.Selection.Select(range.Start, range.End);
            ScrollToWord(range.Start, range.Start.Paragraph);
        }

        void NewNote()
        {
            if (!Editing) return;
            EnsureReview();
            int start = review.Index.Position(wordScroll.Selection.Start);
            int end = review.Index.Position(wordScroll.Selection.End);
            string note = AskText("添加批注", start == end ? "在光标处添加批注" : ShortText(wordScroll.Selection.Text), "", true);
            if (note != null) AddNote(start, end - start, note);
        }

        void AddNote(int position, int length, string note)
        {
            EnsureReview();
            var item = new ReviewMark { Start = position, Length = length, Note = note, Anchor = wordScroll.Selection.Start.Paragraph };
            review.Comments.Add(item);
            MarkModified();
            OpenReview(ReviewTab.Notes);
            SelectReviewRange(review.Index.MarkRange(item));
        }

        void EditNote(ReviewMark item)
        {
            string content = AskText("编辑批注", "批注内容", item.Note, true);
            if (content == null || content == item.Note) return;
            item.Note = content;
            item.Time = DateTime.UtcNow;
            MarkModified();
            RefreshReview();
        }

        void ToggleTracking()
        {
            if (!Editing) return;
            EnsureReview();
            review.Tracking = !review.Tracking;
            MarkModified();
            OpenReview(ReviewTab.Changes);
            wordScroll.Focus();
        }

        void ResolveChanges(ReviewMark single, bool reject)
        {
            EnsureReview();
            var changes = review.AllChanges().Where(m => single == null || m == single).OrderByDescending(m => m.Start).ToArray();
            if (changes.Length == 0) { RefreshReview(); return; }
            var page = review.PageChange;
            if (page != null && (single == null || single == page))
            {
                if (reject) pageLayout = page.OldPage.Copy();
                review.PageChange = null;
            }
            review.SuppressTracking = true;
            try
            {
                using (wordScroll.DeclareChangeBlock())
                    foreach (var mark in changes.Where(m => m.Prior != null)) review.ResolveStyle(wordScroll, mark, reject);
                EnsureReview();
            }
            finally { review.SuppressTracking = false; }
            using (wordScroll.DeclareChangeBlock())
                foreach (var mark in changes.Where(m => m.Prior == null && m.OldPage == null && m.ObjectEdit == null))
                    review.Resolve(wordScroll.Document, mark, reject);
            EnsureReview();
            foreach (var mark in changes.Where(m => m.ObjectEdit != null)) review.ResolveObject(wordScroll, originalBook, mark, reject);
            MarkModified();
            UpdateFormat();
            RefreshHeadings(wordScroll.Document);
            RefreshReview();
            wordScroll.Focus();
        }

        string AskText(string title, string label, string value, bool multi)
        {
            var input = new TextBox { Text = value, TextWrapping = TextWrapping.Wrap, AcceptsReturn = multi,
                MinHeight = multi ? 108 : 34, MaxHeight = 260, Padding = new Thickness(7), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 10, 0, 15) };
            var ok = new Button { Content = "确定", Style = (Style)window.Resources["PrimaryButton"], MinWidth = 84, IsDefault = !multi };
            var cancel = new Button { Content = "取消", IsCancel = true, Style = (Style)window.Resources["ToolbarButton"], Margin = new Thickness(0,0,8,0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            var panel = new StackPanel { Margin = new Thickness(22) };
            panel.Children.Add(ReviewText(label, Brushes.DarkSlateGray));
            panel.Children.Add(input);
            panel.Children.Add(buttons);
            var prompt = new Window { Owner = window, Title = title, ShowInTaskbar = false, FontSize = 14,
                FontFamily = window.FontFamily, Width = 430, SizeToContent = SizeToContent.Height, Content = panel,
                Background = window.Background, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            Action confirm = () => { if (!String.IsNullOrWhiteSpace(input.Text)) prompt.DialogResult = true; };
            ok.Click += (sender, args) => confirm();
            input.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { args.Handled = true; confirm(); }
            };
            prompt.Loaded += (sender, args) => { input.Focus(); input.SelectAll(); };
            return prompt.ShowDialog() == true ? input.Text.Trim() : null;
        }
    }
}

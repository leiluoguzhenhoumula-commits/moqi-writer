using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Moqi
{
    sealed partial class Reader
    {
        sealed class BrushFormat
        {
            internal readonly Dictionary<DependencyProperty, object> Character = new Dictionary<DependencyProperty, object>();
            internal int? Heading;
            internal double Indent, Height;
            internal TextAlignment Alignment;
            internal bool Repeat;
        }

        BrushFormat brushFormat;

        void InitializeBrush()
        {
            var button = Find<Button>("FormatBrush");
            bool repeat = false;
            button.PreviewMouseLeftButtonDown += (sender, args) => repeat = args.ClickCount >= 2;
            button.Click += (sender, args) =>
            {
                if (!repeat && brushFormat != null) StopBrush();
                else CaptureBrush(repeat);
                repeat = false;
            };
            wordScroll.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((sender, args) =>
            {
                if (brushFormat != null && !wordScroll.Selection.IsEmpty) PaintFormat();
            }), true);
        }

        void CaptureBrush(bool repeat)
        {
            if (!Editing) return;
            var selection = wordScroll.Selection;
            var paragraph = selection.Start.Paragraph;
            if (paragraph == null) return;
            var copy = new BrushFormat { Repeat = repeat, Indent = paragraph.TextIndent,
                Height = paragraph.LineHeight, Alignment = paragraph.TextAlignment, Heading = WordHeading.Level(paragraph) };
            var properties = new[] { TextElement.FontFamilyProperty, TextElement.FontSizeProperty, TextElement.FontWeightProperty,
                TextElement.FontStyleProperty, TextElement.ForegroundProperty, Inline.TextDecorationsProperty };
            foreach (var property in properties)
            {
                object value = selection.GetPropertyValue(property);
                if (value == DependencyProperty.UnsetValue) value = new TextRange(selection.Start, selection.Start).GetPropertyValue(property);
                if (property == Inline.TextDecorationsProperty && value == null) value = new TextDecorationCollection();
                if (value != null && value != DependencyProperty.UnsetValue) copy.Character[property] = value;
            }
            brushFormat = copy;
            SetActive("FormatBrush", true);
            wordScroll.Cursor = Cursors.Pen;
            Notice(repeat ? "连续格式刷已开启。拖选要套用的文字，按 Esc 结束。" : "拖选要套用格式的文字，或选好后按 Ctrl+Shift+V。按 Esc 取消。");
            wordScroll.Focus();
        }

        void StopBrush()
        {
            if (brushFormat == null) return;
            brushFormat = null;
            wordScroll.ClearValue(FrameworkElement.CursorProperty);
            SetActive("FormatBrush", false);
            SetVisible("Notice", false);
        }

        void PaintFormat()
        {
            if (brushFormat == null || !Editing) return;
            var copy = brushFormat;
            using (wordScroll.DeclareChangeBlock())
            {
                FormatParagraphs(p =>
                {
                    p.TextAlignment = copy.Alignment;
                    p.TextIndent = copy.Indent;
                    p.LineHeight = copy.Height;
                    WordHeading.SetLevel(p, copy.Heading);
                });
                foreach (var pair in copy.Character)
                    wordScroll.Selection.ApplyPropertyValue(pair.Key, pair.Value);
            }
            if (!copy.Repeat) StopBrush();
            UpdateFormat();
        }
    }
}

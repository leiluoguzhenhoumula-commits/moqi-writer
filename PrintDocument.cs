using System;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Printing;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Xps.Packaging;
using Microsoft.Win32;

namespace Moqi
{
    // A range keeps the original document's numbering and page count. The
    // editor, preview, printer and PDF exporter never share a live text view.
    sealed class PrintPages : DocumentPaginator
    {
        readonly DocumentPaginator text;
        readonly PdfBook pdf;
        readonly int offset, count, total;
        readonly PageLayout layout;

        internal PrintPages(FlowDocument word, PdfBook pdf, PageLayout settings, int from, int to)
        {
            layout = settings.Copy();
            layout.Validate();
            this.pdf = pdf;
            if (word != null)
            {
                word.PageWidth = PageSize.Width;
                word.PageHeight = PageSize.Height;
                word.PagePadding = layout.Padding;
                word.ColumnWidth = double.PositiveInfinity;
                FitPictures(word);
                text = ((IDocumentPaginatorSource)word).DocumentPaginator;
                text.PageSize = PageSize;
                text.ComputePageCount();
                total = text.PageCount;
            }
            else total = pdf.Pages.Length;
            if (from < 1 || from > total || to < from)
                throw new InvalidOperationException("页码范围无效。这份文档共 " + total + " 页。");
            offset = from - 1;
            count = Math.Min(to, total) - offset;
            CheckBand(true);
            CheckBand(false);
        }

        public override bool IsPageCountValid { get { return true; } }
        public override int PageCount { get { return count; } }
        public override IDocumentPaginatorSource Source { get { return text == null ? null : text.Source; } }
        public override Size PageSize { get { return layout.Sheet; } set { } }

        void FitPictures(FlowDocument word)
        {
            double width = PageSize.Width - layout.Padding.Left - layout.Padding.Right;
            double height = PageSize.Height - layout.Padding.Top - layout.Padding.Bottom;
            foreach (var inline in WordNavigation.EnumerateParagraphs(word.Blocks)
                .SelectMany(p => p.Inlines.OfType<InlineUIContainer>()))
            {
                var image = inline.Child as Image;
                if (image == null) continue;
                // Print-only images remember their natural limits when switching
                // back and forth between paper sizes in the same preview.
                if (!(image.Tag is Size)) image.Tag = new Size(image.MaxWidth, image.MaxHeight);
                var natural = (Size)image.Tag;
                image.MaxWidth = Math.Min(natural.Width, width);
                image.MaxHeight = Math.Min(natural.Height, height - 25);
            }
        }

        static FormattedText Line(string text)
        {
            return new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 10 * 96.0 / 72, Brushes.DarkSlateGray, 1.0);
        }

        void CheckBand(bool header)
        {
            string caption = header ? layout.Header : layout.Footer;
            double width = PageSize.Width - layout.Padding.Left - layout.Padding.Right;
            if (layout.NumberOn(header))
            {
                double number = Line(layout.Label(total - 1, total)).Width;
                width = layout.Location == NumberLocation.FooterCenter ? (width - number) / 2 - 10 : width - number - 10;
            }
            if (caption.Length != 0 && Line(caption).Width > width)
                throw new InvalidOperationException((header ? "页眉" : "页脚") + "文字过长，请缩短文字或调整页码位置。");
        }

        void DrawBand(DrawingContext context, bool header, int index)
        {
            string caption = header ? layout.Header : layout.Footer;
            var pad = layout.Padding;
            double center = header ? pad.Top / 2 : PageSize.Height - pad.Bottom / 2;
            if (caption.Length > 0)
            {
                var title = Line(caption);
                context.DrawText(title, new Point(pad.Left, center - title.Height / 2));
            }
            if (!layout.NumberOn(header)) return;
            var label = Line(layout.Label(index, total));
            double x = PageSize.Width - pad.Right - label.Width;
            if (layout.Location == NumberLocation.FooterCenter) x = (x + pad.Left) / 2;
            context.DrawText(label, new Point(x, center - label.Height / 2));
        }

        sealed class PageWithBands : DocumentPage
        {
            readonly DocumentPage original;
            readonly ContainerVisual container;
            internal PageWithBands(ContainerVisual content, Size paper, DocumentPage page)
                : base(content, paper, new Rect(paper), new Rect(paper))
            {
                original = page;
                container = content;
            }

            public override void Dispose()
            {
                container.Children.Clear();
                if (original != null) original.Dispose();
                base.Dispose();
            }
        }

        public override DocumentPage GetPage(int pageNumber)
        {
            if (pageNumber < 0 || pageNumber >= count) return DocumentPage.Missing;
            int index = offset + pageNumber;
            var content = new ContainerVisual();
            DocumentPage page = null;
            if (text != null)
            {
                page = text.GetPage(index);
                if (page == DocumentPage.Missing) throw new InvalidDataException("无法生成预览页。");
                content.Children.Add(page.Visual);
            }
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                if (pdf != null)
                {
                    var image = pdf.PrintPage(index);
                    var size = pdf.Pages[index];
                    var pad = layout.Padding;
                    double width = PageSize.Width - pad.Left - pad.Right;
                    double height = PageSize.Height - pad.Top - pad.Bottom;
                    double scale = Math.Min(width / size.Width, height / size.Height);
                    double w = size.Width * scale, h = size.Height * scale;
                    context.DrawImage(image, new Rect(pad.Left + (width - w) / 2, pad.Top + (height - h) / 2, w, h));
                }
                DrawBand(context, true, index);
                DrawBand(context, false, index);
            }
            content.Children.Add(drawing);
            return new PageWithBands(content, PageSize, page);
        }

        internal byte[] ToXps(PrintTicket ticket)
        {
            using (var data = new MemoryStream())
            {
                using (var package = Package.Open(data, FileMode.Create, FileAccess.ReadWrite))
                using (var xps = new XpsDocument(package, CompressionOption.Fast, "memorystream://" + Guid.NewGuid().ToString("N") + "/print.xps"))
                    XpsDocument.CreateXpsDocumentWriter(xps).Write(this, ticket);
                return data.ToArray();
            }
        }
    }

    sealed partial class Reader
    {
        bool printing;
        PageLayout pageLayout = new PageLayout();

        void InitializePrinting()
        {
            Find<Button>("PageSettingsButton").Click += (sender, args) => PrintCurrent();
            Find<Button>("PrintButton").Click += (sender, args) => PrintCurrent();
            Find<Button>("ExportPdfButton").Click += (sender, args) => ExportPdf();
        }

        void SetPrinting(bool busy)
        {
            printing = busy;
            Find<Button>("PageSettingsButton").IsEnabled = !busy;
            Find<Button>("PrintButton").IsEnabled = !busy;
            Find<Button>("ExportPdfButton").IsEnabled = !busy;
        }

        string ChoosePdfPath()
        {
            string name = Path.GetFileNameWithoutExtension(documentName);
            var dialog = new SaveFileDialog
            {
                Title = "导出 PDF", Filter = "PDF 文档 (*.pdf)|*.pdf",
                DefaultExt = ".pdf", AddExtension = true, OverwritePrompt = true,
                FileName = name + (pdf == null ? "" : " - 打印版") + ".pdf"
            };
            if (documentPath != null) dialog.InitialDirectory = Path.GetDirectoryName(documentPath);
            if (dialog.ShowDialog(window) != true) return null;
            if (!String.Equals(Path.GetExtension(dialog.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请使用 .pdf 扩展名。");
            if (String.Equals(dialog.FileName, documentPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请另选文件名，以免覆盖正在阅读的 PDF。");
            return dialog.FileName;
        }

        PrintPages PreparePrint(PageLayout layout, int from, int to)
        {
            var word = pdf == null ? WordBook.ForPrint(WordWriter.Snapshot(wordScroll.Document, originalBook)) : null;
            return new PrintPages(word, pdf == null ? null : pdf.PrintSource, layout, from, to);
        }

        void ApplyLayout(PageLayout layout)
        {
            if ((HasWord && !Editing) || layout.SameAs(pageLayout)) return;
            if (HasWord) review.RecordPage(pageLayout, layout);
            pageLayout = layout.Copy();
            if (HasWord) { MarkModified(); RefreshReview(); }
        }

        void PrintCurrent()
        {
            if (printing || restoring || pending != null || (!HasWord && pdf == null)) return;
            try
            {
                var snapshot = pdf == null ? WordWriter.Snapshot(wordScroll.Document, originalBook) : null;
                var preview = new PagePreview(window, documentName, pageLayout, snapshot, pdf == null ? null : pdf.PrintSource);
                if (HasWord && !Editing) preview.UseTemporarySettings();
                if (!preview.Show()) return;
                ApplyLayout(preview.Settings);
                if (preview.Action == PreviewAction.Print) SendToPrinter(preview.PageCount, preview.Settings);
                if (preview.Action == PreviewAction.Export) ExportPdf(preview.Settings);
            }
            catch (Exception error) { Notice("无法生成预览。" + error.Message); }
        }

        async void SendToPrinter(int count, PageLayout layout)
        {
            SetPrinting(true);
            try
            {
                var dialog = new PrintDialog { UserPageRangeEnabled = true, MinPage = 1, MaxPage = (uint)count };
                var proposed = dialog.PrintTicket ?? new PrintTicket();
                layout.SetTicket(proposed);
                dialog.PrintTicket = proposed;
                if (dialog.ShowDialog() != true) return;
                var ticket = dialog.PrintTicket;
                var media = ticket.PageMediaSize;
                var paper = layout.Sheet;
                bool landscape = ticket.PageOrientation == PageOrientation.Landscape || ticket.PageOrientation == PageOrientation.ReverseLandscape;
                if (landscape != layout.Landscape || (media != null && media.Width.HasValue && media.Height.HasValue &&
                    (Math.Abs(Math.Min(media.Width.Value, media.Height.Value) - Math.Min(paper.Width, paper.Height)) > 3 ||
                     Math.Abs(Math.Max(media.Width.Value, media.Height.Value) - Math.Max(paper.Width, paper.Height)) > 3)))
                    throw new InvalidOperationException("打印机纸张或方向与预览不一致，请在预览中设置纸张，并选择支持该规格的打印机。");
                int first = 1, last = count;
                if (dialog.PageRangeSelection == PageRangeSelection.UserPages)
                {
                    first = dialog.PageRange.PageFrom;
                    last = dialog.PageRange.PageTo;
                }
                bool virtualPdf = PdfOutput.IsPdfQueue(dialog.PrintQueue);
                string target = virtualPdf ? ChoosePdfPath() : null;
                if (virtualPdf && target == null) return;
                var pages = PreparePrint(layout, first, last);
                if (virtualPdf)
                    await WritePdfAsync(pages, ticket, dialog.PrintQueue.FullName, target);
                else
                {
                    var area = dialog.PrintQueue.GetPrintCapabilities(ticket).PageImageableArea;
                    var pad = layout.Padding;
                    if (area != null && (pad.Left < area.OriginWidth || pad.Top < area.OriginHeight ||
                        paper.Width - pad.Right > area.OriginWidth + area.ExtentWidth ||
                        paper.Height - pad.Bottom > area.OriginHeight + area.ExtentHeight))
                    {
                        if (MessageBox.Show(window, "设置的页边距可能超出这台打印机的可打印范围，仍要继续打印吗？",
                            "墨栖文档", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    }
                    dialog.PrintDocument(pages, documentName);
                    Notice("已提交打印任务，共 " + pages.PageCount + " 页。");
                }
            }
            catch (PrintingCanceledException) { }
            catch (Exception error) { Notice("打印失败，请检查打印机和页面设置。" + error.Message); }
            finally { SetPrinting(false); }
        }

        async void ExportPdf(PageLayout layout = null)
        {
            if (!HasWord || printing || restoring || pending != null) return;
            SetPrinting(true);
            try
            {
                string path = ChoosePdfPath();
                if (path != null) await ExportLayoutToAsync(path, layout ?? pageLayout);
            }
            catch (Exception error) { Notice("导出 PDF 失败。" + error.Message); }
            finally { SetPrinting(false); }
        }

        Task ExportToAsync(string path)
        {
            return ExportLayoutToAsync(path, pageLayout);
        }

        Task ExportLayoutToAsync(string path, PageLayout layout)
        {
            string printer = PdfOutput.FindPrinter();
            var ticket = new PrintTicket { OutputColor = OutputColor.Color, CopyCount = 1 };
            layout.SetTicket(ticket);
            var pages = PreparePrint(layout, 1, Int32.MaxValue);
            return WritePdfAsync(pages, ticket, printer, path);
        }

        async Task WritePdfAsync(PrintPages pages, PrintTicket ticket, string printer, string target)
        {
            string title = documentName;
            var current = wordScroll.Document;
            var bytes = pages.ToXps(ticket);
            Notice("正在导出 PDF，共 " + pages.PageCount + " 页…");
            await Task.Run(() => PdfOutput.Write(printer, title, bytes, target, pages.PageCount, pages.PageSize));
            if (!closed && current == wordScroll.Document)
                Notice("已导出 " + pages.PageCount + " 页 PDF，保存到 " + target);
        }
    }
}

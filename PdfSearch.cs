using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Moqi
{
    sealed class PdfMatch
    {
        public readonly int PageIndex;
        // Positions are fractions of the displayed page, with a top-left origin.
        public readonly Rect[] Rectangles;

        public PdfMatch(int pageIndex, Rect[] rectangles)
        {
            PageIndex = pageIndex;
            Rectangles = rectangles;
        }
    }

    sealed class PdfSearchResult
    {
        public readonly List<PdfMatch> Matches = new List<PdfMatch>();
        public bool HasText;
        public bool MissingRecognizer;
        public int FailedPages;
    }

    sealed class ScanProgress
    {
        public int Page;
        public PdfMatch[] Added;
    }

    sealed partial class PdfBook
    {
        readonly SemaphoreSlim searchGate = new SemaphoreSlim(1, 1);
        readonly Dictionary<int, ScanText> scans = new Dictionary<int, ScanText>();
        ScanRecognizer recognizer;

        public Task<PdfSearchResult> FindAsync(string query, IProgress<ScanProgress> progress, CancellationToken cancel)
        {
            return Task.Run(async () =>
            {
                // A new query can reuse the one page already being recognized by its predecessor.
                await searchGate.WaitAsync(cancel).ConfigureAwait(false);
                try
                {
                    var result = new PdfSearchResult();
                    int sent = 0;
                    for (int index = 0; index < Pages.Length; index++)
                    {
                        var hits = new List<PdfMatch>();
                        bool scan;
                        int sourceWidth;
                        lock (PdfNative.Sync)
                        {
                            cancel.ThrowIfCancellationRequested();
                            scan = FindOnPage(index, query, hits, result, cancel, out sourceWidth);
                        }
                        if (scan && !result.MissingRecognizer)
                        {
                            ScanText text;
                            if (!scans.TryGetValue(index, out text))
                            {
                                progress.Report(new ScanProgress
                                {
                                    Page = index + 1,
                                    Added = result.Matches.GetRange(sent, result.Matches.Count - sent).ToArray()
                                });
                                sent = result.Matches.Count;
                                text = await ReadScanAsync(index, sourceWidth, result, cancel).ConfigureAwait(false);
                            }
                            cancel.ThrowIfCancellationRequested();
                            if (text != null)
                            {
                                result.HasText |= text.Length > 0 || (text.OriginalSize != null && text.OriginalSize.Length > 0);
                                AddScanMatches(index, query, text, hits);
                            }
                        }
                        result.Matches.AddRange(hits);
                    }
                    return result;
                }
                finally { searchGate.Release(); }
            }, cancel);
        }

        async Task<ScanText> ReadScanAsync(int index, int sourceWidth, PdfSearchResult result, CancellationToken cancel)
        {
            ScanText text = null;
            try
            {
                if (recognizer == null) recognizer = new ScanRecognizer();
                var page = Pages[index];
                int width = recognizer.PixelWidth(page.Width, page.Height);
                text = await RecognizePageAsync(index, width, cancel).ConfigureAwait(false);
                if (sourceWidth > 0 && sourceWidth < width * .7 && text.Length < 100)
                {
                    // Upscaling a small scan can distort narrow letters. Keep a second reading at native size.
                    text.OriginalSize = await RecognizePageAsync(index, sourceWidth, cancel).ConfigureAwait(false);
                }
                scans[index] = text;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                Debug.WriteLine(error);
                if (recognizer == null) result.MissingRecognizer = true;
                else result.FailedPages++;
            }
            return text;
        }

        Task<ScanText> RecognizePageAsync(int index, int width, CancellationToken cancel)
        {
            BitmapSource bitmap;
            lock (PdfNative.Sync)
            {
                cancel.ThrowIfCancellationRequested();
                bitmap = Render(index, width);
            }
            cancel.ThrowIfCancellationRequested();
            return recognizer.ReadAsync(bitmap);
        }

        static void AddScanMatches(int index, string query, ScanText text, List<PdfMatch> hits)
        {
            var native = hits.ToArray();
            foreach (var match in text.Find(index, query))
            {
                // Scans sometimes have a digital page number or a partial text layer on top.
                if (!native.Any(hit => hit.Rectangles.Any(box => match.Rectangles.Any(box.IntersectsWith))))
                    hits.Add(match);
            }
            if (native.Length > 0 && hits.Count > native.Length)
                hits.Sort((a, b) => a.Rectangles.FirstOrDefault().Top.CompareTo(b.Rectangles.FirstOrDefault().Top));
        }

        bool FindOnPage(int index, string query, List<PdfMatch> hits, PdfSearchResult result,
            CancellationToken cancel, out int sourceWidth)
        {
            sourceWidth = 0;
            IntPtr page = PdfNative.FPDF_LoadPage(document, index);
            if (page == IntPtr.Zero)
            {
                result.FailedPages++;
                return false;
            }
            IntPtr text = IntPtr.Zero;
            IntPtr search = IntPtr.Zero;
            try
            {
                text = PdfNative.FPDFText_LoadPage(page);
                int characters = text == IntPtr.Zero ? 0 : PdfNative.FPDFText_CountChars(text);
                bool scan = characters < 160 && HasLargeImage(page, Pages[index], out sourceWidth);
                if (characters <= 0) return true;
                result.HasText = true;
                search = PdfNative.FPDFText_FindStart(text, query, 0, 0);
                if (search == IntPtr.Zero) return scan;
                while (PdfNative.FPDFText_FindNext(search) != 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    int first = PdfNative.FPDFText_GetSchResultIndex(search);
                    int count = PdfNative.FPDFText_GetSchCount(search);
                    hits.Add(new PdfMatch(index, FindRectangles(page, text, first, count)));
                }
                return scan;
            }
            finally
            {
                if (search != IntPtr.Zero) PdfNative.FPDFText_FindClose(search);
                if (text != IntPtr.Zero) PdfNative.FPDFText_ClosePage(text);
                PdfNative.FPDF_ClosePage(page);
            }
        }

        static bool HasLargeImage(IntPtr page, Page size, out int sourceWidth)
        {
            sourceWidth = 0;
            const int imageObject = 3;
            double pageArea = size.Width * size.Height * (72.0 / 96) * (72.0 / 96);
            double imageArea = 0;
            int count = PdfNative.FPDFPage_CountObjects(page);
            for (int i = 0; i < count; i++)
            {
                IntPtr item = PdfNative.FPDFPage_GetObject(page, i);
                if (item == IntPtr.Zero || PdfNative.FPDFPageObj_GetType(item) != imageObject) continue;
                float left, bottom, right, top;
                if (PdfNative.FPDFPageObj_GetBounds(item, out left, out bottom, out right, out top) == 0) continue;
                double area = Math.Abs((right - left) * (top - bottom));
                imageArea += area;
                uint width, height;
                if (area >= pageArea * .95 && PdfNative.FPDFImageObj_GetImagePixelSize(item, out width, out height) != 0
                    && width > 0 && height > 0 && Math.Max(width, height) <= 1200)
                {
                    sourceWidth = (int)(size.Width >= size.Height ? Math.Max(width, height) : Math.Min(width, height));
                }
                if (imageArea >= pageArea * .45) return true;
            }
            return false;
        }

        static Rect[] FindRectangles(IntPtr page, IntPtr text, int first, int count)
        {
            const int scale = 20000;
            int lines = PdfNative.FPDFText_CountRects(text, first, count);
            var rectangles = new List<Rect>(Math.Max(0, lines));
            for (int line = 0; line < lines; line++)
            {
                double left, top, right, bottom;
                int x1, y1, x2, y2;
                if (PdfNative.FPDFText_GetRect(text, line, out left, out top, out right, out bottom) == 0 ||
                    PdfNative.FPDF_PageToDevice(page, 0, 0, scale, scale, 0, left, top, out x1, out y1) == 0 ||
                    PdfNative.FPDF_PageToDevice(page, 0, 0, scale, scale, 0, right, bottom, out x2, out y2) == 0)
                    continue;
                var rect = new Rect(new Point(x1 / (double)scale, y1 / (double)scale),
                    new Point(x2 / (double)scale, y2 / (double)scale));
                rect.Intersect(new Rect(0, 0, 1, 1));
                if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0) rectangles.Add(rect);
            }
            return rectangles.ToArray();
        }
    }

    static partial class PdfNative
    {
        [DllImport(Library)] public static extern int FPDFImageObj_GetImagePixelSize(IntPtr item, out uint width, out uint height);
        [DllImport(Library)] public static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Library)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(Library)] public static extern int FPDFPageObj_GetType(IntPtr item);
        [DllImport(Library)] public static extern int FPDFPageObj_GetBounds(IntPtr item, out float left,
            out float bottom, out float right, out float top);
        [DllImport(Library)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Library)] public static extern void FPDFText_ClosePage(IntPtr text);
        [DllImport(Library)] public static extern int FPDFText_CountChars(IntPtr text);
        [DllImport(Library, ExactSpelling = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr FPDFText_FindStart(IntPtr text, string query, uint flags, int start);
        [DllImport(Library)] public static extern int FPDFText_FindNext(IntPtr search);
        [DllImport(Library)] public static extern void FPDFText_FindClose(IntPtr search);
        [DllImport(Library)] public static extern int FPDFText_GetSchResultIndex(IntPtr search);
        [DllImport(Library)] public static extern int FPDFText_GetSchCount(IntPtr search);
        [DllImport(Library)] public static extern int FPDFText_CountRects(IntPtr text, int first, int count);
        [DllImport(Library)] public static extern int FPDFText_GetRect(IntPtr text, int index,
            out double left, out double top, out double right, out double bottom);
        [DllImport(Library)] public static extern int FPDF_PageToDevice(IntPtr page, int left, int top,
            int width, int height, int rotation, double x, double y, out int pixelX, out int pixelY);
    }

    sealed class PdfHighlights : FrameworkElement
    {
        static readonly Brush Normal = new SolidColorBrush(Color.FromArgb(96, 255, 213, 79));
        static readonly Brush Current = new SolidColorBrush(Color.FromArgb(155, 255, 157, 35));
        IEnumerable<PdfMatch> matches;
        PdfMatch selected;

        public void Update(IEnumerable<PdfMatch> items, PdfMatch active)
        {
            matches = items;
            selected = active;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            if (matches == null) return;
            foreach (var match in matches)
                foreach (var rect in match.Rectangles)
                    context.DrawRectangle(match == selected ? Current : Normal, null, new Rect(
                        rect.X * ActualWidth, rect.Y * ActualHeight, rect.Width * ActualWidth, rect.Height * ActualHeight));
        }
    }
}

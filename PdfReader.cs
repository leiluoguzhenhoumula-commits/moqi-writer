using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace Moqi
{
    sealed class PdfPasswordException : Exception { }

    sealed partial class PdfBook : IDisposable
    {
        internal struct Page
        {
            public double Width, Height, Top;
        }

        readonly PdfHandle document;
        public readonly Page[] Pages;
        public readonly double Width, Height;

        PdfBook(PdfHandle document, CancellationToken cancel)
        {
            this.document = document;
            Pages = new Page[PdfNative.FPDF_GetPageCount(document)];
            if (Pages.Length == 0) throw new InvalidDataException("PDF 没有可阅读的页面。");

            for (int index = 0; index < Pages.Length; index++)
            {
                cancel.ThrowIfCancellationRequested();
                PdfNative.PageSize size;
                if (PdfNative.FPDF_GetPageSizeByIndexF(document, index, out size) == 0 ||
                    !(size.Width > 0 && size.Height > 0) ||
                    Single.IsInfinity(size.Width) || Single.IsInfinity(size.Height))
                    size = new PdfNative.PageSize { Width = 612, Height = 792 };
                double width = size.Width * 96.0 / 72;
                double height = size.Height * 96.0 / 72;
                Pages[index] = new Page { Width = width, Height = height, Top = Height };
                Width = Math.Max(Width, width);
                Height += height;
            }
        }

        public static Task<PdfBook> LoadAsync(string path, string password, CancellationToken cancel)
        {
            return Task.Run(() =>
            {
                lock (PdfNative.Sync)
                {
                    cancel.ThrowIfCancellationRequested();
                    var document = new PdfHandle(path, password);
                    try { return new PdfBook(document, cancel); }
                    catch { document.Dispose(); throw; }
                }
            }, cancel);
        }

        public int PageAt(double offset)
        {
            int lower = 0;
            int upper = Pages.Length - 1;
            while (lower < upper)
            {
                int middle = (lower + upper + 1) / 2;
                if (Pages[middle].Top <= offset) lower = middle;
                else upper = middle - 1;
            }
            return lower;
        }

        public Task<BitmapSource> RenderAsync(int index, int pixelWidth, CancellationToken cancel)
        {
            return Task.Run(() =>
            {
                lock (PdfNative.Sync)
                {
                    cancel.ThrowIfCancellationRequested();
                    return Render(index, pixelWidth);
                }
            }, cancel);
        }

        internal BitmapSource PrintPage(int index)
        {
            lock (PdfNative.Sync)
            {
                var permissions = PdfNative.FPDF_GetDocPermissions(document);
                if ((permissions & 4) == 0) throw new InvalidOperationException("这份 PDF 的权限不允许打印。");
                var page = Pages[index];
                double dpi = (permissions & 2048) != 0 ? 300 : 150;
                double scale = Math.Min(dpi / 96, 3800 / Math.Max(page.Width, page.Height));
                return Render(index, Math.Max(1, (int)Math.Round(page.Width * scale)));
            }
        }

        BitmapSource Render(int index, int width)
        {
            var shape = Pages[index];
            int height = Math.Max(1, (int)Math.Min(4096, Math.Round(width * shape.Height / shape.Width)));
            IntPtr page = PdfNative.FPDF_LoadPage(document, index);
            if (page == IntPtr.Zero) throw new InvalidDataException("无法读取此 PDF 页面。");
            IntPtr buffer = IntPtr.Zero;
            try
            {
                buffer = PdfNative.FPDFBitmap_Create(width, height, 0);
                if (buffer == IntPtr.Zero) throw new IOException("无法分配 PDF 页面图像。");
                PdfNative.FPDFBitmap_FillRect(buffer, 0, 0, width, height, 0xffffffff);
                PdfNative.FPDF_RenderPageBitmap(buffer, page, 0, 0, width, height, 0, PdfNative.Annotations);
                int stride = PdfNative.FPDFBitmap_GetStride(buffer);
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null,
                    PdfNative.FPDFBitmap_GetBuffer(buffer), stride * height, stride);
                bitmap.Freeze();
                return bitmap;
            }
            finally
            {
                if (buffer != IntPtr.Zero) PdfNative.FPDFBitmap_Destroy(buffer);
                PdfNative.FPDF_ClosePage(page);
            }
        }

        public void Dispose() { document.Dispose(); }
    }

    sealed class PdfHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        readonly FileStream file;
        readonly PdfNative.ReadBlock callback;
        readonly byte[] buffer = new byte[65536];

        public PdfHandle(string path, string password) : base(true)
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            callback = Read;
            try
            {
                if (file.Length > UInt32.MaxValue) throw new InvalidDataException("此 PDF 超过 4 GB。");
                var access = new PdfNative.FileAccess { Length = (uint)file.Length, GetBlock = callback };
                byte[] bytes = password == null ? null : Encoding.UTF8.GetBytes(password + "\0");
                try { SetHandle(PdfNative.FPDF_LoadCustomDocument(ref access, bytes)); }
                finally { if (bytes != null) Array.Clear(bytes, 0, bytes.Length); }
                if (IsInvalid)
                {
                    uint error = PdfNative.FPDF_GetLastError();
                    if (error == PdfNative.PasswordError) throw new PdfPasswordException();
                    throw new InvalidDataException(error == PdfNative.SecurityError
                        ? "此 PDF 使用了无法读取的加密方式。" : "无法读取此 PDF。文件可能已损坏。");
                }
            }
            catch { file.Dispose(); throw; }
        }

        int Read(IntPtr context, uint position, IntPtr destination, uint size)
        {
            try
            {
                file.Position = position;
                long remaining = size;
                while (remaining > 0)
                {
                    int count = file.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                    if (count == 0) return 0;
                    Marshal.Copy(buffer, 0, destination, count);
                    destination = IntPtr.Add(destination, count);
                    remaining -= count;
                }
                return 1;
            }
            catch (IOException) { return 0; }
        }

        protected override bool ReleaseHandle()
        {
            lock (PdfNative.Sync) PdfNative.FPDF_CloseDocument(handle);
            GC.KeepAlive(callback);
            file.Dispose();
            return true;
        }
    }

    static partial class PdfNative
    {
        const string Library = "pdfium.dll";
        public const int Annotations = 1;
        public const uint PasswordError = 4, SecurityError = 5;
        // PDFium requires its native calls to be serialized, including document teardown.
        public static readonly object Sync = new object();

        static PdfNative() { FPDF_InitLibrary(); }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int ReadBlock(IntPtr context, uint position, IntPtr buffer, uint size);

        [StructLayout(LayoutKind.Sequential)]
        public struct FileAccess
        {
            public uint Length;
            public ReadBlock GetBlock;
            public IntPtr Context;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PageSize { public float Width, Height; }

        [DllImport(Library)] static extern void FPDF_InitLibrary();
        [DllImport(Library)] public static extern IntPtr FPDF_LoadCustomDocument(ref FileAccess access, byte[] password);
        [DllImport(Library)] public static extern uint FPDF_GetLastError();
        [DllImport(Library)] public static extern int FPDF_GetPageCount(PdfHandle document);
        [DllImport(Library)] public static extern uint FPDF_GetDocPermissions(PdfHandle document);
        [DllImport(Library)] public static extern int FPDF_GetPageSizeByIndexF(PdfHandle document, int index, out PageSize size);
        [DllImport(Library)] public static extern IntPtr FPDF_LoadPage(PdfHandle document, int index);
        [DllImport(Library)] public static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Library)] public static extern void FPDF_CloseDocument(IntPtr document);
        [DllImport(Library)] public static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);
        [DllImport(Library)] public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
        [DllImport(Library)] public static extern int FPDFBitmap_GetStride(IntPtr bitmap);
        [DllImport(Library)] public static extern void FPDFBitmap_Destroy(IntPtr bitmap);
        [DllImport(Library)] public static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
        [DllImport(Library)] public static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page,
            int left, int top, int width, int height, int rotation, int flags);
    }

    sealed class PdfView : IDisposable
    {
        sealed class Surface
        {
            public readonly Grid Container = new Grid { Background = Brushes.White };
            public readonly Image Image = new Image { Stretch = Stretch.Fill };
            public readonly PdfHighlights Highlights = new PdfHighlights { IsHitTestVisible = false };
            public int PixelWidth;

            public Surface()
            {
                RenderOptions.SetBitmapScalingMode(Image, BitmapScalingMode.HighQuality);
                Container.Children.Add(Image);
                Container.Children.Add(Highlights);
            }
        }

        const double OuterMargin = 20;
        readonly ScrollViewer scroll;
        readonly Canvas canvas;
        readonly PdfBook book;
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        readonly Dictionary<int, Surface> surfaces = new Dictionary<int, Surface>();
        readonly Dictionary<int, List<PdfMatch>> searchMatches = new Dictionary<int, List<PdfMatch>>();
        PdfMatch selectedMatch;
        bool rendering;
        bool disposed;
        int? requestedPage;
        double requestedOffset;

        public event Action<string> PageError;
        public event Action<ScrollChangedEventArgs> ViewportChanged;
        public double Scale { get; private set; }
        public int PageCount { get { return book.Pages.Length; } }
        internal PdfBook PrintSource { get { return book; } }
        public double FitScale
        {
            get
            {
                double width = scroll.ViewportWidth > 0 ? scroll.ViewportWidth : scroll.ActualWidth;
                return Math.Max(.1, Math.Min(3, (width - 2 * OuterMargin) / book.Width));
            }
        }

        public int CurrentPage
        {
            get
            {
                if (requestedPage.HasValue) return requestedPage.Value;
                double visibleBottom = scroll.VerticalOffset + scroll.ViewportHeight;
                double marker = scroll.ScrollableHeight > 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - .5
                    ? visibleBottom : Math.Min(visibleBottom, scroll.VerticalOffset + 32);
                return book.PageAt((marker - OuterMargin) / Scale) + 1;
            }
        }

        public PdfView(PdfBook book, ScrollViewer scroll)
        {
            this.book = book;
            this.scroll = scroll;
            canvas = new Canvas
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(OuterMargin),
                SnapsToDevicePixels = true
            };
            scroll.Content = canvas;
            ApplyScale(FitScale, false);
            scroll.ScrollChanged += OnScrollChanged;
        }

        public void ApplyScale(double scale, bool keepPosition)
        {
            if (Math.Abs(Scale - scale) < .001) return;
            requestedPage = null;
            double position = Scale > 0 ? Math.Max(0, scroll.VerticalOffset - OuterMargin) / Scale : 0;
            double center = Scale > 0 ? (scroll.HorizontalOffset + scroll.ViewportWidth / 2) / Scale : 0;
            bool wasAtTop = scroll.VerticalOffset <= OuterMargin;
            Scale = scale;
            canvas.Width = book.Width * Scale;
            canvas.Height = book.Height * Scale;
            foreach (var item in surfaces) Place(item.Key, item.Value);

            if (keepPosition)
            {
                scroll.ScrollToVerticalOffset(wasAtTop ? 0 : position * Scale + OuterMargin);
                scroll.ScrollToHorizontalOffset(Math.Max(0, center * Scale - scroll.ViewportWidth / 2));
            }
            else
            {
                scroll.ScrollToTop();
                scroll.ScrollToLeftEnd();
            }
            Refresh();
        }

        public void GoToPage(int number)
        {
            int index = Math.Max(0, Math.Min(PageCount - 1, number - 1));
            ScrollToPageOffset(index, index == 0 ? 0 : book.Pages[index].Top * Scale + OuterMargin);
        }

        void ScrollToPageOffset(int index, double offset)
        {
            requestedPage = index + 1;
            requestedOffset = Math.Max(0, Math.Min(scroll.ScrollableHeight, offset));
            scroll.ScrollToVerticalOffset(requestedOffset);
        }

        public Task<PdfSearchResult> FindAsync(string query, IProgress<ScanProgress> progress, CancellationToken cancel)
        {
            return book.FindAsync(query, progress, cancel);
        }

        public void ClearMatches()
        {
            searchMatches.Clear();
            selectedMatch = null;
            foreach (var item in surfaces) UpdateHighlights(item.Key, item.Value);
        }

        public void AddMatches(IEnumerable<PdfMatch> matches)
        {
            foreach (var group in matches.GroupBy(match => match.PageIndex))
            {
                searchMatches[group.Key] = group.ToList();
                Surface surface;
                if (surfaces.TryGetValue(group.Key, out surface)) UpdateHighlights(group.Key, surface);
            }
        }

        public void ShowMatch(PdfMatch match)
        {
            var previous = selectedMatch;
            selectedMatch = match;
            Surface surface;
            if (previous != null && surfaces.TryGetValue(previous.PageIndex, out surface))
                UpdateHighlights(previous.PageIndex, surface);
            if (surfaces.TryGetValue(match.PageIndex, out surface)) UpdateHighlights(match.PageIndex, surface);

            if (match.Rectangles.Length == 0)
            {
                GoToPage(match.PageIndex + 1);
                return;
            }
            var page = book.Pages[match.PageIndex];
            var first = match.Rectangles[0];
            double y = (page.Top + page.Height * first.Y) * Scale + OuterMargin;
            ScrollToPageOffset(match.PageIndex, y - scroll.ViewportHeight * .33);
            if (scroll.ScrollableWidth > 0)
            {
                double x = ((book.Width - page.Width) / 2 + page.Width * (first.X + first.Width / 2)) * Scale + OuterMargin;
                scroll.ScrollToHorizontalOffset(x - scroll.ViewportWidth / 2);
            }
        }

        void UpdateHighlights(int index, Surface surface)
        {
            List<PdfMatch> matches;
            searchMatches.TryGetValue(index, out matches);
            surface.Highlights.Update(matches, selectedMatch);
        }

        void OnScrollChanged(object sender, ScrollChangedEventArgs args)
        {
            if (args.VerticalChange != 0 && Math.Abs(scroll.VerticalOffset - requestedOffset) > 1)
                requestedPage = null;
            if (args.VerticalChange != 0 || args.ViewportHeightChange != 0 || args.ExtentHeightChange != 0)
                Refresh();
            if (ViewportChanged != null) ViewportChanged(args);
        }

        void Place(int index, Surface surface)
        {
            var page = book.Pages[index];
            // Round shared boundaries once so every page starts where its predecessor ends.
            var dpi = VisualTreeHelper.GetDpi(canvas);
            double top = Math.Round(page.Top * Scale * dpi.DpiScaleY) / dpi.DpiScaleY;
            double bottom = Math.Round((page.Top + page.Height) * Scale * dpi.DpiScaleY) / dpi.DpiScaleY;
            surface.Container.Width = page.Width * Scale;
            surface.Container.Height = Math.Max(1 / dpi.DpiScaleY, bottom - top);
            Canvas.SetLeft(surface.Container, (canvas.Width - surface.Container.Width) / 2);
            Canvas.SetTop(surface.Container, top);
        }

        int RenderWidth(int index)
        {
            var page = book.Pages[index];
            double ideal = page.Width * Scale * VisualTreeHelper.GetDpi(canvas).DpiScaleX;
            double limit = Math.Min(3200, Math.Sqrt(4000000 * page.Width / page.Height));
            limit = Math.Min(limit, 4096 * page.Width / page.Height);
            return Math.Max(1, (int)Math.Min(ideal, limit));
        }

        void Refresh()
        {
            if (disposed) return;
            double height = Math.Max(160, scroll.ViewportHeight);
            double offset = scroll.VerticalOffset - OuterMargin;
            int first = book.PageAt((offset - height) / Scale);
            int last = book.PageAt((offset + height * 2) / Scale);
            int visibleFirst = book.PageAt(offset / Scale);
            int visibleLast = book.PageAt((offset + height) / Scale);
            // Bound the bitmap cache even if a document contains very short pages.
            first = Math.Max(first, visibleFirst - 4);
            last = Math.Min(last, visibleLast + 4);

            foreach (int index in surfaces.Keys.Where(index => index < first || index > last).ToArray())
            {
                canvas.Children.Remove(surfaces[index].Container);
                surfaces.Remove(index);
            }
            for (int index = first; index <= last; index++)
            {
                if (surfaces.ContainsKey(index)) continue;
                var surface = new Surface();
                surfaces.Add(index, surface);
                Place(index, surface);
                UpdateHighlights(index, surface);
                canvas.Children.Add(surface.Container);
            }
            if (!rendering) RenderVisibleAsync();
        }

        async void RenderVisibleAsync()
        {
            rendering = true;
            try
            {
                while (!disposed)
                {
                    double top = (scroll.VerticalOffset - OuterMargin) / Scale;
                    double bottom = top + scroll.ViewportHeight / Scale;
                    var next = surfaces
                        .Where(item => item.Value.PixelWidth != RenderWidth(item.Key))
                        .OrderBy(item => Math.Max(0, Math.Max(book.Pages[item.Key].Top - bottom,
                            top - book.Pages[item.Key].Top - book.Pages[item.Key].Height)))
                        .Select(item => (KeyValuePair<int, Surface>?)item)
                        .FirstOrDefault();
                    if (!next.HasValue) return;

                    int index = next.Value.Key;
                    Surface surface = next.Value.Value;
                    int width = RenderWidth(index);
                    surface.PixelWidth = width;
                    try
                    {
                        var bitmap = await book.RenderAsync(index, width, lifetime.Token);
                        if (!disposed) surface.Image.Source = bitmap;
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception)
                    {
                        if (!disposed && surfaces.ContainsKey(index))
                        {
                            surface.Image.Source = null;
                            if (PageError != null) PageError("第 " + (index + 1) + " 页无法显示。");
                        }
                    }
                }
            }
            finally
            {
                rendering = false;
                if (disposed) ReleaseBook();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            scroll.ScrollChanged -= OnScrollChanged;
            lifetime.Cancel();
            if (!rendering) ReleaseBook();
            canvas.Children.Clear();
            surfaces.Clear();
        }

        void ReleaseBook()
        {
            book.Dispose();
            lifetime.Dispose();
        }
    }
}

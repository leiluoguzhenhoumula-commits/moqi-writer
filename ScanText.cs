using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Moqi
{
    // Cache only text and page-relative positions. The source bitmap can be released after each page.
    sealed class ScanText
    {
        struct Word
        {
            public int Start;
            public Rect Bounds;
        }

        readonly List<Word> words = new List<Word>();
        readonly string text;

        public int Length { get { return text.Length; } }
        public int LongestLine { get; private set; }
        public ScanText OriginalSize { get; set; }

        public ScanText(OcrResult result, int width, int height, int orientation)
        {
            var content = new StringBuilder();
            var toPage = Matrix.Identity;
            toPage.RotateAt(result.TextAngle ?? 0, width / 2.0, height / 2.0);
            toPage.Scale(1.0 / width, 1.0 / height);
            toPage.RotateAt(-orientation, .5, .5);
            foreach (var line in result.Lines)
            {
                int start = content.Length;
                foreach (var word in line.Words)
                {
                    string value = Compact(word.Text);
                    if (value.Length == 0) continue;
                    var box = word.BoundingRect;
                    var bounds = new Rect(box.X, box.Y, box.Width, box.Height);
                    bounds.Transform(toPage);
                    bounds.Intersect(new Rect(0, 0, 1, 1));
                    words.Add(new Word { Start = content.Length, Bounds = bounds });
                    content.Append(value);
                }
                LongestLine = Math.Max(LongestLine, content.Length - start);
            }
            text = content.ToString();
        }

        static string Compact(string value)
        {
            // The Windows Chinese recognizer inserts spaces between individual characters.
            return String.Concat(value.Normalize(NormalizationForm.FormKC).Where(ch => !Char.IsWhiteSpace(ch)));
        }

        public IEnumerable<PdfMatch> Find(int page, string query)
        {
            string term = Compact(query);
            if (term.Length == 0) yield break;
            int offset = 0, index = 0;
            bool found = false;
            while ((offset = text.IndexOf(term, offset, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                found = true;
                while (index + 1 < words.Count && words[index + 1].Start <= offset) index++;
                offset += term.Length;
                var boxes = new List<Rect>();
                for (int i = index; i < words.Count && words[i].Start < offset; i++)
                {
                    Rect box = words[i].Bounds;
                    if (!box.IsEmpty) boxes.Add(box);
                }
                yield return new PdfMatch(page, boxes.ToArray());
            }
            if (!found && OriginalSize != null)
                foreach (var match in OriginalSize.Find(page, query)) yield return match;
        }
    }

    sealed class ScanRecognizer
    {
        readonly OcrEngine engine;

        public ScanRecognizer()
        {
            var preferred = OcrEngine.TryCreateFromUserProfileLanguages();
            var languages = OcrEngine.AvailableRecognizerLanguages;
            var chinese = languages.FirstOrDefault(language => language.LanguageTag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase));
            if (preferred != null && preferred.RecognizerLanguage.LanguageTag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
                engine = preferred;
            else if (chinese != null)
                engine = OcrEngine.TryCreateFromLanguage(chinese);
            else
                engine = preferred ?? (languages.Count == 0 ? null : OcrEngine.TryCreateFromLanguage(languages[0]));
            if (engine == null) throw new NotSupportedException("未安装 Windows OCR 语言包。");
        }

        public int PixelWidth(double width, double height)
        {
            // Aim for 180 dpi on office pages and cap scratch memory for large-format scans.
            double limit = Math.Min(3000, OcrEngine.MaxImageDimension);
            double longest = Math.Max(width, height);
            double scale = Math.Min(limit / longest, Math.Sqrt(5000000 / (width * height)));
            double desired = Math.Max(180.0 / 96, 1600 / longest);
            return Math.Max(1, (int)Math.Round(width * Math.Min(scale, desired)));
        }

        public async Task<ScanText> ReadAsync(BitmapSource image)
        {
            var best = await RecognizeAsync(image, 0).ConfigureAwait(false);
            // Sideways sheets often yield isolated glyphs. Try upright text before accepting that result.
            if (image.PixelWidth > image.PixelHeight && best.LongestLine < 5)
            {
                foreach (int orientation in new[] { 270, 90 })
                {
                    var upright = new TransformedBitmap(image, new RotateTransform(orientation));
                    var candidate = await RecognizeAsync(upright, orientation).ConfigureAwait(false);
                    if (candidate.LongestLine > best.LongestLine && candidate.Length > best.Length)
                        best = candidate;
                    if (best.LongestLine >= 8) break;
                }
            }
            return best;
        }

        async Task<ScanText> RecognizeAsync(BitmapSource image, int orientation)
        {
            using (var bitmap = Grayscale(image))
            {
                var completion = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var operation = engine.RecognizeAsync(bitmap);
                operation.Completed = (finished, status) =>
                {
                    try { completion.TrySetResult(finished.GetResults()); }
                    catch (Exception error) { completion.TrySetException(error); }
                };
                var result = await completion.Task.ConfigureAwait(false);
                return new ScanText(result, bitmap.PixelWidth, bitmap.PixelHeight, orientation);
            }
        }

        static SoftwareBitmap Grayscale(BitmapSource image)
        {
            var gray = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            var pixels = new byte[gray.PixelWidth * gray.PixelHeight];
            gray.CopyPixels(pixels, gray.PixelWidth, 0);
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Gray8,
                    gray.PixelWidth, gray.PixelHeight);
            }
        }
    }
}

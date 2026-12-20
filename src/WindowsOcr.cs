using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace SkydiveVoice
{
    internal sealed class WindowsOcr : ITextRecognizer
    {
        private readonly OcrEngine engine;

        public WindowsOcr(string language)
        {
            var installed = OcrEngine.AvailableRecognizerLanguages;
            var selected = String.IsNullOrWhiteSpace(language)
                ? installed.FirstOrDefault(l => l.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
                    ?? installed.FirstOrDefault(l => l.LanguageTag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
                    ?? installed.FirstOrDefault()
                : installed.FirstOrDefault(l => l.LanguageTag.Equals(language.Trim(), StringComparison.OrdinalIgnoreCase));
            if (selected == null)
                throw new InvalidOperationException(installed.Count == 0
                    ? "本机没有可用的 Windows OCR 语言。"
                    : "找不到 OCR 语言“" + language + "”。" + Describe());

            engine = OcrEngine.TryCreateFromLanguage(selected);
            if (engine == null)
                throw new InvalidOperationException("无法启动 Windows OCR，语言为 " + selected.LanguageTag + "。");
        }

        public static string Describe()
        {
            var tags = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToArray();
            return "本机 OCR 语言  " + (tags.Length == 0 ? "未找到" : String.Join("、", tags));
        }

        // One call at a time on a background thread. The caller owns the original frame.
        public string Read(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image");
            int edge = Math.Max(image.Width, image.Height);
            if (edge > OcrEngine.MaxImageDimension)
                throw new ArgumentException("选区过大，请将宽和高缩小到 " + OcrEngine.MaxImageDimension + " 像素以内。");

            // Enlarge small desktop glyphs without quadrupling the cost of large frames.
            if (edge > OcrEngine.MaxImageDimension / 2 || image.Width * image.Height > 400000)
                return Recognize(image);
            using (var larger = new Bitmap(image.Width * 2, image.Height * 2))
            {
                using (var g = Graphics.FromImage(larger))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image, 0, 0, larger.Width, larger.Height);
                }
                return Recognize(larger);
            }
        }

        private string Recognize(Bitmap image)
        {
            using (var frame = ToSoftwareBitmap(image))
            {
                // Wait for WinRT completion on this worker, keeping the frame alive.
                var operation = engine.RecognizeAsync(frame);
                var finished = new TaskCompletionSource<bool>();
                operation.Completed = (op, status) => finished.TrySetResult(true);
                finished.Task.Wait();
                try
                {
                    var result = operation.GetResults();
                    return String.Join(Environment.NewLine, result.Lines.Select(l => JoinWords(l.Text))).Trim();
                }
                finally { operation.Close(); }
            }
        }

        // Windows often returns a space between each Chinese character.
        private static string JoinWords(string line)
        {
            const string cjk = @"[\u3400-\u9fff\u3000-\u303f，。！？：；（）“”‘’]";
            return Regex.Replace(line.Trim(), @"(?<=" + cjk + @")\s+|\s+(?=" + cjk + ")", "");
        }

        private static SoftwareBitmap ToSoftwareBitmap(Bitmap image)
        {
            int width = image.Width, height = image.Height;
            int row = width * 4;
            var pixels = new byte[row * height];
            var data = image.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride == row)
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                else
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * row, row);
            }
            finally { image.UnlockBits(data); }

            using (var writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),
                    BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
            }
        }
    }
}

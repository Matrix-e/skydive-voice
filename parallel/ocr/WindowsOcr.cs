using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace SkydiveVoice
{
    // ScreenReader supplies one selected frame at a time on a worker thread.
    internal sealed class WindowsOcr : ITextRecognizer
    {
        // A 2x enlargement must fit into two million output pixels.
        private const int MaxPixelsToEnlarge = 500000;
        private readonly OcrEngine engine;

        public WindowsOcr(string language)
        {
            var installed = Languages();
            string tag = SelectLanguage(installed, language);
            if (tag == null)
                throw new InvalidOperationException(installed.Length == 0
                    ? "本机没有可用的 Windows OCR 语言。"
                    : "指定的 OCR 语言未安装。可用语言为 " + String.Join("、", installed) + "。");

            string error = "无法启动 Windows OCR，语言为 " + tag + "。";
            try
            {
                engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(tag));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(error, ex);
            }
            if (engine == null) throw new InvalidOperationException(error);
        }

        private static string[] Languages()
        {
            try
            {
                return OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToArray();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法查询本机 Windows OCR 语言。", ex);
            }
        }

        public static string Describe()
        {
            string[] tags = Languages();
            return "本机 OCR 语言  " + (tags.Length == 0 ? "未找到" : String.Join("、", tags));
        }

        internal static string SelectLanguage(string[] installed, string language)
        {
            const StringComparison match = StringComparison.OrdinalIgnoreCase;
            if (!String.IsNullOrWhiteSpace(language))
            {
                string requested = language.Trim();
                return installed.FirstOrDefault(t => t.Equals(requested, match));
            }

            return installed.FirstOrDefault(t => t.StartsWith("zh-Hans", match) ||
                    t.Equals("zh-CN", match) || t.Equals("zh-SG", match))
                ?? installed.FirstOrDefault(t => t.StartsWith("zh-", match) || t.Equals("zh", match))
                ?? installed.FirstOrDefault();
        }

        public string Read(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image", "请提供选区位图。");
            Size size;
            try { size = image.Size; }
            catch (ArgumentException ex) { throw new ArgumentException("选区位图无效或已释放。", "image", ex); }
            int edge = Math.Max(size.Width, size.Height);
            int limit = (int)OcrEngine.MaxImageDimension;
            if (edge > limit)
                throw new ArgumentException("选区宽和高不能超过 " + limit + " 像素。", "image");

            try
            {
                bool enlarge = edge <= limit / 2 && (long)size.Width * size.Height <= MaxPixelsToEnlarge;
                using (var frame = enlarge ? EnlargedFrame(image) : GrayFrame(image))
                    return frame == null ? String.Empty : Recognize(frame);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Windows OCR 无法识别选区，请检查图像或缩小选区。", ex);
            }
        }

        private string Recognize(SoftwareBitmap frame)
        {
            var operation = engine.RecognizeAsync(frame);
            try
            {
                // No AsTask reference in the host. Keep frame alive until WinRT finishes.
                var done = new TaskCompletionSource<bool>();
                operation.Completed = (op, status) => done.TrySetResult(true);
                done.Task.Wait();
                var lines = operation.GetResults().Lines.Select(l => NormalizeLine(l.Text));
                return String.Join(Environment.NewLine, lines.Where(l => l.Length != 0));
            }
            finally { operation.Close(); }
        }

        private static SoftwareBitmap EnlargedFrame(Bitmap source)
        {
            using (var scaled = new Bitmap(source.Width * 2, source.Height * 2, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(scaled))
                using (var attributes = new ImageAttributes())
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(source, new Rectangle(Point.Empty, scaled.Size),
                        0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
                }
                return GrayFrame(scaled);
            }
        }

        // Gray8 keeps just one byte per pixel in the buffers passed to WinRT.
        private static SoftwareBitmap GrayFrame(Bitmap image)
        {
            int width = image.Width, height = image.Height;
            byte[] gray = new byte[checked(width * height)];
            byte[] row = new byte[width * 4];
            bool rgb = image.PixelFormat == PixelFormat.Format32bppRgb;
            int dark = 0;
            var bits = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly,
                rgb ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0, i = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                    for (int x = 0; x < row.Length; x += 4)
                    {
                        // GDI stores B, G, R and either padding or alpha. Composite ARGB on white.
                        int value = (29 * row[x] + 150 * row[x + 1] + 77 * row[x + 2] + 128) >> 8;
                        if (!rgb && row[x + 3] != 255)
                            value = 255 - (255 - value) * row[x + 3] / 255;
                        gray[i++] = (byte)value;
                        if (value < 128) dark++;
                    }
                }
            }
            finally { image.UnlockBits(bits); }

            // A uniform frame contains no text. Invert light-on-dark subtitles.
            int index = 1;
            while (index < gray.Length && gray[index] == gray[0]) index++;
            if (index == gray.Length) return null;
            if (dark > gray.Length / 2)
                for (int i = 0; i < gray.Length; i++) gray[i] = (byte)(255 - gray[i]);

            using (var writer = new DataWriter())
            {
                writer.WriteBytes(gray);
                height += AppendBottomMargin(writer, gray, width, height);
                return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),
                    BitmapPixelFormat.Gray8, width, height, BitmapAlphaMode.Ignore);
            }
        }

        // Windows OCR can miss the last line in tight crops. Extend only the
        // background below it, using no pixels from outside the supplied frame.
        private static int AppendBottomMargin(DataWriter writer, byte[] gray, int width, int height)
        {
            int target = Math.Min(64, height);
            byte background = gray[gray.Length - 1];
            if (background <= 128) return 0;
            int count = 0;
            while (count < target * width && gray[gray.Length - 1 - count] == background)
                count++;
            int extra = target - count / width;
            if (extra == 0 || height + extra > OcrEngine.MaxImageDimension) return 0;

            var margin = new byte[extra * width];
            for (int i = 0; i < margin.Length; i++) margin[i] = background;
            writer.WriteBytes(margin);
            return extra;
        }

        // Windows often separates individual Han characters with spaces.
        internal static string NormalizeLine(string line)
        {
            var text = new StringBuilder(line.Length);
            bool space = false;
            foreach (char c in line)
            {
                if (Char.IsWhiteSpace(c))
                {
                    space = true;
                    continue;
                }
                if (space && KeepSpace(text, c)) text.Append(' ');
                text.Append(c);
                space = false;
            }
            return text.ToString();
        }

        private static bool KeepSpace(StringBuilder text, char next)
        {
            if (text.Length == 0) return false;
            char last = text[text.Length - 1];
            if (IsChinese(last) || IsChinese(next) || ",.!?:;)]".IndexOf(next) >= 0) return false;
            if (last == '(' || last == '[') return false;
            // Keep a decimal point even when the engine separates numeric tokens.
            return last != '.' || text.Length < 2 || !Char.IsDigit(text[text.Length - 2]) || !Char.IsDigit(next);
        }

        private static bool IsChinese(char c)
        {
            return (c >= '\u3400' && c <= '\u9fff') || (c >= '\uf900' && c <= '\ufaff') ||
                (c >= '\u3001' && c <= '\u303f') || "，。．？！：；（）“”‘’…".IndexOf(c) >= 0;
        }
    }
}

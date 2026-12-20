using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Media.Ocr;

namespace SkydiveVoice
{
    internal static class OcrTests
    {
        private const PixelFormat Rgb = PixelFormat.Format32bppRgb;
        private const PixelFormat Argb = PixelFormat.Format32bppArgb;
        private static int checks;

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                CheckRules();
                if (args.Length == 0) CheckEngine();
                else if (args.Length != 1 || args[0] != "--core")
                    throw new ArgumentException("Usage: test.cmd [--core]");
                Console.WriteLine("PASS  {0} checks", checks);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        private static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("Failed: " + name);
            checks++;
        }

        private static void Expect<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Expected " + typeof(T).Name + " for " + name);
        }

        private static void CheckRules()
        {
            string[] tags = { "en-US", "zh-Hant-TW", "zh-Hans-CN" };
            Check(WindowsOcr.SelectLanguage(tags, null) == "zh-Hans-CN", "prefer simplified Chinese");
            Check(WindowsOcr.SelectLanguage(tags.Take(2).ToArray(), " ") == "zh-Hant-TW", "other Chinese");
            Check(WindowsOcr.SelectLanguage(new[] { "zh-Hant-TW", "zh-CN" }, "") == "zh-CN", "short region tag");
            Check(WindowsOcr.SelectLanguage(new[] { "en-US", "de-DE" }, "") == "en-US", "first installed");
            Check(WindowsOcr.SelectLanguage(tags, " ZH-hant-TW ") == "zh-Hant-TW", "explicit tag");
            Check(WindowsOcr.SelectLanguage(tags, "zh") == null, "no partial match");
            Check(WindowsOcr.SelectLanguage(new string[0], "") == null, "no pack");

            Check(WindowsOcr.NormalizeLine(" \t你 好 ， 世 界 ！ ") == "你好，世界！", "punctuation");
            Check(WindowsOcr.NormalizeLine("  Hello   world ! ") == "Hello world!", "English words");
            Check(WindowsOcr.NormalizeLine("测 试 1.25 米 ， Open File 。") == "测试1.25米，Open File。", "mixed");
            Check(WindowsOcr.NormalizeLine("共 1 . 25 米 和 2 ． 35 米") == "共1.25米和2．35米", "decimals");
            Check(WindowsOcr.NormalizeLine("Open ( File Name )") == "Open (File Name)", "parentheses");
            Check(WindowsOcr.NormalizeLine("繁 體 「 測 試 」") == "繁體「測試」", "traditional Chinese");
            Check(WindowsOcr.NormalizeLine("\t 　") == "", "whitespace");
        }

        private static void CheckEngine()
        {
            string info = WindowsOcr.Describe();
            Console.WriteLine(info);
            string[] installed = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToArray();
            Check(installed.Length > 0 && installed.All(info.Contains), "installed tags");
            Expect<InvalidOperationException>(() => new WindowsOcr("missing-test-language"), "unknown tag");
            string tag = WindowsOcr.SelectLanguage(installed, "");
            Check(tag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) || tag == "zh-CN",
                "full test needs simplified Chinese OCR");
            ITextRecognizer ocr = new WindowsOcr("");
            Expect<ArgumentNullException>(() => ocr.Read(null), "missing frame");
            var disposed = new Bitmap(16, 16, Rgb);
            disposed.Dispose();
            Expect<ArgumentException>(() => Read(ocr, disposed), "disposed frame");
            using (var wide = new Bitmap((int)OcrEngine.MaxImageDimension + 1, 2, Rgb))
                Expect<ArgumentException>(() => Read(ocr, wide), "oversize");

            using (var blank = new Bitmap(400, 100, Rgb))
            {
                Check(Read(ocr, blank) == "", "black");
                using (var g = Graphics.FromImage(blank)) g.Clear(Color.White);
                Check(Read(ocr, blank) == "", "white");
            }
            using (var transparent = new Bitmap(1024, 512, Argb))
                Check(Read(ocr, transparent) == "", "transparent");

            const string first = "第一站是公园。";
            const string second = "第二站是书店。";
            using (var sample = Render(Rgb, 32, false, 620, 160, first, second))
            {
                string text = Read(ocr, sample);
                Check(text == first + Environment.NewLine + second, "two lines in reading order");
                Check(Read(ocr, sample) == text, "repeated frame");
                sample.SetPixel(0, 0, Color.Red);
                Check(sample.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(), "bitmap still usable");
            }
            var explicitOcr = new WindowsOcr(" " + tag.ToLowerInvariant() + " ");
            const string sentence = "欢迎使用本地语音。";
            using (var sample = Render(Argb, 14, false, 340, 64, sentence))
                Check(Read(explicitOcr, sample) == sentence, "14px ARGB");
            using (var sample = Render(Argb, 16, false, 340, 64, "今天的天气很好！"))
                Check(Read(explicitOcr, sample) == "今天的天气很好！", "16px ARGB");
            using (var sample = Render(Rgb, 22, true, 460, 96, sentence))
                Check(Read(ocr, sample) == sentence, "dark RGB");
            using (var sample = Render(Argb, 34, false, 1024, 512, sentence, first))
                Check(Read(ocr, sample) == sentence + Environment.NewLine + first, "unscaled ARGB");
            using (var sample = Render(Rgb, 34, false, 1024, 512, sentence, first))
                Check(Read(ocr, sample) == sentence + Environment.NewLine + first, "unscaled RGB");

            // Only the synthetic crop is passed to the recognizer.
            using (var source = Render(Rgb, 32, false, 620, 260, "框外文字", first, second))
            {
                for (int height = 116; height <= 196; height += 4)
                using (var crop = source.Clone(new Rectangle(0, 64, 620, height), Rgb))
                    Check(Read(ocr, crop) == first + Environment.NewLine + second, "crop height " + height);
            }
            MeasureSamples(ocr);
        }

        // Report exact-line matches separately from the regression assertions.
        // Keep difficult glyphs and count punctuation errors as misses too.
        private static void MeasureSamples(ITextRecognizer ocr)
        {
            string[] sentences = { "欢迎使用本地语音。", "你好，欢迎使用屏幕朗读。", "明天上午九点出发。",
                "今天的天气很好！", "第一站是公园。", "第二站是书店。", "第三站是博物馆。", "请从东门进入。" };
            int[] sizes = { 14, 15, 16, 17, 18, 20, 22, 24, 28, 32 };
            int total = 0, samples = 0;
            foreach (int size in sizes)
            foreach (bool dark in new[] { false, true })
            {
                int matches = 0;
                foreach (string sentence in sentences)
                using (var sample = Render(Argb, size, dark, Math.Max(340, size * 14), 64, sentence))
                    if (Read(ocr, sample) == sentence) matches++;
                Console.WriteLine("{0}px {1}  {2}/{3} exact", size, dark ? "dark " : "light", matches, sentences.Length);
                total += matches;
                samples += sentences.Length;
            }
            Console.WriteLine("MEASURE  {0}/{1} exact lines", total, samples);
        }

        private static string Read(ITextRecognizer ocr, Bitmap frame)
        {
            return Task.Run(() => ocr.Read(frame)).GetAwaiter().GetResult();
        }

        private static Bitmap Render(PixelFormat format, int pixels, bool dark, int width, int height,
            params string[] lines)
        {
            var frame = new Bitmap(width, height, format);
            using (var g = Graphics.FromImage(frame))
            using (var font = new Font("Microsoft YaHei", pixels, GraphicsUnit.Pixel))
            {
                g.Clear(dark ? Color.FromArgb(30, 30, 30) : Color.White);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (int i = 0; i < lines.Length; i++)
                    g.DrawString(lines[i], font, dark ? Brushes.WhiteSmoke : Brushes.Black, 14, 12 + i * pixels * 2);
            }
            return frame;
        }
    }
}

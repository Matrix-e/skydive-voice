using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal static class Benchmark
    {
        // Same sentences, dimensions and styles as tests/CaptionTests.cs.
        private static readonly string[] Samples = {
            "语音测试：你好，今天开始验收", "明天上午九点出发。", "今天的天气很好！",
            "正在整理，请稍等。", "第一站是公园。", "选择窗口后按下回车键",
            "欢迎使用本地语音。", "已经打开设置页面。", "文件已保存，可以继续。",
            "请从东门进入。", "现在能听清楚吗？", "已经完成全部任务。"
        };
        private const string DefaultFont = "Microsoft YaHei UI";
        private static readonly int[] Sizes = { 12, 13, 14, 15, 16, 17, 18, 20 };
        private static readonly string[] Fonts = { "SimSun", "SimHei", "DengXian" };
        private static readonly bool[] Backgrounds = { false, true };
        private static bool detail;
        private static readonly FixedResult raw = new FixedResult();
        private static readonly ITextRecognizer before = new BaselineSmallTextOcr(raw);
        private static readonly ITextRecognizer after = new SmallTextOcr(raw);
        private static WindowsOcr engine;

        private sealed class FixedResult : ITextRecognizer
        {
            public string Value;
            public string Read(Bitmap image) { return Value; }
        }

        private static Bitmap Render(string text, string family, int size, bool dark, int style, bool white)
        {
            var image = new Bitmap(white ? 338 : 331, white ? 72 : 73, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(image))
            using (var font = new Font(family, size, style == 2 ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            {
                if (!font.FontFamily.GetName(1033).Equals(family, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Missing font " + family);
                var bg = white ? Color.White : dark ? Color.FromArgb(38, 39, 42) : Color.FromArgb(247, 248, 251);
                var fg = white ? Color.Black : dark ? Color.FromArgb(241, 242, 246) : Color.FromArgb(31, 32, 35);
                g.Clear(bg);
                if (style == 2)
                {
                    g.Clear(dark ? Color.LightGray : Color.Gray);
                    using (var brush = new SolidBrush(bg)) g.FillRectangle(brush, 5, 10, 321, 53);
                }
                string[] lines = text.Split('\n');
                int y = (image.Height - (int)font.GetHeight(g) - (lines.Length - 1) * 25) / 2;
                foreach (string line in lines)
                {
                    if (style == 0 || style == 3 || style == 4)
                    {
                        g.TextRenderingHint = style == 0 ? TextRenderingHint.AntiAliasGridFit :
                            style == 4 ? TextRenderingHint.ClearTypeGridFit : TextRenderingHint.AntiAlias;
                        using (var brush = new SolidBrush(fg)) g.DrawString(line, font, brush, 18, y);
                    }
                    else TextRenderer.DrawText(g, line, font, new Point(18, y), fg, bg,
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    y += 25;
                }
            }
            return image;
        }

        private sealed class Stats
        {
            public int Count, Raw, Old, New, Losses, RawLosses, Split, OldFixed, Fixed, FirstOld, FirstNew, FirstCount;
            public long OldTicks, NewTicks;
            public void Show(string label)
            {
                double ms = 1000.0 / Stopwatch.Frequency / Count;
                Console.WriteLine("{0} n={1} raw={2} base={3} next={4} losses={5} first={6}->{7}/{8} " +
                    "split={9}->{10}/{11} raw-losses={12} ms={13:F2}->{14:F2}",
                    label, Count, Raw, Old, New, Losses, FirstOld, FirstNew,
                    FirstCount, OldFixed, Fixed, Split, RawLosses, OldTicks * ms, NewTicks * ms);
                Check(Losses == 0 && RawLosses == 0, label + " changed a correct line");
                Check(Fixed >= OldFixed && New >= Old, label + " accuracy");
            }

            public void Compare(string family, int[] sizes, int[] styles, string[] sentences, bool white)
            {
                foreach (int size in sizes)
                foreach (int style in styles)
                foreach (bool dark in white ? new[] { false } : Backgrounds)
                foreach (string text in sentences)
                using (var image = Render(text, family, size, dark, style, white))
                {
                    raw.Value = engine.Read(image);
                    long start = Stopwatch.GetTimestamp();
                    string prior = before.Read(image);
                    long between = Stopwatch.GetTimestamp();
                    string revised = after.Read(image);
                    long end = Stopwatch.GetTimestamp();
                    OldTicks += between - start;
                    NewTicks += end - between;
                    Count++;
                    if (text == raw.Value) Raw++;
                    if (text == prior) Old++;
                    if (text == revised) New++;
                    if (text == prior && text != revised) Losses++;
                    if (text == raw.Value && text != revised) RawLosses++;
                    if (text == Samples[0])
                    {
                        FirstCount++;
                        if (text == prior) FirstOld++;
                        if (text == revised) FirstNew++;
                    }
                    string flat = raw.Value.Replace(" ", "");
                    if (text.Contains("你好") && (flat.Contains("亻尔") || flat.Contains("イ尔") || flat.Contains("ｲ尔")))
                    {
                        Split++;
                        if (prior.Contains("你好")) OldFixed++;
                        if (revised.Contains("你好")) Fixed++;
                    }
                    if ((detail && (prior != text || raw.Value != text && text.Contains("你好"))) ||
                        (prior == text && revised != text))
                        Console.WriteLine("{0} {1} {2} {3}  {4} | {5} | {6} | {7}", family, size, style,
                            dark ? "D" : "L", text, raw.Value, prior, revised);
                }
            }
        }

        private static int passed;
        private static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("Failed: " + label);
            passed++;
        }

        // Inject OCR errors independently of whichever version of Windows OCR is installed.
        private static void CheckGuardrails()
        {
            int old = 0, next = 0, total = 0;
            foreach (int size in new[] { 14, 17 })
            foreach (bool dark in Backgrounds)
            foreach (string text in new[] { Samples[0], "你好", "你好，欢迎使用屏幕朗读。" })
            using (var image = Render(text, DefaultFont, size, dark, 0, false))
            {
                foreach (string parts in new[] { "亻尔", "亻 尔", "亻爾", "イ 尔", "イ尔", "ｲ尔" })
                {
                    raw.Value = text.Replace("你", parts);
                    if (before.Read(image) == text) old++;
                    if (after.Read(image) == text) next++;
                    else Console.WriteLine("split miss {0}px {1} {2} {3}", size, dark, text, parts);
                    total++;
                }
            }
            Console.WriteLine("injected {0}->{1}/{2}", old, next, total);
            Check(next == total, "injected splits");
            foreach (string text in new[] { "语音", "欢迎使用本地语音。" })
            using (var image = Render(text, DefaultFont, 16, false, 0, false))
            {
                raw.Value = text.Replace("语", "讠吾");
                Check(after.Read(image) == text, "different radical");
            }

            // One identical OCR response, two different images from the host tests.
            raw.Value = "语音测试子，今天开始验收";
            foreach (string text in new[] { Samples[0], "语音测试：下午，今天开始验收" })
            using (var image = Render(text, DefaultFont, 14, false, 0, false))
                Check(after.Read(image) == text, "pixels determine answer");

            using (var image = Render(Samples[0], DefaultFont, 14, false, 0, false))
            {
                foreach (string text in new[] { "项目 A17 版本 1.5", "Open File", "1.25", "イ", "ｲ",
                    Samples[0].Replace("你", "イイ"), Samples[0].Replace("你", "ｲｲ"), "" })
                {
                    raw.Value = text;
                    Check(after.Read(image) == text, "preserve mixed text");
                }
                raw.Value = Samples[0];
                Check(after.Read(image) == Samples[0], "already correct");
                image.SetPixel(0, 0, Color.Red);
                Check(image.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(), "caller owns image");
            }
            foreach (string text in new[] { "イ尔好", "ｲ尔好", Samples[0].Replace("你", "イ尔") })
            using (var image = Render(text, DefaultFont, 16, false, 0, false))
            {
                raw.Value = text;
                Check(after.Read(image) == text, "separate kana cells");
            }
            using (var image = Render("下午", DefaultFont, 16, false, 0, false))
            {
                raw.Value = "イ 尔好";
                Check(after.Read(image) == raw.Value, "no corroborating anchor");
            }
            using (var image = Render(Samples[0] + "\n第二站是书店。", DefaultFont, 14, true, 0, false))
            {
                raw.Value = Samples[0].Replace("你", "ｲ尔") + "\r\n第二站是书店。";
                Check(after.Read(image) == Samples[0] + "\r\n第二站是书店。", "line breaks");
            }
            using (var blank = new Bitmap(331, 73))
            {
                raw.Value = "";
                Check(after.Read(blank) == "", "blank");
                raw.Value = "亻尔好";
                Check(after.Read(blank) == raw.Value, "no pixels no rewrite");
            }
            using (var image = Render("你好", DefaultFont, 17, false, 1, true))
            using (var argb = image.Clone(new Rectangle(Point.Empty, image.Size), PixelFormat.Format32bppArgb))
            {
                raw.Value = "亻尔好";
                Check(after.Read(argb) == "你好", "ARGB input");
            }
            using (var image = new Bitmap(1801, 30))
            {
                raw.Value = "亻尔好";
                Check(after.Read(image) == raw.Value, "large frame bypass");
            }
            Console.WriteLine("PASS {0} checks", passed);
        }

        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try { return Run(args); }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }

        private static int Run(string[] args)
        {
            string suite = args[0];
            detail = Boolean.Parse(args[1]);
            if (suite == "checks" || suite == "all") CheckGuardrails();
            if (suite == "checks") return 0;
            engine = new WindowsOcr("zh-Hans-CN");
            if (suite == "captions" || suite == "all")
            {
                var captures = new Stats();
                captures.Compare(DefaultFont, Sizes, new[] { 0, 1, 2, 3 }, Samples, false);
                captures.Show("captions");
            }
            if (suite == "fonts" || suite == "all")
            foreach (string family in Fonts)
            {
                var fonts = new Stats();
                fonts.Compare(family, new[] { 12, 14, 16, 18, 20 }, new[] { 0, 1 }, Samples, false);
                fonts.Show(family);
            }
            if (suite == "report" || suite == "all")
            foreach (string family in new[] { DefaultFont }.Concat(Fonts))
            {
                var report = new Stats();
                report.Compare(family, Enumerable.Range(12, 11).ToArray(), new[] { 0, 1, 3, 4 },
                    new[] { Samples[0], "你好，欢迎使用屏幕朗读。", "你好" }, true);
                report.Show("white " + family);
            }
            return 0;
        }
    }
}

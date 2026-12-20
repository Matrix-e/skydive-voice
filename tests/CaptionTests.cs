using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal static class CaptionTests
    {
        internal static string Reference { get { return Samples[0]; } }
        private static readonly string[] Samples =
        {
            "语音测试：你好，今天开始验收", "明天上午九点出发。", "今天的天气很好！",
            "正在整理，请稍等。", "第一站是公园。", "选择窗口后按下回车键",
            "欢迎使用本地语音。", "已经打开设置页面。", "文件已保存，可以继续。",
            "请从东门进入。", "现在能听清楚吗？", "已经完成全部任务。"
        };

        private sealed class FixedResult : ITextRecognizer
        {
            public string Value;
            public ITextRecognizer Engine;
            public Bitmap Sample;
            public string Read(Bitmap image)
            {
                return Engine == null || image == Sample ? Value : Engine.Read(image);
            }
        }

        private static Bitmap Render(string text, int size, bool dark, int style)
        {
            var image = new Bitmap(331, 73, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(image))
            using (var font = new Font("Microsoft YaHei UI", size, style == 2 ? FontStyle.Bold : FontStyle.Regular,
                GraphicsUnit.Pixel))
            {
                var bg = dark ? Color.FromArgb(38, 39, 42) : Color.FromArgb(247, 248, 251);
                var fg = dark ? Color.FromArgb(241, 242, 246) : Color.FromArgb(31, 32, 35);
                g.Clear(bg);
                if (style == 2)
                {
                    g.Clear(dark ? Color.LightGray : Color.Gray);
                    using (var brush = new SolidBrush(bg)) g.FillRectangle(brush, 5, 10, 321, 53);
                }
                var lines = text.Split('\n');
                int y = (73 - (int)font.GetHeight(g) - (lines.Length - 1) * 25) / 2;
                foreach (string line in lines)
                {
                    if (style == 0 || style == 3)
                    {
                        g.TextRenderingHint = style == 0 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.AntiAlias;
                        using (var brush = new SolidBrush(fg)) g.DrawString(line, font, brush, 18, y);
                    }
                    else TextRenderer.DrawText(g, line, font, new Point(18, y), fg, bg,
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    y += 25;
                }
            }
            return image;
        }

        // Feed the very same Windows OCR result to the verifier for the paired comparison.
        public static void Compare()
        {
            var engine = new WindowsOcr("");
            var raw = new FixedResult { Engine = engine };
            var verifier = new CaptionOcr(raw);
            int total = 0, before = 0, after = 0, losses = 0, first = 0, improved = 0;
            foreach (int size in new[] { 12, 13, 14, 15, 16, 17, 18, 20 })
            {
                int n = 0, a = 0, b = 0;
                foreach (int style in new[] { 0, 1, 2, 3 })
                foreach (bool dark in new[] { false, true })
                foreach (string text in Samples)
                using (Bitmap image = Render(text, size, dark, style))
                {
                    raw.Value = engine.Read(image);
                    raw.Sample = image;
                    string verified = verifier.Read(image);
                    n++;
                    if (raw.Value == text) a++;
                    if (verified == text) b++;
                    if (text == Samples[0])
                    {
                        if (raw.Value == text) first++;
                        if (verified == text) improved++;
                    }
                    if (raw.Value == text && verified != text)
                    {
                        losses++;
                        Console.WriteLine("REGRESSION  {0}px style {1} dark {2}  {3} -> {4}", size, style, dark, text, verified);
                    }
                }
                Console.WriteLine("331x73  {0}px  {1} -> {2} of {3} exact lines", size, a, b, n);
                before += a;
                after += b;
                total += n;
            }
            Console.WriteLine("ALL  {0} -> {1} of {2}   correct-to-incorrect {3}", before, after, total, losses);
            Console.WriteLine("REPORT  {0} -> {1} of {2}", first, improved, total / Samples.Length);
            Tests.Check(after > before && improved >= first && losses == 0, "small-text regression");
        }

        public static void Scenarios()
        {
            var reader = new CaptionOcr("");
            var simulated = new FixedResult { Value = "语音测试子，今天开始验收" };
            var verifier = new SmallTextOcr(simulated);
            foreach (bool dark in new[] { false, true })
            using (var frame = Render(Samples[0], 14, dark, 0))
            {
                Tests.Check(verifier.Read(frame) == Samples[0], "merged glyph recovery");
                Tests.Check(reader.Read(frame) == Samples[0], "reported line on synthetic image");
            }
            // The identical erroneous engine text must follow the image, even for a different pair.
            using (var frame = Render("语音测试：下午，今天开始验收", 14, false, 0))
                Tests.Check(verifier.Read(frame) == "语音测试：下午，今天开始验收", "result follows pixels");
            simulated.Value = "项目 A17 版本 1.5";
            using (var frame = Render(Samples[0], 14, false, 0))
                Tests.Check(verifier.Read(frame) == simulated.Value, "mixed labels use original OCR");

            const string second = "第二站是书店。", third = "第三站是博物馆。";
            foreach (string first in new[] { "第一站是公园。", Samples[0] })
            foreach (int size in new[] { 14, 16, 18 })
            foreach (bool dark in new[] { false, true })
            {
                var tracker = new ReadingTracker(2);
                var spoken = new List<string>();
                foreach (var text in new[] { first, first + "\n" + second, second + "\n" + third })
                using (var frame = Render(text, size, dark, 0))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        string seen = reader.Read(frame);
                        string newText = tracker.Observe(seen);
                        if (newText != null) spoken.Add(newText);
                    }
                }
                Tests.Check(spoken.SequenceEqual(new[] { first, second, third }),
                    "small OCR + incremental speech " + size + " dark=" + dark + " " + String.Join("/", spoken));
            }
            Console.WriteLine("PASS  331x73 Chinese glyph recovery, alternate text, two backgrounds, append and scroll");
        }
    }
}

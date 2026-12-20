using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal static class IntegrationTests
    {
        private const string First = "第一站是公园。";
        private const string Second = "第二站是书店。";
        private const string Third = "第三站是博物馆。";

        // A synthetic desktop. Text outside the selection must never enter the preview.
        private static Bitmap Frame(string lines, int size, bool dark)
        {
            using (var source = new Bitmap(800, 280, PixelFormat.Format32bppRgb))
            using (var font = new Font("Microsoft YaHei", size, GraphicsUnit.Pixel))
            {
                using (var g = Graphics.FromImage(source))
                {
                    g.Clear(dark ? Color.FromArgb(28, 32, 35) : Color.White);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    var ink = dark ? Brushes.WhiteSmoke : Brushes.Black;
                    g.DrawString("框外文字", font, ink, 76, 0);
                    var parts = lines.Split('\n');
                    for (int i = 0; i < parts.Length; i++)
                        g.DrawString(parts[i], font, ink, 76, 80 + i * 64);
                }
                var area = ScreenArea.Between(new Point(680, 224), new Point(60, 64),
                    new Rectangle(Point.Empty, source.Size));
                return source.Clone(area, PixelFormat.Format32bppRgb);
            }
        }

        // Exercise the real synthesizer without playing audio on a user's device.
        private sealed class MemoryVoice : IVoiceOutput
        {
            private readonly WindowsSpeech voice = new WindowsSpeech(0, "");
            public readonly List<string> Utterances = new List<string>();

            public void Synthesize(string text, Stream wave) { voice.Synthesize(text, wave); }

            public void Speak(string text, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                using (var wave = new MemoryStream())
                {
                    Synthesize(text, wave);
                    byte[] data = wave.ToArray();
                    Tests.Check(data.Length > 1024 && data.Skip(128).Count(x => x != 0) > 100,
                        "nonempty synthesized WAV");
                    Console.WriteLine("WAV   {0} bytes  {1}", data.Length, text);
                    Utterances.Add(text);
                }
            }
        }

        public static async Task Run()
        {
            Console.WriteLine(WindowsOcr.Describe());
            var ocr = new SmallTextOcr(new WindowsOcr(""));
            using (var empty = Frame("", 28, false))
                Tests.Check(String.IsNullOrWhiteSpace(ocr.Read(empty)), "blank and out-of-region text");
            foreach (int size in new[] { 16, 20, 28 })
            foreach (bool dark in new[] { false, true })
            using (var image = Frame("欢迎使用本地语音。", size, dark))
            {
                string actual = ocr.Read(image);
                Console.WriteLine("OCR   {0}px {1}  {2}", size, dark ? "dark " : "light", actual);
                if (size == 28) Tests.Check(actual == "欢迎使用本地语音。", "Chinese OCR on large sample");
            }
            var voice = new MemoryVoice();
            var reader = new ScreenReader(ocr, voice, Tests.Fast(2));
            await reader.PreviewAsync(ScreenArea.Sample, s => Tests.Check(s == "你好，欢迎使用屏幕朗读。", "demo OCR"),
                CancellationToken.None);
            voice.Utterances.Clear();
            string both = First + "\n" + Second, scroll = Second + "\n" + Third;
            string[] frames = { "", First, First, First, both, both, scroll, scroll, scroll, scroll, "" };
            int next = 0;
            using (var stop = new CancellationTokenSource(20000))
            {
                var task = reader.WatchAsync(() => Frame(frames[next++], 32, false),
                    () => false, preview =>
                    {
                        Tests.Check(preview.Replace("\r", "") == frames[next - 1], "OCR frame " + next + ": " + preview);
                        if (next == frames.Length) stop.Cancel();
                    }, b => { }, stop.Token);
                await Tests.Canceled(task);
            }
            Tests.Check(next == frames.Length && voice.Utterances.SequenceEqual(new[] { First, Second, Third }),
                "expected exactly three spoken increments");
            Console.WriteLine("PASS  synthetic selection -> OCR -> stability -> increments -> 3 WAVs -> stop");
        }

        // Run from the actual UI message loop, with an in-memory source and audio sink.
        public static async Task WindowPipeline()
        {
            var voice = new MemoryVoice();
            var reader = new ScreenReader(new SmallTextOcr(new WindowsOcr("")), voice, Tests.Fast(2));
            var bounds = new Rectangle(Screen.PrimaryScreen.WorkingArea.Location, new Size(620, 160));
            int index = 0;
            using (var window = new MainWindow(reader, () => bounds, requested =>
            {
                Tests.Check(requested == bounds, "UI selection mismatch");
                int n = Interlocked.Increment(ref index);
                return Frame(n <= 3 ? First : First + "\n" + Second, 32, false);
            }))
            {
                window.ShowInTaskbar = false;
                window.Opacity = 0;
                window.Show();
                var buttons = window.Controls.OfType<Button>().ToArray();
                var picker = buttons.Single(b => b.Text == "框选区域");
                var run = buttons.Single(b => b.Text == "开始朗读");
                picker.PerformClick();
                if (window.Bounds.IntersectsWith(bounds)) window.WindowState = FormWindowState.Minimized;
                run.PerformClick();
                try
                {
                    await Tests.Until(() => index >= 7 || picker.Enabled);
                    Tests.Check(index >= 7, "UI stopped before receiving all samples");
                    string text = window.Controls.OfType<TextBox>().Single().Text;
                    Tests.Check(text.Replace("\r", "") == First + "\n" + Second, "UI OCR preview");
                }
                finally { if (run.Text == "停止朗读") run.PerformClick(); }
                await Tests.Until(() => picker.Enabled);
                Tests.Check(voice.Utterances.SequenceEqual(new[] { First, Second }), "UI speech sequence");
                window.Close();
                Console.WriteLine("PASS  main window -> sample frames -> real OCR -> 2 distinct WAVs -> stop");
            }
        }
    }
}

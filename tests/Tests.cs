using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal static class Tests
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
#if MODULES
                if (OcrTests.Main(args) != 0) return 1;
                return VoiceTests.Main(args);
#else
                string option = args.Length == 0 ? "" : args[0];
#if TEST_CAPTURE
                if (option == "--window")
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    WindowDesignTests.Run();
                    return 0;
                }
                if (option == "--layout")
                {
                    Task.Run((Action)LayoutTests.Run).GetAwaiter().GetResult();
                    return 0;
                }
                if (option == "--kokoro")
                {
                    KokoroTests.Run(args.Length == 2 ? args[1] : null);
                    return 0;
                }
                if (option == "--recovery")
                {
                    RecoveryTests.Run();
                    Task.Run((Action)CompositionTests.Recovery).GetAwaiter().GetResult();
                    return 0;
                }
                if (option == "--check-sample")
                {
                    try { return SampleCheck.Manual(); }
                    catch (Exception e)
                    {
                        Console.Error.WriteLine("本机验收中断  " + e.GetType().Name);
                        return 1;
                    }
                }
                if (option == "--playback")
                {
                    Task.Run((Action)CompositionTests.Playback).GetAwaiter().GetResult();
                    return 0;
                }
                if (option == "--isolated")
                {
                    Task.Run((Action)CompositionTests.Run).GetAwaiter().GetResult();
                    return 0;
                }
#endif
                if (option == "--restart")
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    if (args.Length == 1) OverlayTests.RestartProcesses();
                    else OverlayTests.RestartStep(Guid.ParseExact(args[1], "N"), Int32.Parse(args[2]));
                    return 0;
                }
                if (option == "--panels")
                {
                    Task.Run((Action)PanelTests.Run).GetAwaiter().GetResult();
                    return 0;
                }
                if (option == "--captions")
                {
                    Task.Run((Action)CaptionTests.Compare).GetAwaiter().GetResult();
                    return 0;
                }
                if (option == "--devices")
                {
                    Console.WriteLine(WindowsOcr.Describe());
                    var catalog = new SpeechCatalog(WindowsSpeech.GetVoices(),
                        Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")));
                    Console.WriteLine("本机朗读语音  " + String.Join("、", catalog.Voices.Select(v => v.ToString())));
                    return 0;
                }
                if (option == "--speaker")
                {
                    Console.WriteLine("Playing the built-in sample through the default audio output.");
                    var config = new Settings(Environment.GetEnvironmentVariable);
                    var saved = new VoiceStore(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..",
                        "SkydiveVoice.settings")).Load(config);
                    var catalog = new SpeechCatalog(WindowsSpeech.GetVoices(),
                        Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")));
                    var selected = LocalVoice.Resolve(catalog.Voices, saved.Voice);
                    if (!selected.IsChinese) throw new InvalidOperationException("请选择中文音色。");
                    var speaker = catalog.Create(selected.Id, saved.Rate);
                    using (var timeout = new CancellationTokenSource(selected.Engine == "kokoro" ? 150000 : 20000))
                        Task.Run(() => speaker.Speak(WindowsSpeech.PreviewText, timeout.Token)).GetAwaiter().GetResult();
                    Console.WriteLine("PASS  local engine reported playback completed");
                    return 0;
                }
                if (option != "" && option != "--core" && option != "--preview")
                    throw new ArgumentException("Usage: test.cmd [--core | --devices | --preview | --speaker | --modules | --captions | --panels | --restart | --isolated | --playback | --check-sample | --recovery | --kokoro | --layout | --window]");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                GeometryAndConfig();
                TrackerTests.Run();
                OverlayTests.Filter();
                DisplayTests.Run();
                RecoveryTests.Run();
                PanelTests.Guards();
                Task.Run((Func<Task>)OverlayTests.Session).GetAwaiter().GetResult();
                Console.WriteLine("PASS  region geometry, configuration, stable frames and incremental text");
                Task.Run((Func<Task>)SessionTests).GetAwaiter().GetResult();
                Console.WriteLine("PASS  stop, backlog, delayed OCR, occlusion, failure and restart");
                if (option == "")
                {
#if TEST_CAPTURE
                    Task.Run((Action)CompositionTests.Run).GetAwaiter().GetResult();
#endif
                    Task.Run((Action)AudioTests.Run).GetAwaiter().GetResult();
                    Console.WriteLine("PASS  local speech synthesis");
                    Task.Run((Func<Task>)IntegrationTests.Run).GetAwaiter().GetResult();
                    Task.Run((Action)CaptionTests.Scenarios).GetAwaiter().GetResult();
                }
                WindowTest(option == "--preview", option == "");
                Console.WriteLine("PASS  legacy region UI regression (test build only)");
                return 0;
#endif
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        public static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("FAILED  " + message);
        }

        private static void GeometryAndConfig()
        {
            var desk = new Rectangle(-1920, -100, 3840, 1180);
            Rectangle box = ScreenArea.Between(new Point(32, 40), new Point(-200, -10), desk);
            Check(box == new Rectangle(-200, -10, 232, 50), "reverse drag, negative coordinates");
            Check(ScreenArea.Problem(box, desk) == null, "good region");
            Check(ScreenArea.Problem(box, new Rectangle(0, 0, 2000, 1000)) != null, "monitor removed");
            Check(ScreenArea.Problem(Rectangle.Empty, desk) != null, "zero area");
            Check(ScreenArea.Between(new Point(-2200, -150), new Point(26, 10), desk).Location == desk.Location,
                "clip to desktop");
            Check(ScreenArea.Problem(new Rectangle(0, 0, 4000, 3000), new Rectangle(0, 0, 5000, 3000)) != null,
                "large capture limit");
            var defaults = new Settings(key => "");
            Check(defaults.IntervalMs == 650 && defaults.StableFrames == 2 && defaults.Rate == 0, "defaults");
            foreach (var pair in new Dictionary<string, string> { { "SV_INTERVAL_MS", "299" },
                { "SV_STABLE_FRAMES", "0" }, { "SV_RATE", "11" }, { "SV_RATE_INVALID", "x" } })
            {
                string name = pair.Key.Replace("_INVALID", "");
                try { new Settings(key => key == name ? pair.Value : null); }
                catch (ArgumentException e) { Check(e.Message.Contains(name), "setting name"); continue; }
                throw new Exception("Expected rejection of " + name);
            }
        }

        private sealed class Fake : ITextRecognizer, IVoiceOutput
        {
            public Func<string> ReadText = () => "测试";
            public Action<string, CancellationToken> Play = (s, t) => { };
            public string Read(Bitmap image) { return ReadText(); }
            public void Speak(string text, CancellationToken token) { Play(text, token); }
            public void Synthesize(string text, Stream output) { throw new NotSupportedException(); }
        }

        public static Settings Fast(int frames)
        {
            return new Settings(key => key == "SV_INTERVAL_MS" ? "300" :
                key == "SV_STABLE_FRAMES" ? frames.ToString() : "");
        }

        public static async Task Canceled(Task task)
        {
            Check(await Task.WhenAny(task, Task.Delay(10000)) == task, "stop timeout");
            try { await task; }
            catch (OperationCanceledException) { return; }
            throw new Exception("Expected cancellation");
        }

        private static async Task SessionTests()
        {
            var fake = new Fake();
            var reader = new ScreenReader(fake, fake, Fast(1));
            int frames = 0, spoken = 0;
            Func<Bitmap> frame = () => new Bitmap(40, 40);
            using (var stop = new CancellationTokenSource(4000))
            {
                fake.ReadText = () => (++frames).ToString();
                fake.Play = (text, token) =>
                {
                    Interlocked.Increment(ref spoken);
                    token.WaitHandle.WaitOne();
                    token.ThrowIfCancellationRequested();
                };
                var task = reader.WatchAsync(frame, () => false, s => { }, b => { }, stop.Token);
                await Task.Delay(1150);
                stop.Cancel();
                await Canceled(task);
                Check(spoken == 1 && frames >= 2, "stop interrupts voice and discards pending utterances");
            }
            using (var stop = new CancellationTokenSource(4000))
            {
                fake.ReadText = () => { stop.Cancel(); return "迟到的识别结果"; };
                await Canceled(reader.WatchAsync(frame, () => false, s => { throw new Exception("stale preview"); },
                    b => { }, stop.Token));
                Check(spoken == 1, "late result was discarded");
            }
            using (var stop = new CancellationTokenSource(4000))
            {
                bool blocked = true;
                fake.ReadText = () => "恢复朗读";
                fake.Play = (s, token) => { Interlocked.Increment(ref spoken); stop.Cancel(); };
                var task = reader.WatchAsync(() => { Check(!blocked, "overlap blocked"); return frame(); },
                    () => blocked, s => { }, b => { if (b) blocked = false; }, stop.Token);
                await Canceled(task);
                Check(spoken == 2, "session recovered after overlap");
            }
            foreach (string fault in new[] { "ocr", "speaker", "capture" })
            using (var stop = new CancellationTokenSource(4000))
            {
                fake.ReadText = () => { if (fault == "ocr") throw new InvalidOperationException("ocr"); return "故障测试"; };
                fake.Play = (s, c) => { throw new InvalidOperationException("speaker"); };
                try
                {
                    await reader.WatchAsync(() =>
                    {
                        if (fault == "capture") throw new InvalidOperationException("capture");
                        return frame();
                    }, () => false, s => { }, b => { }, stop.Token);
                }
                catch (InvalidOperationException e) { Check(e.Message == fault, fault); continue; }
                throw new Exception("Failure not propagated: " + fault);
            }
        }

        // Render only our controls. No desktop capture or audio devices are used.
        private static void WindowTest(bool save, bool full)
        {
            var fake = new Fake();
            var selected = new Rectangle(Screen.PrimaryScreen.WorkingArea.Location, new Size(90, 35));
            int picks = 0, captures = 0, starts = 0, stops = 0;
            bool done = false;
            using (var window = new MainWindow(new ScreenReader(fake, fake, Fast(1)),
                () => ++picks == 1 ? (Rectangle?)null : selected,
                rect =>
                {
                    Check(rect == selected, "only selected coordinates reach capture");
                    Interlocked.Increment(ref captures);
                    return new Bitmap(rect.Width, rect.Height);
                }))
            {
                window.ShowInTaskbar = false;
                window.Opacity = 0;
                Exception failure = null;
                window.Shown += async (sender, args) =>
                {
                    try
                    {
                        await Task.Yield();
                        await OverlayTests.Windows(save, full);
                        await RegionTest(save);
                        if (full) await IntegrationTests.WindowPipeline();
                        var buttons = window.Controls.OfType<Button>().ToArray();
                        Check(!buttons.Single(b => b.Text == "开始朗读").Enabled, "start requires selection");
                        if (save)
                        {
                            using (var image = new Bitmap(window.Width, window.Height))
                            {
                                window.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                                image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preview.png"));
                            }
                        }
                        var sample = buttons.Single(b => b.Text == "试听示例");
                        sample.PerformClick();
                        DateTime limit = DateTime.UtcNow.AddSeconds(5);
                        while (!sample.Enabled && DateTime.UtcNow < limit) await Task.Delay(20);
                        var text = window.Controls.OfType<TextBox>().Single();
                        Check(sample.Enabled && text.Text == "测试", "demo button");
                        buttons.Single(b => b.Text == "清空").PerformClick();
                        Check(text.TextLength == 0, "clear preview");
                        var picker = buttons.Single(b => b.Text == "框选区域");
                        var start = buttons.Single(b => b.Text == "开始朗读");
                        picker.PerformClick();
                        Check(!start.Enabled, "cancel picker");
                        picker.PerformClick();
                        Check(start.Enabled && captures == 0, "no capture before explicit start");
                        fake.Play = (s, c) =>
                        {
                            Interlocked.Increment(ref starts);
                            c.WaitHandle.WaitOne();
                            Interlocked.Increment(ref stops);
                            c.ThrowIfCancellationRequested();
                        };
                        start.PerformClick();
                        await Until(() => starts == 1);
                        Check(!picker.Enabled && text.Text == "测试" && start.Text == "停止朗读", "watch state");
                        start.PerformClick();
                        await Until(() => picker.Enabled);
                        Check(stops == 1 && start.Text == "开始朗读", "stop control");
                        start.PerformClick();
                        await Until(() => starts == 2);
                        done = true;
                    }
                    catch (Exception e) { failure = e; }
                    finally { window.Close(); }
                };
                Application.Run(window);
                if (failure != null) throw failure;
                Check(done && stops == 2, "closing cancels playback");
            }
        }

        private static async Task RegionTest(bool save)
        {
            string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Path.GetRandomFileName());
            string layout = "synthetic";
            var store = new RegionStore(file, () => layout);
            var area = new Rectangle(Screen.PrimaryScreen.WorkingArea.Location, new Size(331, 73));
            var fake = new Fake();
            int captures = 0;
            var reader = new ScreenReader(fake, fake, Fast(1));
            Func<Rectangle, Bitmap> capture = r =>
            {
                Check(r == area, "reopened selection");
                Interlocked.Increment(ref captures);
                return new Bitmap(r.Width, r.Height);
            };
            try
            {
                using (var window = new MainWindow(reader, () => area, capture, store))
                {
                    window.Opacity = 0;
                    window.ShowInTaskbar = false;
                    window.Show();
                    window.Controls.OfType<Button>().Single(b => b.Text == "框选区域").PerformClick();
                    Check(store.Load() == area && captures == 0, "remember region without reading");
                    window.Close();
                }
                layout = "moved";
                Check(store.Load().IsEmpty, "changed screen layout");
                layout = "synthetic";
                using (var restored = new MainWindow(reader, () => null, capture, store))
                {
                    restored.Opacity = 0;
                    restored.ShowInTaskbar = false;
                    restored.Show();
                    await Task.Delay(100);
                    var buttons = restored.Controls.OfType<Button>().ToArray();
                    var start = buttons.Single(b => b.Text == "开始朗读");
                    Check(start.Enabled && captures == 0, "restart must stay idle");
                    if (save)
                    {
                        using (var image = new Bitmap(restored.Width, restored.Height))
                        {
                            restored.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                            image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "remembered.png"));
                        }
                    }
                    buttons.Single(b => b.Text == "重新框选").PerformClick();
                    Check(store.Load() == area && captures == 0, "cancel reselect preserves area");
                    var down = typeof(Control).GetMethod("OnKeyDown",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var up = typeof(Control).GetMethod("OnKeyUp",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var key = new object[] { new KeyEventArgs(Keys.F8) };
                    down.Invoke(restored, key);
                    down.Invoke(restored, key);
                    up.Invoke(restored, key);
                    await Until(() => captures > 0 && start.Text == "停止朗读");
                    down.Invoke(restored, key);
                    up.Invoke(restored, key);
                    await Until(() => start.Text == "开始朗读");
                    buttons.Single(b => b.Text == "忘记").PerformClick();
                    Check(!File.Exists(file) && !start.Enabled, "forget selection");
                    restored.Close();
                }
                File.WriteAllLines(file, new[] { layout, "2147483647,0,331,73" });
                Check(store.Load().IsEmpty, "integer overflow prevented");
                File.WriteAllText(file, "broken");
                Check(store.Load().IsEmpty, "corrupt coordinates ignored");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
            Console.WriteLine("PASS  remembered region, idle restart, F8 toggle, reselect, forget and invalid settings");
        }

        public static async Task Until(Func<bool> completed)
        {
            for (int i = 0; i < 250; i++)
            {
                if (completed()) return;
                await Task.Delay(20);
            }
            throw new Exception("UI state did not change in time");
        }
    }
}

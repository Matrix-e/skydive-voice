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
    internal static class OverlayTests
    {
        private const string First = "第一站是公园。";
        private const string Second = "第二站是书店。";
        private const string Third = "第三站是博物馆。";

        private static OverlayCandidate Candidate()
        {
            return new OverlayCandidate { Handle = (IntPtr)7, Process = 25, Visible = true,
                Bounds = new Rectangle(-700, 130, 640, 164), Style = OverlayCandidate.Popup,
                Extended = OverlayCandidate.Required, ClassName = "OpenAI.Skydive.Overlay",
                Package = "OpenAI.Codex_2p2nqsd0c76g0" };
        }

        private sealed class Scene : IOverlayWindows, IOverlayLayer
        {
            public OverlayCandidate Target = Candidate();
            public volatile bool Extra, Missing, Covered, NoMatch;
            public volatile string Text = First;
            public bool OnDisplay = true, Opaque, Fail, Light, Change, Split;
            public int Renders, Queries;
            public IEnumerable<OverlayCandidate> Candidates()
            {
                Interlocked.Increment(ref Queries);
                if (Missing) yield break;
                var copy = new OverlayCandidate { Handle = Target.Handle, Process = Target.Process,
                    Bounds = Target.Bounds, Style = Target.Style, Extended = Target.Extended, ClassName = Target.ClassName,
                    HasTitle = Target.HasTitle, Owned = Target.Owned,
                    Package = Target.Package, Visible = Target.Visible };
                if (Covered) copy.Above.Add(new Rectangle(-676, 147, 40, 40));
                yield return copy;
                if (Extra) yield return Candidate();
            }

            public bool Live { get; private set; }
            private Bitmap caption;
            public bool IsDisplay(Rectangle bounds) { return !NoMatch && bounds == Target.Bounds; }
            public IOverlayLayer Open(OverlayCandidate item)
            {
                Live = true;
                return this;
            }

            public void Dispose()
            {
                Live = false;
                if (caption != null) caption.Dispose();
                caption = null;
            }

            public Bitmap CopyCaption() { return (Bitmap)caption.Clone(); }

            public LayerState Refresh(out Rectangle region)
            {
                region = Rectangle.Empty;
                Interlocked.Increment(ref Renders);
                if (Fail) return LayerState.Unavailable;
                if (caption != null) caption.Dispose();
                caption = null;
                using (var layer = new Bitmap(640, 164, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(layer))
                    using (var font = new Font("Microsoft YaHei", 32, GraphicsUnit.Pixel))
                    {
                        g.Clear(Opaque ? Color.White : Color.Transparent);
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        if (Split)
                        {
                            g.FillRectangle(Brushes.White, 23, 16, 200, 48);
                            g.FillRectangle(Brushes.White, 103, 86, 200, 48);
                            g.DrawString(First, font, Brushes.Black, 24, 17);
                            g.DrawString(Second, font, Brushes.Black, 104, 87);
                        }
                        else g.DrawString(Text, font, Light ? Brushes.White : Brushes.Black, 23, 16);
                    }
                    if (Change) Target.Process++;
                    var data = layer.LockBits(new Rectangle(Point.Empty, layer.Size), ImageLockMode.ReadOnly, layer.PixelFormat);
                    try
                    {
                        bool empty;
                        caption = CaptionPixels.Crop(data.Scan0, data.Stride, layer.Width, layer.Height, out region, out empty);
                        return caption != null ? LayerState.Caption : empty ? LayerState.Empty : LayerState.Unclear;
                    }
                    finally { layer.UnlockBits(data); }
                }
            }

            public bool OnScreen(Rectangle r) { return OnDisplay && r.Left < 0 && r.Top >= 130; }
        }

        private static void Reject(Scene scene, Detection status, bool noRender)
        {
            var source = new OverlaySource(scene);
            using (var image = source.Next())
                Tests.Check(image == null && source.Status == status && !source.Confirm() &&
                    (!noRender || scene.Renders == 0), "filter " + status);
            source.EndWatch();
        }

        public static void Filter()
        {
            Reject(new Scene { Missing = true }, Detection.Waiting, true);
            Reject(new Scene { Extra = true }, Detection.Ambiguous, true);
            foreach (var alter in new Action<OverlayCandidate>[] {
                c => c.ClassName = "Skydive", c => c.ClassName = "Chrome_WidgetWin_1",
                c => c.ClassName = "OpenAI.Skydive.Overlay.Chat", c => c.HasTitle = true, c => c.Owned = true,
                c => c.Package = "OpenAI.ChatGPT-Desktop_2p2nqsd0c76g0", c => c.Extended &= ~0x200000,
                c => c.Package = "Other.App", c => c.Package = null, c => c.Process = 0,
                c => c.Handle = IntPtr.Zero, c => c.Visible = false, c => c.Style = 0,
                c => c.Style |= 0x00c00000, c => c.Extended &= ~0x20,
                c => c.Bounds = new Rectangle(0, 0, 9000, 20) })
            {
                var bad = new Scene();
                alter(bad.Target);
                Reject(bad, Detection.Unconfirmed, true);
            }
            Reject(new Scene { Opaque = true }, Detection.Unclear, false);
            Reject(new Scene { Split = true }, Detection.Unclear, false);
            Reject(new Scene { Text = "" }, Detection.LayerReady, false);
            Reject(new Scene { Text = "甲                          乙" }, Detection.Unclear, false);
            Reject(new Scene { Fail = true }, Detection.Retrying, false);
            Reject(new Scene { Change = true }, Detection.SetChanged, false);
            Reject(new Scene { OnDisplay = false }, Detection.Obstructed, false);
            Reject(new Scene { Covered = true }, Detection.Obstructed, false);
            foreach (bool light in new[] { false, true })
            {
                var scene = new Scene { Light = light };
                var source = new OverlaySource(scene);
                using (var frame = source.Next())
                    Tests.Check(frame != null && frame.Width < 640 && source.Confirm(), "isolated caption");
                scene.Extra = true;
                Tests.Check(!source.Confirm() && source.Status == Detection.Ambiguous && !scene.Live, "late second source");
            }
            var moved = new Scene();
            var monitor = new OverlaySource(moved);
            using (monitor.Next())
            {
                long original = monitor.Identity;
                moved.Target.Bounds = new Rectangle(-699, 130, 640, 164);
                Tests.Check(!monitor.Confirm(), "stale position");
                using (monitor.Next()) Tests.Check(monitor.Identity == original, "same layer moves");
                moved.Target.Process++;
                using (monitor.Next()) Tests.Check(monitor.Identity != original, "reused handle in another process");
            }
            monitor.EndWatch();
            Console.WriteLine("PASS  reject ordinary, generic, hidden, duplicate, opaque, changed and obstructed sources");
        }

        private sealed class Fake : ITextRecognizer, IVoiceOutput, IProgress<Detection>
        {
            public Func<string> ReadText = () => First;
            public Action<string,CancellationToken> Say = (text, cancel) => { };
            public string Read(Bitmap image) { return ReadText(); }
            public void Speak(string text, CancellationToken cancel) { Say(text, cancel); }
            public void Synthesize(string text, Stream output) { throw new NotSupportedException(); }
            public void Report(Detection value) { }
        }

        public static async Task Session()
        {
            var scene = new Scene();
            var fake = new Fake();
            int started = 0, ended = 0, reads = 0;
            fake.Say = (text, token) =>
            {
                Interlocked.Increment(ref started);
                token.WaitHandle.WaitOne();
                Interlocked.Increment(ref ended);
                token.ThrowIfCancellationRequested();
            };
            fake.ReadText = () => "新增内容" + Interlocked.Increment(ref reads);
            var reader = new OverlayReader(new OverlaySource(scene), fake, fake, Tests.Fast(1));
            using (var cancel = new CancellationTokenSource(10000))
            {
                var watching = reader.WatchAsync(fake, cancel.Token);
                await Tests.Until(() => started == 1 && reads >= 2);
                scene.Covered = true;
                await Tests.Until(() => ended == 1);
                await Task.Delay(350);
                Tests.Check(started == 1, "cancel obstructed audio and flush queue");
                scene.Covered = false;
                await Tests.Until(() => started == 2);
                scene.Extra = true;
                await Tests.Until(() => ended == 2);
                cancel.Cancel();
                await Tests.Canceled(watching);
                Tests.Check(!scene.Live, "session released after cancellation");
            }
            scene.Extra = false;
            using (var stop = new CancellationTokenSource(4000))
            {
                fake.ReadText = () => { scene.Covered = true; return "识别时被遮挡"; };
                var watching = reader.WatchAsync(fake, stop.Token);
                await Tests.Until(() => scene.Covered);
                await Task.Delay(350);
                stop.Cancel();
                await Tests.Canceled(watching);
                Tests.Check(started == 2, "no stale speech after OCR");
            }
            Console.WriteLine("PASS  obstruction interrupts current audio, queue flushed, late OCR discarded");
            await DualInterruption();
            await ResumeAfterCancel();
            await ReopenDuringSpeech();
        }

        private static async Task ReopenDuringSpeech()
        {
            var scene = new DisplayScene();
            var empty = new DisplayTests.Layer { State = LayerState.Empty };
            var layers = Enumerable.Range(0, 3).Select(i =>
                new DisplayTests.Layer { State = LayerState.Caption }).ToArray();
            int opens = 0, calls = 0;
            scene.Factory = c => c == scene.First ? empty : layers[opens++];
            var fake = new Fake();
            var segments = new List<string>();
            fake.Say = (text, token) => {
                segments.Add(text);
                if (Interlocked.Increment(ref calls) != 1) return;
                token.WaitHandle.WaitOne();
                token.ThrowIfCancellationRequested();
            };
            var reader = new OverlayReader(new OverlaySource(scene), fake, fake, Tests.Fast(2));
            using (var stop = new CancellationTokenSource(15000))
            {
                var watching = reader.WatchAsync(fake, stop.Token);
                try
                {
                    await Tests.Until(() => calls == 1);
                    layers[0].State = LayerState.Unavailable;
                    await Tests.Until(() => reader.Interrupted == 1 && reader.Completed == 1);
                    layers[1].State = LayerState.Unavailable;
                    await Tests.Until(() => Volatile.Read(ref layers[2].Copies) >= 4);
                }
                finally { stop.Cancel(); }
                await Tests.Canceled(watching);
            }
            Tests.Check(scene.Opens == 4 && empty.Closed && layers.All(l => l.Closed) &&
                segments.SequenceEqual(new[] { First, First }) && reader.Requested == 2 &&
                reader.Interrupted == 1 && reader.Completed == 1 && reader.Failed == 0,
                "failed stream discards audio, retries complete text once, preserves completed history");
            Console.WriteLine("PASS  stream loss mid-speech and after completion: one cancellation, one full retry, no replay");
        }

        private static async Task ResumeAfterCancel()
        {
            var scene = new Scene();
            var fake = new Fake();
            int calls = 0, reads = 0;
            string current = First;
            var segments = new List<string>();
            fake.ReadText = () => {
                Interlocked.Increment(ref reads);
                return Volatile.Read(ref current);
            };
            fake.Say = (text, token) =>
            {
                segments.Add(text);
                if (Interlocked.Increment(ref calls) != 2) return;
                token.WaitHandle.WaitOne();
                token.ThrowIfCancellationRequested();
            };
            var reader = new OverlayReader(new OverlaySource(scene), fake, fake, Tests.Fast(2));
            using (var stop = new CancellationTokenSource(10000))
            {
                var watching = reader.WatchAsync(fake, stop.Token);
                try
                {
                    await Tests.Until(() => calls == 1 && reads >= 3);
                    Volatile.Write(ref current, First + Second);
                    await Tests.Until(() => calls == 2);
                    Volatile.Write(ref current, First + Second + Third);
                    int old = reads;
                    await Tests.Until(() => reads >= old + 3);
                }
                finally { stop.Cancel(); }
                await Tests.Canceled(watching);
            }
            Tests.Check(calls == 2 && !scene.Live && reader.Requested == 2 && reader.Completed == 1 &&
                reader.Interrupted == 1 && reader.Failed == 0, "pause cancels second and discards queued third");
            Volatile.Write(ref current, First + Second);
            using (var resume = new CancellationTokenSource(10000))
            {
                int old = reads;
                var watching = reader.WatchAsync(fake, resume.Token);
                try { await Tests.Until(() => reads >= old + 5); }
                finally { resume.Cancel(); }
                await Tests.Canceled(watching);
            }
            Tests.Check(segments.SequenceEqual(new[] { First, Second, Second }),
                "only retry the visible interrupted addition, no completed or queued text");
            Tests.Check(reader.Requested == 1 && reader.Completed == 1 && reader.Interrupted == 0 &&
                reader.Failed == 0, "resumed counters start fresh");
            Console.WriteLine("PASS  resume retries only a still-visible canceled addition, never stale queued text");
        }

        private static async Task DualInterruption()
        {
            var scene = new DisplayScene();
            var left = new DisplayTests.Layer { State = LayerState.Empty };
            var right = new DisplayTests.Layer { State = LayerState.Caption };
            scene.Factory = t => t == scene.First ? right : left;
            var fake = new Fake();
            int started = 0, ended = 0, reads = 0;
            fake.ReadText = () => "增量内容" + Interlocked.Increment(ref reads);
            fake.Say = (text, token) =>
            {
                Interlocked.Increment(ref started);
                token.WaitHandle.WaitOne();
                Interlocked.Increment(ref ended);
                token.ThrowIfCancellationRequested();
            };
            var reader = new OverlayReader(new OverlaySource(scene), fake, fake, Tests.Fast(1));
            using (var stop = new CancellationTokenSource(10000))
            {
                var watching = reader.WatchAsync(fake, stop.Token);
                try
                {
                    await Tests.Until(() => started == 1 && reads >= 2);
                    left.State = LayerState.Caption;
                    await Tests.Until(() => ended == 1);
                    int prior = reads;
                    await Task.Delay(650);
                    Tests.Check(started == 1 && prior == reads, "no queued speech or OCR on conflicting displays");
                    right.State = LayerState.Empty;
                    await Tests.Until(() => started == 2);
                }
                finally { stop.Cancel(); }
                await Tests.Canceled(watching);
            }
            Tests.Check(left.Closed && right.Closed && ended == 2, "all streams released after a display switch");
            Console.WriteLine("PASS  unchanged window identities: second card cancels audio, switching resumes, both released");
        }

        private static Button Button(Form window, string title)
        {
            return window.Controls.OfType<Button>().Single(b => b.Text == title);
        }

        private static string TestPath(Guid id)
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "restart-" + id.ToString("N") + ".settings");
        }

        // A fresh executable and real settings reload on every step. No child uses
        // Program.Main, the customer's settings, native window APIs or speakers.
        public static void RestartProcesses()
        {
            Guid id = Guid.NewGuid();
            try
            {
                for (int step = 0; step < 4; step++)
                {
                    var info = new System.Diagnostics.ProcessStartInfo(
                        typeof(Tests).Assembly.Location, "--restart " + id.ToString("N") + " " + step)
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                        RedirectStandardError = true
                    };
                    using (var process = System.Diagnostics.Process.Start(info))
                    {
                        Tests.Check(process.WaitForExit(15000), "restart process timed out");
                        Tests.Check(process.ExitCode == 0, "restart step " + step + " " + process.StandardError.ReadToEnd());
                    }
                }
                Console.WriteLine("PASS  four synthetic app processes: automatic -> paused -> stopped -> automatic, voice and rate");
            }
            finally { if (File.Exists(TestPath(id))) File.Delete(TestPath(id)); }
        }

        public static void RestartStep(Guid id, int step)
        {
            var store = new VoiceStore(TestPath(id));
            var scene = new Scene();
            var fake = new Fake();
            int played = 0;
            fake.Say = (text, token) => Interlocked.Increment(ref played);
            var voices = new[] { new LocalVoice("sapi", "a", "A", "zh-CN"),
                new LocalVoice("winrt", "b", "B", "zh-CN") };
            Exception failure = null;
            using (var window = new VoiceWindow(Tests.Fast(1), store, new OverlaySource(scene), fake,
                voices, (key, rate) => fake, false) { Opacity = 0, ShowInTaskbar = false })
            {
                window.Shown += async (sender, e) =>
                {
                    try
                    {
                        var combo = window.Controls.OfType<ComboBox>().Single();
                        var slider = window.Controls.OfType<TrackBar>().Single();
                        if (step > 0) Tests.Check(combo.SelectedIndex == 1 && slider.Value == -2, "saved voice and rate");
                        if (step == 1 || step == 2)
                        {
                            await Task.Delay(450);
                            Tests.Check(scene.Queries == 0 && played == 0, "disabled session must not poll");
                            Button(window, step == 1 ? "恢复朗读" : "启用朗读").PerformClick();
                        }
                        await Tests.Until(() => played == 1);
                        if (step == 0)
                        {
                            combo.SelectedIndex = 1;
                            slider.Value = -2;
                            Button(window, "暂停朗读").PerformClick();
                        }
                        if (step == 1) Button(window, "停止").PerformClick();
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            if (failure != null) throw failure;
        }

        internal static void SaveImage(Form window, string name)
        {
            using (var image = new Bitmap(window.ClientSize.Width, window.ClientSize.Height))
            using (var whole = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(whole, new Rectangle(Point.Empty, whole.Size));
                var origin = window.PointToScreen(Point.Empty);
                using (var g = Graphics.FromImage(image))
                    g.DrawImageUnscaled(whole, window.Left - origin.X, window.Top - origin.Y);
                image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name));
            }
        }

        private static bool Totals(Form ui, int requested, int completed, int canceled, int failed)
        {
            int[] expected = { requested, completed, canceled, failed };
            for (int i = 0; i < expected.Length; i++)
                if (ui.Controls["total" + i].Text != expected[i].ToString()) return false;
            return true;
        }

        public static async Task Windows(bool save, bool full)
        {
            string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Path.GetRandomFileName());
            var store = new VoiceStore(file);
            var settings = Tests.Fast(2);
            var voices = new[] {
                new LocalVoice("sapi", "a", "Microsoft Huihui Desktop", "zh-CN"),
                new LocalVoice("winrt", "b", "Microsoft Yaoyao", "zh-CN"),
                new LocalVoice("sapi", "c", "English", "en-US") };
            var scene = new Scene();
            var fake = new Fake();
            int spoken = 0, samples = 0;
            fake.Say = (text, token) =>
            {
                if (text == WindowsSpeech.PreviewText) Interlocked.Increment(ref samples);
                else Interlocked.Increment(ref spoken);
            };
            Func<VoiceWindow> build = () => new VoiceWindow(settings, store,
                new OverlaySource(scene), fake, voices, (id, rate) => fake, false)
                { ShowInTaskbar = false, Opacity = 0 };
            try
            {
                using (var ui = build())
                {
                    scene.Missing = true;
                    ui.Show();
                    await Tests.Until(() => scene.Queries > 0);
                    if (save) SaveImage(ui, "voice.png");
                    fake.ReadText = () => "";
                    scene.Target.Visible = false;
                    scene.Missing = false;
                    await Tests.Until(() => scene.Queries >= 5 && ui.Controls["status"].Text == "来源未确认" &&
                        ui.Controls["poll"].Text.StartsWith("第 ") && ui.Controls.OfType<Label>().Any(l =>
                        l.Text.Contains("可见性或捕获保护状态未通过")));
                    Tests.Check(scene.Renders == 0 && spoken == 0, "rechecks stay silent without verified metadata");
                    scene.NoMatch = true;
                    scene.Target.Visible = true;
                    await Tests.Until(() => ui.Controls.OfType<Label>().Any(l =>
                        l.Text.StartsWith("图层布局未确认")) && ui.Controls.OfType<Label>().Any(l =>
                        l.Text.Contains("没有图层与整块显示器边界吻合")));
                    Tests.Check(scene.Renders == 0 && spoken == 0, "no frame when display layout unknown");
                    scene.Covered = true;
                    scene.NoMatch = false;
                    await Tests.Until(() => ui.Controls.OfType<Label>().Any(l => l.Text == "标注不可见") &&
                        ui.Controls.OfType<Label>().Any(l => l.Text.Contains("上层窗口边界与标注相交")));
                    Tests.Check(spoken == 0, "recovered layout still requires clear visibility");
                    scene.Covered = false;
                    await Tests.Until(() => ui.Controls.OfType<Label>().Any(l => l.Text == "未识别到文字"));
                    Tests.Check(spoken == 0 && Totals(ui, 0, 0, 0, 0),
                        "no speech with empty OCR");
                    fake.ReadText = () => First;
                    await Tests.Until(() => spoken == 1);
                    await Tests.Until(() => Totals(ui, 1, 1, 0, 0));
                    var combo = ui.Controls.OfType<ComboBox>().Single();
                    Tests.Check(combo.Items.Count == 2, "only Chinese choices");
                    combo.SelectedIndex = 1;
                    ui.Controls.OfType<TrackBar>().Single().Value = 2;
                    Button(ui, "暂停朗读").PerformClick();
                    await Tests.Until(() => Button(ui, "恢复朗读").Enabled);
                    int paused = scene.Queries;
                    await Task.Delay(400);
                    Tests.Check(paused == scene.Queries && spoken == 1 && !scene.Live, "no scanning during pause");
                    Button(ui, "试听").PerformClick();
                    await Tests.Until(() => samples == 1 && combo.Enabled);
                    Tests.Check(paused == scene.Queries, "preview cannot read the overlay");
                    Button(ui, "恢复朗读").PerformClick();
                    await Tests.Until(() => scene.Queries >= paused + 5);
                    Tests.Check(spoken == 1, "resume retains history");
                    Button(ui, "暂停朗读").PerformClick();
                    await Tests.Until(() => Button(ui, "恢复朗读").Enabled);
                    ui.Close();
                }
                int before = scene.Queries;
                using (var ui = build())
                {
                    ui.Show();
                    await Task.Delay(200);
                    Tests.Check(before == scene.Queries && ui.Controls.OfType<ComboBox>().Single().SelectedIndex == 1 &&
                        ui.Controls.OfType<TrackBar>().Single().Value == 2, "restart respects pause, ID and rate");
                    Button(ui, "恢复朗读").PerformClick();
                    await Tests.Until(() => spoken == 2);
                    Button(ui, "停止").PerformClick();
                    await Tests.Until(() => Button(ui, "启用朗读").Enabled);
                    Tests.Check(store.Load(settings).Mode == MonitorMode.Stopped, "durable stop");
                    ui.Close();
                }
                before = scene.Queries;
                using (var ui = build())
                {
                    ui.Show();
                    await Task.Delay(200);
                    Tests.Check(before == scene.Queries, "stopped restart stays silent");
                    Button(ui, "启用朗读").PerformClick();
                    await Tests.Until(() => spoken == 3);
                    ui.Close();
                    await Tests.Until(() => ui.IsDisposed);
                }
                using (var ui = build())
                {
                    ui.Show();
                    await Tests.Until(() => spoken == 4);
                    ui.Close();
                    await Tests.Until(() => ui.IsDisposed);
                }
                using (var tray = new VoiceWindow(settings, store, new OverlaySource(scene), fake, voices,
                    (id, rate) => fake, true) { ShowInTaskbar = false, Opacity = 0 })
                {
                    tray.Show();
                    await Tests.Until(() => spoken == 5);
                    tray.WindowState = FormWindowState.Minimized;
                    await Tests.Until(() => !tray.Visible);
                    int hidden = scene.Queries;
                    await Tests.Until(() => scene.Queries > hidden);
                    tray.Restore();
                    Tests.Check(tray.Visible && tray.WindowState == FormWindowState.Normal, "restore from tray");
                    tray.Close();
                    await Tests.Until(() => tray.IsDisposed);
                }
                File.WriteAllText(file, "broken");
                Tests.Check(store.Load(settings).Mode == MonitorMode.Stopped, "invalid settings fail closed");
                File.Delete(file);
                before = scene.Queries;
                using (var ui = new VoiceWindow(settings, store, new OverlaySource(scene), fake,
                    new LocalVoice[0], (id, rate) => fake, false) { ShowInTaskbar = false, Opacity = 0 })
                {
                    ui.Show();
                    await Task.Delay(200);
                    Tests.Check(!Button(ui, "试听").Enabled && scene.Queries == before, "no voices");
                    ui.Close();
                }
                fake.Say = (text, token) => { throw new InvalidOperationException("合成测试故障"); };
                using (var ui = build())
                {
                    ui.Show();
                    await Tests.Until(() => Totals(ui, 1, 0, 0, 1));
                    Tests.Check(ui.Controls.OfType<Label>().Any(l => l.Text == "合成测试故障") &&
                        Button(ui, "恢复朗读").Enabled, "failure visible alongside counters and automatic pause");
                    ui.Close();
                }
                if (full) await EndToEnd(store);
            }
            finally { if (File.Exists(file)) File.Delete(file); }
            Console.WriteLine("PASS  automatic UI, preview, voice ID/rate, pause, stop, resume, restart, tray and no voices");
        }

        private static async Task EndToEnd(VoiceStore store)
        {
            var scene = new Scene();
            var heard = new List<string>();
            var selections = new List<string>();
            var voices = WindowsSpeech.GetVoices().Where(v => v.IsChinese).ToArray();
            Func<string, int, IVoiceOutput> create = (id, rate) =>
            {
                var speech = WindowsSpeech.Create(id, rate);
                return new Fake { Say = (text, token) =>
                {
                    using (var wave = new MemoryStream())
                    {
                        speech.Synthesize(text, wave, token);
                        Tests.Check(wave.Length > 1024 && wave.ToArray().Skip(128).Count(b => b != 0) > 100, "overlay WAV");
                        lock (heard) { heard.Add(text); selections.Add(speech.Voice.Id); }
                    }
                }};
            };
            Func<int> count = () => { lock (heard) return heard.Count; };
            using (var ui = new VoiceWindow(Tests.Fast(2), store, new OverlaySource(scene),
                new CaptionOcr(""), voices, create, false)
                { ShowInTaskbar = false, Opacity = 0 })
            {
                ui.Show();
                await Tests.Until(() => count() == 1);
                ui.Controls.OfType<ComboBox>().Single().SelectedIndex = voices.Length - 1;
                scene.Text = First + "\n" + Second;
                await Tests.Until(() => count() == 2);
                scene.Text = Second + "\n" + Third;
                await Tests.Until(() => count() == 3);
                await Task.Delay(700);
                ui.Close();
                await Tests.Until(() => ui.IsDisposed);
                Tests.Check(heard.SequenceEqual(new[] { First, Second, Third }),
                    "overlay automatic increments: " + String.Join("|", heard));
                Tests.Check(selections[0] == voices[0].Id && selections[1] == voices.Last().Id &&
                    selections[2] == voices.Last().Id, "live selection on next utterance");
            }
            Console.WriteLine("PASS  automatic form -> transparent synthetic layer -> real OCR -> exactly 3 incremental WAVs");
        }
    }
}

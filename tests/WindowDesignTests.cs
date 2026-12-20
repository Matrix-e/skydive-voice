#if TEST_CAPTURE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkydiveVoice
{
    // Only this test assembly can inject display states. No desktop provider,
    // real preferences, installed voices, speech device or native capture.
    internal sealed partial class VoiceWindow
    {
        protected override bool ShowWithoutActivation { get { return true; } }

        internal void SimulateLayout(int dpi)
        {
            ArrangeWindow(dpi / 96f);
        }

        internal void SimulateKey(Keys key)
        {
            // Local event delivery only. No key is sent to the foreground app.
            var args = new KeyEventArgs(key);
            OnKeyDown(args);
            OnKeyDown(new KeyEventArgs(key));
            OnKeyUp(new KeyEventArgs(key));
            Tests.Check(args.SuppressKeyPress, "handled " + key);
        }

        internal void SimulateView(Detection value, MonitorMode mode, int requests, int completed,
            int canceled = 0, int failed = 0, string reason = null, string error = null, bool sample = false)
        {
            prefs.Mode = mode;
            warning = error;
            audition = sample;
            detection = value;
            RefreshState();
            ShowState(mode == MonitorMode.Automatic, false, sample, value, reason, 414,
                requests, completed, canceled, failed);
        }
    }

    internal static class WindowDesignTests
    {
        private sealed class Stub : ITextRecognizer, IVoiceOutput
        {
            public string Read(Bitmap image) { throw new Exception("no OCR in design tests"); }
            public void Speak(string text, CancellationToken token) { throw new Exception("no speech in design tests"); }
            public void Synthesize(string text, Stream wave) { throw new Exception("no audio in design tests"); }
        }

        private static void CheckView(VoiceWindow form)
        {
            var controls = form.Controls.Cast<Control>().Where(c => c.Visible && c.Height > 0).ToArray();
            foreach (var c in controls)
            {
                Tests.Check(form.ClientRectangle.Contains(c.Bounds), "out of bounds " + c.Name);
                foreach (var peer in controls)
                    if (peer != c) Tests.Check(!peer.Bounds.IntersectsWith(c.Bounds),
                        "overlap " + c.Name + " / " + peer.Name);
                var label = c as Label;
                if (label == null || String.IsNullOrEmpty(label.Text)) continue;
                var size = TextRenderer.MeasureText(label.Text, label.Font, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                Tests.Check(size.Width <= c.Width && size.Height <= c.Height,
                    "clipped " + c.Name + " " + size + " in " + c.Size);
            }
            foreach (var button in controls.OfType<Button>())
            {
                Tests.Check(button.Text.Length > 0 && TextRenderer.MeasureText(button.Text, button.Font,
                    Size.Empty, TextFormatFlags.NoPadding).Width + button.Height * 0.8 <= button.Width,
                    "button text and icon fit " + button.Name);
            }
            for (int i = 0; i < 4; i++)
            {
                var number = form.Controls["total" + i];
                Tests.Check(number.Visible && number.AccessibleName.Contains(number.Text), "named result " + i);
            }
        }

        private static void Render(VoiceWindow form, int dpi)
        {
            form.SimulateLayout(dpi);
            const MonitorMode auto = MonitorMode.Automatic;
            var headings = new HashSet<string>();
            foreach (Detection state in Enum.GetValues(typeof(Detection)))
            {
                form.SimulateView(state, auto, 5, 5);
                CheckView(form);
                string heading = form.Controls["status"].Text, detail = form.Controls["detail"].Text;
                Tests.Check(heading.Length > 0 && headings.Add(heading) && detail.Length > 0,
                    "unique heading and explanation for " + state);
                if (state == Detection.Unconfirmed || state == Detection.LayoutUnknown)
                    Tests.Check(detail.Contains("暂不朗读") && form.Controls["poll"].Visible, "silent recheck");
                if (state == Detection.Found || state == Detection.LayerReady || state == Detection.Retrying)
                    Tests.Check(detail.Contains("黄框"), "capture notice");
            }
            form.SimulateView(Detection.LayoutUnknown, auto, 5, 5, reason: "额外窗口横跨多个图层");
            CheckView(form);
            Tests.Check(form.Controls["poll"].Text == "第 414 轮", "independent poll number");
            OverlayTests.SaveImage(form, "voice-layout-" + dpi + ".png");
            form.SimulateView(Detection.Found, auto, 0, 0);
            CheckView(form);
            Tests.Check(form.Controls["pending"].Text == "尚未提交朗读", "located does not imply speech");
            if (dpi == 96) OverlayTests.SaveImage(form, "voice-located.png");
            form.SimulateView(Detection.Found, auto, 5, 4);
            CheckView(form);
            Tests.Check(form.Controls["pending"].Text.Length > 0 && !form.Controls["poll"].Visible, "pending request");
            if (dpi == 96) OverlayTests.SaveImage(form, "voice-pending.png");
            form.SimulateView(Detection.Found, auto, 5, 5);
            CheckView(form);
            Tests.Check(form.Controls["pending"].Text.Length == 0, "completed request");
            if (dpi == 96) OverlayTests.SaveImage(form, "voice-ready.png");
            form.SimulateView(Detection.Unconfirmed, auto, 1234, 1232, 2, reason: "可见性或捕获保护状态未通过");
            CheckView(form);
            form.SimulateView(Detection.Ambiguous, auto, 99999, 50001, 21000, 28998);
            CheckView(form);
            form.SimulateView(Detection.LayoutUnknown, auto, 99999, 50001, 21000, 28998,
                "没有图层与整块显示器边界吻合", "无法保存设置，请检查程序目录写入权限。");
            form.SimulateLayout(dpi);
            CheckView(form);
            Tests.Check(form.Controls["warning"].Visible && form.Controls["poll"].Visible &&
                form.Controls["total3"].Text == "28998", "rejection, warning and five-digit results coexist");
            form.SimulateView(Detection.Found, MonitorMode.Paused, 5, 3, 1, 1,
                error: "本地朗读出错，请检查语音和 OCR 后重试。");
            CheckView(form);
            if (dpi == 96) OverlayTests.SaveImage(form, "voice-error.png");
            form.SimulateView(Detection.Waiting, MonitorMode.Paused, 5, 5);
            CheckView(form);
            if (dpi == 96) OverlayTests.SaveImage(form, "voice-paused.png");
            form.SimulateView(Detection.Waiting, MonitorMode.Stopped, 0, 0);
            CheckView(form);
            form.SimulateView(Detection.Waiting, auto, 5, 4, 1, sample: true);
            CheckView(form);
            if (dpi == 96) OverlayTests.SaveImage(form, "voice-preview.png");
            form.SimulateView(Detection.Waiting, MonitorMode.Paused, 0, 0);
        }

        private static async Task CheckKeyboard(VoiceWindow form, DisplayScene scene)
        {
            // Keep the fake source invalid throughout the key transitions.
            scene.First.HasTitle = true;
            foreach (string target in new[] { "暂停朗读", "恢复朗读", "暂停朗读", "启用朗读" })
            {
                form.SimulateKey(target == "启用朗读" ? Keys.Escape : Keys.F8);
                await Tests.Until(() => form.Controls["toggle"].Enabled && form.Controls["toggle"].Text == target);
            }
        }

        private static async Task CheckWindow(VoiceWindow form, DisplayScene scene)
        {
            await Task.Yield();
            Tests.Check(SynchronizationContext.Current is WindowsFormsSynchronizationContext, "window message loop");
            Tests.Check(form.Controls["voice"].Text == "Microsoft Yaoyao" && form.Controls["rate"].Text == "+2",
                "saved voice and rate");
            foreach (var dpi in new[] { 96, 120, 144, 192 })
                Render(form, dpi);
            form.SimulateLayout(96);
            var slider = (TrackBar)form.Controls["speed"];
            Tests.Check(slider.TickStyle != TickStyle.None && slider.TickFrequency == 1 &&
                slider.SmallChange == 1, "native scale");
            for (int i = -10; i <= 10; i++)
            {
                slider.Value = i;
                Tests.Check(form.Controls["rate"].Text == i.ToString("+0;-0;0"),
                    "rate label " + i + " actual " + form.Controls["rate"].Text);
            }
            slider.Value = 2;
            Tests.Check(form.Controls.Cast<Control>().Where(c => c.TabStop).OrderBy(c => c.TabIndex)
                .Select(c => c.Name).SequenceEqual(new[] { "toggle", "stop", "voice", "preview", "speed" }),
                "tab sequence");
            await CheckKeyboard(form, scene);
        }

        public static void Run()
        {
            Control.CheckForIllegalCrossThreadCalls = true;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Path.GetRandomFileName());
            var store = new VoiceStore(path);
            var settings = Tests.Fast(2);
            var voices = new[] {
                new LocalVoice("sapi", "A", "Microsoft Huihui Desktop", "zh-CN"),
                new LocalVoice("winrt", "B", "Microsoft Yaoyao", "zh-CN"),
                new LocalVoice("winrt", "C", "Microsoft Kangkang", "zh-CN"),
                new LocalVoice("winrt", "D", "Microsoft Huihui", "zh-CN")
            };
            var stub = new Stub();
            var scene = new DisplayScene();
            try
            {
                Tests.Check(store.Save(new VoicePreferences { Mode = MonitorMode.Paused, Voice = voices[1].Id,
                    Rate = 2 }), "seed mock preferences");
                using (var form = new VoiceWindow(settings, store, new OverlaySource(scene), stub,
                    voices, (id, rate) => stub, false) { ShowInTaskbar = false, Opacity = 0 })
                {
                    Exception failure = null;
                    bool done = false;
                    form.Shown += async (s, e) =>
                    {
                        try { await CheckWindow(form, scene); done = true; }
                        catch (Exception ex) { failure = ex; }
                        finally { form.Close(); }
                    };
                    Application.Run(form);
                    if (failure != null) throw failure;
                    Tests.Check(done, "keyboard checks completed before close");
                }
                var saved = store.Load(settings);
                Tests.Check(saved.Voice == voices[1].Id && saved.Rate == 2 && scene.Opens == 0, "preferences and no capture");
                Tests.Check(saved.Mode == MonitorMode.Stopped, "Esc persists a stop on the test store");
                Console.WriteLine("PASS  all {0} detections at 96/120/144/192 simulated DPI, preview, pause, error, 21 rates, Tab/F8/Esc and Yaoyao +2",
                    Enum.GetValues(typeof(Detection)).Length);
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }
}
#endif

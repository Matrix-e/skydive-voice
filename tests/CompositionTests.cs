#if TEST_CAPTURE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.System;
using Windows.UI.Composition;

namespace SkydiveVoice
{
    // Capture an unattached visual built from synthetic glyphs only. No HWND,
    // display, picker, external window enumeration or physical audio output.
    internal sealed partial class CompositionTests
    {
        private const string Sample = "语音测试：你好，今天开始验收";
        private readonly DispatcherQueueController thread = DispatcherQueueController.CreateOnDedicatedThread();
        private readonly List<IDisposable> resources = new List<IDisposable>();
        private Compositor compositor;
        private ContainerVisual root, card;
        private GraphicsCaptureItem item;

        private T Keep<T>(T value) where T : IDisposable { resources.Add(value); return value; }

        private void Dispatch(Action action)
        {
            var done = new TaskCompletionSource<bool>();
            Tests.Check(thread.DispatcherQueue.TryEnqueue(() =>
            {
                try { action(); done.SetResult(true); }
                catch (Exception ex) { done.SetException(ex); }
            }), "composition queue");
            Tests.Check(done.Task.Wait(5000), "composition timeout");
        }

        private void Fill(int x, int y, int w, int h, CompositionColorBrush brush)
        {
            var visual = Keep(compositor.CreateSpriteVisual());
            visual.Size = new Vector2(w, h);
            visual.Offset = new Vector3(x, y, 0);
            visual.Brush = brush;
            card.Children.InsertAtTop(visual);
        }

        private void Create()
        {
            compositor = Keep(new Compositor());
            root = Keep(compositor.CreateContainerVisual());
            root.Size = new Vector2(960, 540);
            DrawCard(Sample);
            item = GraphicsCaptureItem.CreateFromVisual(root);
        }

        private void DrawCard(string value)
        {
            var old = card;
            card = Keep(compositor.CreateContainerVisual());
            card.Size = new Vector2(291, 43);
            card.Offset = new Vector3(95, 42, 0);
            var colors = new CompositionColorBrush[256];
            colors[255] = Keep(compositor.CreateColorBrush(Windows.UI.Color.FromArgb(255, 255, 255, 255)));
            Fill(0, 0, 291, 43, colors[255]);
            using (var text = new Bitmap(291, 43))
            using (var font = new Font("Microsoft YaHei UI", 18, GraphicsUnit.Pixel))
            {
                using (var g = Graphics.FromImage(text))
                {
                    g.Clear(Color.White);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.DrawString(value, font, Brushes.Black, 12, 8);
                }
                for (int y = 0; y < text.Height; y++)
                for (int x = 0; x < text.Width; x++)
                {
                    byte v = text.GetPixel(x, y).G;
                    if (v == 255) continue;
                    if (colors[v] == null) colors[v] = Keep(compositor.CreateColorBrush(Windows.UI.Color.FromArgb(255, v, v, v)));
                    int start = x;
                    while (x + 1 < text.Width && text.GetPixel(x + 1, y).G == v) x++;
                    Fill(start, y, x - start + 1, 1, colors[v]);
                }
            }
            if (old != null) root.Children.Remove(old);
            root.Children.InsertAtTop(card);
        }

        public static void Run()
        {
            var test = new CompositionTests();
            try
            {
                test.Dispatch(test.Create);
                test.Read();
                var second = new CompositionTests();
                try
                {
                    second.Dispatch(second.Create);
                    test.Dispatch(() => {
                        test.card.Offset = new Vector3(95, 42, 0);
                        test.card.IsVisible = false;
                        test.item = GraphicsCaptureItem.CreateFromVisual(test.root);
                    });
                    test.Dual(second);
                }
                finally { second.Shutdown(); }
            }
            finally { test.Shutdown(); }
        }

        private void Shutdown()
        {
            Dispatch(() => {
                for (int i = resources.Count - 1; i >= 0; i--) resources[i].Dispose();
            });
            var shutdown = thread.ShutdownQueueAsync();
            var done = new TaskCompletionSource<bool>();
            shutdown.Completed = (sender, state) => done.TrySetResult(true);
            Tests.Check(done.Task.Wait(5000), "dispatcher shutdown");
            shutdown.Close();
        }

        private sealed class Output : ITextRecognizer, IVoiceOutput, IProgress<Detection>
        {
            private readonly CaptionOcr ocr = new CaptionOcr("");
            public volatile Detection State;
            public int Reads, Waves;

            public void Report(Detection status) { State = status; }

            public string Read(Bitmap image)
            {
                string text = ocr.Read(image);
                Tests.Check(text == Sample, "dual OCR mismatch");
                Interlocked.Increment(ref Reads);
                return text;
            }

            public void Speak(string text, CancellationToken cancel)
            {
                Tests.Check(text == Sample, "incorrect incremental speech after switching displays");
                using (var wave = new MemoryStream())
                {
                    WindowsSpeech.Create("", 0).Synthesize(text, wave, cancel);
                    Tests.Check(wave.Length > 4000, "dual speech output");
                }
                Interlocked.Increment(ref Waves);
            }
            public void Synthesize(string text, Stream wave) { throw new NotSupportedException(); }

            public void Wait(Task watching, Func<bool> expected, string label)
            {
                bool ready = SpinWait.SpinUntil(() => watching.IsCompleted || expected(), 12000);
                if (watching.IsCompleted) watching.GetAwaiter().GetResult();
                Tests.Check(ready && !watching.IsCompleted, label + " state=" + State +
                    " reads=" + Reads + " WAVs=" + Waves);
            }
        }

        private void Dual(CompositionTests second)
        {
            var scene = new DisplayScene();
            var streams = new List<WindowCapture>();
            scene.Factory = target => {
                var capture = new WindowCapture(target, target == scene.First ? item : second.item);
                streams.Add(capture);
                return capture;
            };
            var output = new Output();
            var reader = new OverlayReader(new OverlaySource(scene), output, output, Tests.Fast(2));
            using (var stop = new CancellationTokenSource(50000))
            {
                var watching = reader.WatchAsync(output, stop.Token);
                try
                {
                    output.Wait(watching, () => output.Waves >= 1 && output.Reads >= 4, "display two only");
                    Tests.Check(output.Waves == 1, "static second display");
                    second.Dispatch(() => second.card.IsVisible = false);
                    output.Wait(watching, () => output.State == Detection.LayerReady, "erase on second display");
                    int reads = output.Reads;
                    Dispatch(() => card.IsVisible = true);
                    output.Wait(watching, () => output.Waves >= 2 && output.Reads >= reads + 4, "display one only");
                    second.Dispatch(() => second.card.IsVisible = true);
                    output.Wait(watching, () => output.State == Detection.Ambiguous, "both displays");
                    reads = output.Reads;
                    Thread.Sleep(750);
                    Tests.Check(output.Reads == reads && output.Waves == 2, "ambiguous layers must not enter OCR");
                    second.Dispatch(() => second.card.IsVisible = false);
                    output.Wait(watching, () => output.Reads >= reads + 3, "recover without duplicate speech");
                    Dispatch(() => card.IsVisible = false);
                    output.Wait(watching, () => output.State == Detection.LayerReady, "both blank");
                    Tests.Check(output.Waves == 2, "one synthesis on each display");
                }
                finally
                {
                    stop.Cancel();
                    Tests.Canceled(watching).GetAwaiter().GetResult();
                }
            }
            Tests.Check(streams.Count == 2 && streams.TrueForAll(c => c.IsClosed), "two persistent captures released");
            Console.WriteLine("PASS  two offscreen WGC sessions: second -> blank -> first -> both (no OCR) -> first -> blank, exact OCR and 2 WAVs");
        }

        private static Bitmap Current(WindowCapture capture, out Rectangle rect)
        {
            Rectangle area = Rectangle.Empty;
            LayerState state = LayerState.Pending;
            Tests.Check(SpinWait.SpinUntil(() =>
            {
                state = capture.Refresh(out area);
                return state != LayerState.Pending;
            }, 2500), "initial synthetic frame");
            rect = area;
            Tests.Check(state == LayerState.Caption || state == LayerState.Empty, "readable synthetic layer");
            return capture.CopyCaption();
        }

        private void Read()
        {
            var target = new OverlayCandidate { Handle = (IntPtr)7, Process = 42, Visible = true,
                Package = "OpenAI.Codex_2p2nqsd0c76g0", ClassName = "OpenAI.Skydive.Overlay",
                Style = unchecked((int)0x94000000), Extended = 0x082800A8, Bounds = new Rectangle(0, 0, 960, 540) };
            var ocr = new CaptionOcr("");
            var tracker = new ReadingTracker(2);
            int heard = 0;
            var capture = new WindowCapture(target, item);
            using (capture)
            {
                for (int i = 0; i < 4; i++)
                {
                    Rectangle rect;
                    using (var frame = Current(capture, out rect))
                    {
                        Tests.Check(frame != null && rect == new Rectangle(95, 42, 291, 43), "synthetic WGC crop " + rect);
                        string result = ocr.Read(frame);
                        Tests.Check(result == Sample, "synthetic sample text: " + result);
                        string addition = tracker.Observe(result);
                        if (addition != null)
                        {
                            using (var wave = new MemoryStream())
                            {
                                WindowsSpeech.Create("", 0).Synthesize(addition, wave);
                                Tests.Check(wave.Length > 4000, "sample speech");
                                heard++;
                            }
                        }
                    }
                    Thread.Sleep(250);
                }
                Tests.Check(heard == 1, "static caption must play once");
                Dispatch(() => card.Offset = new Vector3(213, 128, 0));
                Tests.Check(SpinWait.SpinUntil(() =>
                {
                    Rectangle rect;
                    using (var frame = Current(capture, out rect))
                        return frame != null && rect == new Rectangle(213,128,291,43);
                }, 2500), "moving card refresh");
                Dispatch(() => card.IsVisible = false);
                Tests.Check(SpinWait.SpinUntil(() =>
                {
                    Rectangle rect;
                    using (var frame = Current(capture, out rect)) return frame == null && !capture.IsClosed;
                }, 2500), "blank invalidates cached sample");
            }
            Tests.Check(capture.IsClosed, "capture released");
            Console.WriteLine("PASS  offscreen WGC 291x43 white card -> exact OCR -> one WAV, move, remove, release");
        }
    }
}
#endif

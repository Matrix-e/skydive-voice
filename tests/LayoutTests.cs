#if TEST_CAPTURE
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace SkydiveVoice
{
    // Two synthetic displays. No native window provider, on-screen pixels or speaker.
    internal static class LayoutTests
    {
        private static readonly Rectangle Safe = new Rectangle(600, 450, 52, 52);
        private static readonly Rectangle Seam = new Rectangle(-26, 140, 52, 52);
        private static readonly Rectangle Overlap = new Rectangle(108, 50, 52, 52);
        private static readonly string[] Lines = {
            "欢迎来到公园。", "前方是书店。", "河边有花。", "树上有小鸟。", "湖上有一条船。", "今天阳光很好。"
        };

        private sealed class Timeline : ITextRecognizer, IVoiceOutput, IProgress<Detection>
        {
            private sealed class Layer : IOverlayLayer
            {
                private readonly Timeline owner;
                private readonly bool first;
                private readonly long ready;
                private readonly PanelTests.Surface panel;
                private bool closed;
                public Layer(Timeline owner, bool first)
                {
                    this.owner = owner;
                    this.first = first;
                    ready = owner.Now + owner.Latency;
                    if (first && owner.ocr != null)
                    {
                        panel = new PanelTests.Surface();
                        panel.Draw(Lines[owner.Card], 20, false, false, Color.SteelBlue);
                    }
                }
                public LayerState Refresh(out Rectangle crop)
                {
                    Tests.Check(!closed, "no stale layout session");
                    crop = Rectangle.Empty;
                    if (owner.Now < ready) return LayerState.Pending;
                    if (!first) return LayerState.Empty;
                    if (panel != null) return panel.Refresh(out crop);
                    crop = new Rectangle(owner.Left, 42, 291, 43);
                    return LayerState.Caption;
                }
                public Bitmap CopyCaption()
                {
                    Tests.Check(first && !closed, "only a current caption is readable");
                    if (panel != null) return panel.CopyCaption();
                    return new Bitmap(291, 43) { Tag = owner.Card };
                }
                public void Dispose()
                {
                    if (panel != null) panel.Dispose();
                    closed = true;
                    owner.Closed++;
                }
            }

            public readonly DisplayScene Scene = new DisplayScene();
            public readonly List<int> Sent = new List<int>();
            public readonly List<long> Reads = new List<long>();
            public readonly List<Detection> History = new List<Detection>();
            public readonly OverlayReader Reader;
            public readonly OverlaySource Source;
            public int Left = 95, Card, Closed, Latency = 60;
            public long Now, FirstRequest = -1;
            public Action<int, long> Update;
            public bool RejectSecondOcr, InterruptSpeech;
            private int spoken;
            private CaptionOcr ocr;
            private WindowsSpeech speech;

            public Timeline()
            {
                Scene.Factory = c => new Layer(this, c == Scene.First);
                Source = new OverlaySource(Scene, () => Now);
                Reader = new OverlayReader(Source, this, this, new Settings(k => null));
            }
            public void WithYaoyao()
            {
                var voice = WindowsSpeech.GetVoices().Single(v => v.Engine == "winrt" &&
                    v.IsChinese && v.DisplayName.Contains("Yaoyao"));
                speech = WindowsSpeech.Create(voice.Id, 2);
                ocr = new CaptionOcr("");
            }
            public string Read(Bitmap image)
            {
                Reads.Add(Now);
                if (RejectSecondOcr && Reads.Count == 2) Scene.Tool.Bounds = Seam;
                if (ocr == null) return Lines[(int)image.Tag];
                string text = ocr.Read(image);
                Tests.Check(text == Lines[Card], "synthetic card exact OCR");
                return text;
            }
            public void Speak(string text, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Sent.Add(Array.IndexOf(Lines, text));
                if (speech != null)
                {
                    using (var wave = new MemoryStream())
                    {
                        speech.Synthesize(text, wave, token);
                        wave.Position = 0;
                        AudioTests.CheckPcm(wave);
                    }
                }
                Interlocked.Increment(ref spoken);
                if (InterruptSpeech && Sent.Count == 1)
                {
                    token.WaitHandle.WaitOne();
                    token.ThrowIfCancellationRequested();
                }
            }
            public void Synthesize(string text, Stream stream) { throw new NotSupportedException(); }
            public void Report(Detection value) { History.Add(value); }

            public void RunUntil(Func<bool> finished)
            {
                using (var stop = new CancellationTokenSource(15000))
                {
                    Update(1, 0);
                    Reader.TestWait = delay =>
                    {
                        if (Reader.Requested > 0 && FirstRequest < 0) FirstRequest = Now;
                        if (Reader.Requested > Reader.Completed + Reader.Interrupted)
                        {
                            Tests.Check(SpinWait.SpinUntil(() => Volatile.Read(ref spoken) == Reader.Requested,
                                3000), "simulated voice dispatched");
                            Thread.Sleep(1);
                        }
                        if (finished()) { stop.Cancel(); return true; }
                        Tests.Check(Reader.Polls < 1000, "timeline bounded");
                        Now += delay;
                        Update(Reader.Polls + 1, Now);
                        return false;
                    };
                    var task = Reader.WatchAsync(this, stop.Token);
                    Tests.Canceled(task).GetAwaiter().GetResult();
                    Tests.Check(finished() && Scene.Opens == Closed, "all synthetic sessions released");
                }
            }
        }

        private static void Sequence()
        {
            var t = new Timeline();
            int before = -1;
            t.Update = (round, now) =>
            {
                t.Card = round < 379 ? Math.Min(3, (round - 1) / 10) : round <= 404 ? 4 : 5;
                if (round == 379) before = t.Reads.Count;
                t.Left = round >= 390 ? 340 : 95;
                t.Scene.Tool.Bounds = round == 379 ? Overlap :
                    ((round >= 380 && round <= 404) || round >= 414 ? Seam : Safe);
                if (round == 405)
                    Tests.Check(t.Reader.Requested == 4 && t.Reader.Completed == 4 && t.Reads.Count == before,
                        "blocked across repositioning, no OCR and no new voice request");
            };
            t.RunUntil(() => t.Reader.Polls >= 414);
            Tests.Check(t.History.Contains(Detection.Obstructed) && t.History.Last() == Detection.LayoutUnknown &&
                t.Sent.SequenceEqual(new[] { 0, 1, 2, 3, 5 }) && t.Reader.Completed == 5 &&
                t.Reader.Interrupted == 0 && t.Reader.Failed == 0, "only the recovered card can be read");
            Console.WriteLine("PASS  simulated rounds 380-404 layout rejected with move, 4/4 -> 5/5 -> rejected at 414, no stale text");
        }

        private static void Window(int start, int duration, int opens, int reads, int completed)
        {
            var t = new Timeline();
            t.Update = (round, now) =>
                t.Scene.Tool.Bounds = now >= start && now < start + duration ? Safe : Seam;
            t.RunUntil(() => t.Now >= start + duration + 750);
            Tests.Check(t.Scene.Opens == opens && t.Reads.Count == reads && t.Reader.Completed == completed &&
                t.Reader.Requested == completed && t.Reader.Failed == 0, "duration-sensitive recovery");
            if (reads >= 2) Tests.Check(t.Reads[1] - t.Reads[0] == 650, "OCR cadence preserved");
            Console.WriteLine("WINDOW  {0}..{1}ms, opens={2} OCR=[{3}] request={4}ms completed={5}",
                start, start + duration, t.Scene.Opens, String.Join(",", t.Reads), t.FirstRequest, t.Reader.Completed);
        }

        private static void RejectLayout(Action<DisplayScene> change, string reason)
        {
            var t = new Timeline();
            change(t.Scene);
            t.Update = (round, now) => { };
            t.RunUntil(() => t.Reader.Polls == 60);
            Tests.Check(t.History.All(state => state == Detection.LayoutUnknown) &&
                t.Reader.Rejection.Contains(reason) && t.Scene.Opens == 0 && t.Reads.Count == 0 &&
                t.Reader.Requested == 0, "persistent " + reason);
        }

        private static void GuardRecovery()
        {
            RejectLayout(s => s.NoDisplayMatch = true, "整块显示器");
            RejectLayout(s => s.Tool.Bounds = Seam, "横跨");
            RejectLayout(s => s.Tool.Bounds = new Rectangle(945, 42, 52, 52), "未完全");
            RejectLayout(s => s.Tool.Bounds = new Rectangle(400, 300, 52, 51), "长宽不等");
            RejectLayout(s => s.Tool.Bounds = new Rectangle(400, 300, 68, 68), "尺寸");
            RejectLayout(s => s.Tool.Extended |= 0x100, "样式");
            Console.WriteLine("PASS  6 layout causes x 60 polls, zero opens, OCR and speech");
            var t = new Timeline { Latency = 0 };
            t.Scene.Tool.Bounds = Seam;
            using (t.Source.Next()) Tests.Check(t.Source.Status == Detection.LayoutUnknown, "blocked");
            t.Scene.Tool.Bounds = Safe;
            using (t.Source.Next()) Tests.Check(t.Source.Status == Detection.CheckingLayout, "one proposal");
            t.Scene.Second.Handle = (IntPtr)44;
            using (t.Source.Next()) Tests.Check(t.Source.Status == Detection.CheckingLayout, "changed handle");
            t.Scene.Second.Package = "untrusted";
            using (t.Source.Next()) Tests.Check(t.Source.Status == Detection.Unconfirmed, "lost identity");
            t.Scene.Second.Package = t.Scene.First.Package;
            using (t.Source.Next()) Tests.Check(t.Source.Status == Detection.CheckingLayout, "new proposal");
            Tests.Check(t.Scene.Opens == 0, "no earlier valid check reused");
            t.Scene.Reverse = true;
            t.Scene.Tool.Bounds = Overlap;
            using (t.Source.Next()) Tests.Check(t.Source.Status == Detection.Obstructed &&
                t.Source.Rejection.Contains("小方窗"), "fresh tool overlap");
            t.Scene.Tool.Bounds = Safe;
            t.Scene.First.Above.Add(Overlap);
            using (t.Source.Next()) Tests.Check(t.Source.Status == Detection.Obstructed &&
                t.Source.Rejection.Contains("上层窗口"), "fresh obstruction");
            t.Scene.First.Above.Clear();
            using (var image = t.Source.Next()) Tests.Check(image != null && t.Source.Confirm(), "cleared");
            t.Source.EndWatch();
            Tests.Check(t.Closed == 2, "all layers closed");
            Console.WriteLine("PASS  changed HWND and invalid package restart checks, fresh tool and upper bounds still block");
        }

        private static void MidFlight()
        {
            var t = new Timeline { RejectSecondOcr = true };
            t.Update = (round, now) => t.Scene.Tool.Bounds = Safe;
            t.RunUntil(() => t.Reader.Completed == 1 && t.Reads.Count >= 6);
            Tests.Check(t.History.Contains(Detection.LayoutUnknown) && t.Scene.Opens == 4 &&
                t.FirstRequest == t.Reads[3] && t.Sent.Count == 1, "discard stale OCR, two fresh observations");

            t = new Timeline { InterruptSpeech = true };
            t.Update = (round, now) => t.Scene.Tool.Bounds =
                t.Reader.Requested == 1 && t.Reader.Interrupted == 0 ? Seam : Safe;
            t.RunUntil(() => t.Reader.Completed == 1 && t.Reads.Count >= 7);
            Tests.Check(t.Sent.SequenceEqual(new[] { 0, 0 }) && t.Reader.Interrupted == 1 &&
                t.Reader.Requested == 2 && t.Reader.Failed == 0, "replay canceled segment once after revalidation");
            Console.WriteLine("PASS  lost layout during OCR and speech; discard stale result, cancel and retry once");
        }

        private static void MemorySpeech()
        {
            var t = new Timeline { Card = 5 };
            t.WithYaoyao();
            t.Update = (round, now) =>
                t.Scene.Tool.Bounds = now < 600 || (now >= 2300 && now < 3000) ? Seam : Safe;
            t.RunUntil(() => t.Now > 5400 && t.Reads.Count >= 6);
            Tests.Check(t.Scene.Opens == 4 && t.Sent.SequenceEqual(new[] { 5 }) &&
                t.Reader.Requested == 1 && t.Reader.Completed == 1 && t.Reader.Interrupted == 0 &&
                t.Reader.Failed == 0, "exact local synthesis, no duplicate after layout loss");
            Console.WriteLine("PASS  synthetic white panel, {0} exact OCR, Yaoyao +2, one memory WAV across two recoveries",
                t.Reads.Count);
        }

        public static void Run()
        {
            Sequence();
            Window(350, 1200, 2, 2, 1);
            Window(350, 700, 2, 1, 0);
            Window(350, 100, 0, 0, 0);
            GuardRecovery();
            MidFlight();
            MemorySpeech();
        }
    }
}
#endif

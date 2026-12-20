#if TEST_CAPTURE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SkydiveVoice
{
    // Both windows are unattached compositor visuals. No live window provider
    // or default audio device ever enters this test.
    internal sealed partial class CompositionTests
    {
        private sealed class ObservedOcr : ITextRecognizer
        {
            private readonly CaptionOcr engine = new CaptionOcr("");
            public volatile string Latest;
            public int Count;
            public string Read(Bitmap image)
            {
                string actual = engine.Read(image);
                if (actual != Latest) Console.WriteLine("OCR  " + actual);
                Latest = actual;
                Interlocked.Increment(ref Count);
                return actual;
            }
        }

        private sealed class Increments : IVoiceOutput, IProgress<Detection>
        {
            private readonly MutedSpeech[] outputs;
            public readonly List<string> Segments = new List<string>();
            public int Completed;
            public Increments(MutedSpeech[] voices) { outputs = voices; }
            public void Report(Detection status) { }
            public void Speak(string text, CancellationToken token)
            {
                Tests.Check(Segments.Count < outputs.Length, "unexpected repeated segment");
                Console.WriteLine("TTS  " + text);
                var selected = outputs[Segments.Count];
                Segments.Add(text);
                selected.Speak(text, token);
                Interlocked.Increment(ref Completed);
            }
            public void Synthesize(string text, Stream wave) { throw new NotSupportedException(); }
        }

        private sealed class Transitions : IProgress<Detection>
        {
            private readonly Stopwatch timer = Stopwatch.StartNew();
            public readonly List<Detection> History = new List<Detection>();
            public void Report(Detection value)
            {
                History.Add(value);
                Console.WriteLine("STATE  {0}ms  {1}", timer.ElapsedMilliseconds, value);
            }
        }

        // Exercise the normal reader (no SampleCheck gate) with two detached
        // visuals and one deliberately inconsistent first capture session.
        public static void Recovery()
        {
            var first = new CompositionTests();
            var second = new CompositionTests();
            try
            {
                first.Dispatch(() => { first.Create(); first.card.IsVisible = false; });
                second.Dispatch(second.Create);
                var scene = new DisplayScene();
                scene.First.HasTitle = true;
                var broken = new RecoveryTests.Moving();
                var captures = new List<WindowCapture>();
                int attempts = 0;
                scene.Factory = target => {
                    if (target == scene.Second && ++attempts == 1) return broken;
                    var capture = new WindowCapture(target, target == scene.First ? first.item : second.item);
                    captures.Add(capture);
                    return capture;
                };
                var voice = WindowsSpeech.GetVoices().First(v => v.Engine == "winrt" && v.Language == "zh-CN");
                var muted = new MutedSpeech(voice);
                var output = new Increments(new[] { muted });
                var ocr = new ObservedOcr();
                var reader = new OverlayReader(new OverlaySource(scene), ocr, output, new Settings(k => null));
                var progress = new Transitions();
                using (var stop = new CancellationTokenSource(45000))
                {
                    var watching = reader.WatchAsync(progress, stop.Token);
                    try
                    {
                        Thread.Sleep(14000);
                        Tests.Check(scene.Opens == 0 && ocr.Count == 0 && reader.Requested == 0,
                            "no opening, OCR or speech while metadata does not qualify");
                        Volatile.Write(ref scene.First.HasTitle, false);
                        Until(watching, () => Volatile.Read(ref output.Completed) == 1, "automatic recovery");
                        int count = Volatile.Read(ref ocr.Count);
                        Until(watching, () => Volatile.Read(ref ocr.Count) >= count + 3, "stable after recovery");
                    }
                    finally
                    {
                        stop.Cancel();
                        Tests.Canceled(watching).GetAwaiter().GetResult();
                    }
                }
                Tests.Check(progress.History.First() == Detection.Unconfirmed &&
                    progress.History.Contains(Detection.RegionChanged) && progress.History.Contains(Detection.Retrying) &&
                    progress.History.Contains(Detection.Found), "recovery transitions");
                Tests.Check(attempts == 2 && broken.Closed && captures.Count == 2 && captures.TrueForAll(c => c.IsClosed),
                    "replace unstable layer only, then release everything");
                Tests.Check(ocr.Latest == Sample && output.Segments.SequenceEqual(new[] { Sample }) &&
                    reader.Requested == 1 && reader.Completed == 1 && reader.Interrupted == 0 && reader.Failed == 0,
                    "submit whole recognized sentence once");
                muted.VerifyCounts(1, 0);
                Console.WriteLine("PASS  14s invalid identity -> moving crop -> fresh display 2 -> exact full sentence once, no manual restart");
            }
            finally
            {
                try { second.Shutdown(); }
                finally { first.Shutdown(); }
            }
        }

        public static void Playback()
        {
            var voices = WindowsSpeech.GetVoices().Where(v => v.Language == "zh-CN").ToArray();
            var localVoices = voices.Where(v => v.Engine == "winrt").ToArray();
            Tests.Check(localVoices.Length > 0, "installed local WinRT Chinese voice required");
            var first = new CompositionTests();
            var second = new CompositionTests();
            try
            {
                first.Dispatch(() => { first.Create(); first.card.IsVisible = false; });
                second.Dispatch(second.Create);
                var scene = new DisplayScene();
                var streams = new List<WindowCapture>();
                scene.Factory = target => {
                    var capture = new WindowCapture(target, target == scene.First ? first.item : second.item);
                    streams.Add(capture);
                    return capture;
                };
                var source = new OverlaySource(scene);
                var ocr = new ObservedOcr();
                var muted = new MutedSpeech(localVoices[0]);
                var check = new SampleCheck(Sample, ocr, muted, Console.WriteLine);
                var defaults = new Settings(key => null);
                var reader = new OverlayReader(source, check, check, defaults);
                using (var stop = new CancellationTokenSource(90000))
                {
                    var watching = reader.WatchAsync(check, stop.Token);
                    try
                    {
                        for (int turn = 1; turn <= 3; turn++)
                        {
                            var label = turn == 2 ? "display 1" : "display 2";
                            Until(watching, () => check.Completed >= turn, label + " completion");
                            int reads = check.Reads;
                            Until(watching, () => check.Reads >= reads + 2, label + " stationary");
                            Tests.Check(check.Starts == turn && check.Matches == check.Reads, label + " once, exact");
                            Console.WriteLine("PASS  {0} turn {1}  {2}", label, turn, check.Summary());
                            if (turn == 3) break;
                            var current = turn == 1 ? second : first;
                            var next = turn == 1 ? first : second;
                            current.Dispatch(() => current.card.IsVisible = false);
                            Until(watching, () => check.State == Detection.LayerReady, "both empty");
                            next.Dispatch(() => next.card.IsVisible = true);
                        }

                        first.Dispatch(() => first.card.IsVisible = true);
                        Until(watching, () => check.State == Detection.Ambiguous, "ambiguous layers");
                        int before = check.Reads;
                        Thread.Sleep(1450);
                        Tests.Check(check.Reads == before && check.Starts == 3, "no OCR when both are occupied");
                        first.Dispatch(() => first.card.IsVisible = false);
                        Until(watching, () => check.Reads >= before + 4, "recover original display");
                        Tests.Check(check.Starts == 3 && check.Matches == check.Reads, "no replay on recovery");
                        Console.WriteLine("PASS  recovered same layer  " + check.Summary());
                        second.Dispatch(() => second.card.IsVisible = false);
                        Until(watching, () => check.State == Detection.LayerReady, "blank after recovery");

                        first.Dispatch(() => first.card.IsVisible = true);
                        Until(watching, () => muted.Playing == 4, "fourth playback started");
                        second.Dispatch(() => second.card.IsVisible = true);
                        Until(watching, () => check.State == Detection.Ambiguous && check.Canceled == 1,
                            "second layer interrupts real muted player");
                        Tests.Check(check.Completed == 3 && check.Failed == 0 && check.Matches == check.Reads,
                            "interruption is not completion");
                        Console.WriteLine("PASS  interrupted  " + check.Summary());
                        first.Dispatch(() => first.card.IsVisible = false);
                        second.Dispatch(() => second.card.IsVisible = false);
                        Until(watching, () => check.State == Detection.LayerReady, "clear all after interruption");
                        first.Dispatch(() => first.card.IsVisible = true);
                        Until(watching, () => check.Completed == 4, "same display retries interrupted utterance");
                        int restored = check.Reads;
                        Until(watching, () => check.Reads >= restored + 3, "no replay after recovery");
                        Tests.Check(check.Starts == 5 && check.Canceled == 1 && check.Failed == 0,
                            "cancel, restore on the same display, then deduplicate");
                        Console.WriteLine("PASS  same-display recovery  " + check.Summary());
                        first.Dispatch(() => first.card.IsVisible = false);
                        Until(watching, () => check.State == Detection.LayerReady, "clear after recovery");
                    }
                    finally
                    {
                        stop.Cancel();
                        Tests.Canceled(watching).GetAwaiter().GetResult();
                    }
                }
                muted.VerifyCounts(4, 1);
                Tests.Check(streams.Count == 2 && streams.TrueForAll(c => c.IsClosed), "one session per display");
                var desktop = voices.FirstOrDefault(v => v.Engine == "sapi");
                if (desktop != null) MutedSpeech.Desktop(desktop, ocr.Latest);

                // Independent of the exact-match verifier. Draw a different
                // sentence, then append another using the ordinary tracker.
                string[] places = { "公园", "书店" };
                string[] ordinals = { "一", "二" };
                string[] parts = places.Select((place, i) => "第" + ordinals[i] + "站是" + place + "。").ToArray();
                string full = String.Concat(parts);
                first.Dispatch(() => first.DrawCard(parts[0]));
                var outputs = parts.Select((s, i) => new MutedSpeech(localVoices[(i + 1) % localVoices.Length])).ToArray();
                var increments = new Increments(outputs);
                var nextReader = new OverlayReader(source, ocr, increments, defaults);
                using (var stop = new CancellationTokenSource(45000))
                {
                    var watching = nextReader.WatchAsync(increments, stop.Token);
                    try
                    {
                        Until(watching, () => Volatile.Read(ref increments.Completed) == 1, "new sentence");
                        Tests.Check(ocr.Latest == parts[0], "new sentence OCR");
                        first.Dispatch(() => first.DrawCard(full));
                        Until(watching, () => Volatile.Read(ref increments.Completed) == 2, "append only");
                        int count = Volatile.Read(ref ocr.Count);
                        Until(watching, () => Volatile.Read(ref ocr.Count) >= count + 3, "repeated final frame");
                        Tests.Check(ocr.Latest == full, "full appended OCR");
                    }
                    finally
                    {
                        stop.Cancel();
                        Tests.Canceled(watching).GetAwaiter().GetResult();
                    }
                }
                Tests.Check(increments.Segments.SequenceEqual(parts), "append output matches exact increments");
                foreach (var output in outputs) output.VerifyCounts(1, 0);
                Tests.Check(streams.Count == 4 && streams.TrueForAll(c => c.IsClosed), "release after restart");
                // A real, nonempty result must be rejected even if it differs
                // from a supplied test sentence by only one punctuation mark.
                var mismatch = new SampleCheck(full.TrimEnd('。'), ocr, muted, s => { });
                try
                {
                    Tests.Check(SpinWait.SpinUntil(() =>
                    {
                        using (var frame = source.Next())
                        {
                            if (frame == null) return false;
                            Tests.Check(mismatch.Read(frame) == null && ocr.Latest == full &&
                                mismatch.Matches == 0 && mismatch.Starts == 0, "reject punctuation mismatch");
                            return true;
                        }
                    }, 4000), "nonmatching synthetic sample");
                }
                finally { source.EndWatch(); }
                Tests.Check(streams.TrueForAll(c => c.IsClosed), "negative test released");
                Console.WriteLine("PASS  mismatched punctuation blocked before speech");
                Console.WriteLine("PASS  local muted playback, exact text, switches, cancellation, release and increments");
            }
            finally
            {
                try { second.Shutdown(); }
                finally { first.Shutdown(); }
            }
        }

        private static void Until(Task watching, Func<bool> completed, string message)
        {
            bool ready = SpinWait.SpinUntil(() => watching.IsCompleted || completed(), 15000);
            if (watching.IsCompleted) watching.GetAwaiter().GetResult();
            Tests.Check(ready && !watching.IsCompleted, message);
        }
    }
}
#endif

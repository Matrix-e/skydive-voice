using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace SkydiveVoice
{
    // No real clock or native window provider. One poll advances 650 ms,
    // independent of the machine's speed and graphics hardware.
    internal static class RecoveryTests
    {
        internal sealed class Moving : IOverlayLayer
        {
            private int reads;
            public bool Closed;
            public LayerState Refresh(out Rectangle region)
            {
                Tests.Check(!Closed, "closed stream must not be read");
                region = new Rectangle(80 + reads++ % 2, 100, 280, 40);
                return LayerState.Caption;
            }
            public Bitmap CopyCaption() { throw new Exception("unstable crop reached OCR"); }
            public void Dispose() { Closed = true; }
        }

        private sealed class TransferTimeout : IOverlayLayer
        {
            public LayerState Refresh(out Rectangle region) { throw new TimeoutException(); }
            public Bitmap CopyCaption() { throw new Exception("timed out frame reached OCR"); }
            public void Dispose() { }
        }

        private static IOverlayLayer Layer(LayerState state)
        {
            return new DisplayTests.Layer { State = state };
        }

        private static void Poll(OverlaySource source, Detection expected)
        {
            using (var image = source.Next())
            {
                Tests.Check(source.Status == expected, "expected " + expected + " actual " + source.Status);
                if (expected == Detection.Found)
                    Tests.Check(image != null && source.Confirm(), "fresh confirmation");
                else Tests.Check(image == null && !source.Confirm() && source.Identity == 0, "fail closed");
            }
        }

        private static void Transient(string failure, Func<IOverlayLayer> initial, int firstFound)
        {
            var scene = new DisplayScene();
            long now = 0;
            int firstOpens = 0, secondOpens = 0;
            scene.Factory = c =>
            {
                if (c == scene.First) { firstOpens++; return Layer(LayerState.Empty); }
                return ++secondOpens == 1 ? initial() : Layer(LayerState.Caption);
            };
            var source = new OverlaySource(scene, () => now);
            var states = new List<Detection>();
            try
            {
                for (int poll = 0; poll < 22; poll++, now += 650)
                {
                    using (var image = source.Next())
                    {
                        if (states.Count == 0 || states.Last() != source.Status) states.Add(source.Status);
                        if (now < firstFound)
                        {
                            Tests.Check(image == null && !source.Confirm(), "early acceptance " + failure);
                            continue;
                        }
                        Tests.Check(image != null && source.Confirm(), "failed to recover " + failure);
                    }
                }
                Tests.Check(firstOpens == 1 && secondOpens == 2, "recreate only one slot " + failure);
                Console.WriteLine("PASS  {0}: {1}; first confirmed at simulated {2} ms; opens 1+2",
                    failure, String.Join(" -> ", states), firstFound);
            }
            finally { source.EndWatch(); }
        }

        private static void Trust()
        {
            var scene = new DisplayScene();
            long now = 0;
            scene.Factory = c => Layer(c == scene.First ? LayerState.Empty : LayerState.Caption);
            var source = new OverlaySource(scene, () => now);
            scene.First.HasTitle = true;
            for (int i = 0; i < 22; i++, now += 650) Poll(source, Detection.Unconfirmed);
            scene.First.HasTitle = false;
            scene.Tool.Bounds = new Rectangle(-26, 140, 52, 52);
            for (int i = 0; i < 22; i++, now += 650) Poll(source, Detection.LayoutUnknown);
            Tests.Check(scene.Opens == 0, "metadata invalid for 44 cycles, no frame requested");
            scene.Tool = null;
            Poll(source, Detection.CheckingLayout);
            Tests.Check(scene.Opens == 0, "no capture on the first valid layout sample");
            now += 100;
            Poll(source, Detection.Found);
            scene.Detached = true;
            Tests.Check(!source.Confirm() && source.Status == Detection.SetChanged, "withdraw changed set");
            scene.Detached = false;
            Poll(source, Detection.Found);
            source.EndWatch();
            Console.WriteLine("PASS  22 identity and 22 layout rejections with zero opens; two valid layout checks to resume");
        }

        private static void Backoff()
        {
            long now = 0;
            var scene = new DisplayScene();
            var calls = new List<long>();
            scene.Factory = c =>
            {
                if (c == scene.First) return Layer(LayerState.Empty);
                calls.Add(now);
                return null;
            };
            var source = new OverlaySource(scene, () => now);
            for (; now <= 92000; now += 100) Poll(source, Detection.Retrying);
            Tests.Check(calls.SequenceEqual(new long[] { 0, 1000, 3000, 7000, 15000, 31000, 61000, 91000 }),
                "exponential retry throttling");
            scene.First.Package = "Unknown";
            now += 60000;
            Poll(source, Detection.Unconfirmed);
            Tests.Check(calls.Count == 8, "identity check must precede retry");
            source.EndWatch();

            scene = new DisplayScene();
            scene.Factory = c => c == scene.First ? Layer(LayerState.Empty) : new Moving();
            source = new OverlaySource(scene, () => now);
            for (int i = 0; i < 60; i++, now += 650)
            {
                using (var frame = source.Next())
                    Tests.Check(frame == null && (source.Status == Detection.RegionChanged ||
                        source.Status == Detection.Retrying), "never accept a moving crop");
            }
            Tests.Check(scene.Opens <= 7, "no reconnect loop during sustained movement");
            source.EndWatch();
            Console.WriteLine("PASS  backoff capped at 30s; persistent movement and expired identity stay silent");
        }

        private static void Denial(Func<IOverlayLayer> denied)
        {
            long now = 0;
            int tries = 0;
            var scene = new DisplayScene();
            scene.Factory = c =>
            {
                if (c == scene.First) return Layer(LayerState.Empty);
                return ++tries == 1 ? denied() : Layer(LayerState.Caption);
            };
            var source = new OverlaySource(scene, () => now);
            Poll(source, Detection.Unsupported);
            scene.First.HasTitle = true;
            Poll(source, Detection.Unconfirmed);
            scene.First.HasTitle = false;
            for (int i = 0; i < 10; i++, now += 60000) Poll(source, Detection.Unsupported);
            Tests.Check(tries == 1, "denied session must not reopen automatically");
            source.EndWatch();
            Poll(source, Detection.Found);
            source.EndWatch();
        }

        public static void Run()
        {
            Trust();
            Transient("crop drift", () => new Moving(), 2600);
            Transient("null open", () => null, 1300);
            Transient("initial frame timeout", () => Layer(LayerState.Pending), 5850);
            Transient("lost stream", () => Layer(LayerState.Unavailable), 1300);
            Transient("transfer timeout", () => new TransferTimeout(), 1300);
            Backoff();
            Denial(() => { throw new UnauthorizedAccessException(); });
            Denial(() => { throw new NotSupportedException(); });
            Denial(() => { throw new OperationCanceledException(); });
            Denial(() => Layer(LayerState.Denied));
            Console.WriteLine("PASS  no automatic reopen after access denial, unsupported, cancellation or OS close");
        }
    }
}

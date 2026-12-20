using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SkydiveVoice
{
    // Entirely synthetic topology. The second display has a negative origin
    // and a different vertical alignment. Never enumerate desktop windows.
    internal sealed class DisplayScene : IOverlayWindows
    {
        public static OverlayCandidate Canvas(int id, Rectangle bounds)
        {
            return new OverlayCandidate {
                Handle = (IntPtr)id, Process = 42, Visible = true,
                Package = "OpenAI.Codex_2p2nqsd0c76g0", ClassName = "OpenAI.Skydive.Overlay",
                Style = unchecked((int)0x94000000), Extended = 0x082800A8, Bounds = bounds
            };
        }

        public readonly OverlayCandidate First = Canvas(10, new Rectangle(0, 0, 960, 540));
        public readonly OverlayCandidate Second = Canvas(11, new Rectangle(-960, -100, 960, 540));
        public OverlayCandidate Tool = Canvas(12, new Rectangle(600, 450, 52, 52));
        public bool Reverse, Detached;
        public bool NoDisplayMatch { get; set; }
        public int Opens;
        public Func<OverlayCandidate, IOverlayLayer> Factory;

        public IEnumerable<OverlayCandidate> Candidates()
        {
            if (Tool != null) yield return Tool;
            if (Reverse && !Detached) yield return Second;
            yield return First;
            if (!Reverse && !Detached) yield return Second;
        }

        public bool IsDisplay(Rectangle r)
        {
            return !NoDisplayMatch && (r == First.Bounds || (!Detached && r == Second.Bounds));
        }

        public bool OnScreen(Rectangle r)
        {
            return First.Bounds.Contains(r) || (!Detached && Second.Bounds.Contains(r));
        }

        public IOverlayLayer Open(OverlayCandidate target)
        {
            Tests.Check(target == First || target == Second, "never open an auxiliary layer");
            Opens++;
            return Factory(target);
        }
    }

    internal static class DisplayTests
    {
        internal sealed class Layer : IOverlayLayer
        {
            public volatile LayerState State;
            public int Copies;
            public bool Closed;
            public LayerState Refresh(out Rectangle crop)
            {
                Tests.Check(!Closed, "reading a released display");
                var state = State;
                crop = state == LayerState.Caption ? new Rectangle(95, 42, 291, 43) : Rectangle.Empty;
                return state;
            }
            public Bitmap CopyCaption()
            {
                Copies++;
                return new Bitmap(291, 43);
            }
            public void Dispose() { Closed = true; }
        }

        private static void Expect(OverlaySource source, Detection expected)
        {
            using (var caption = source.Next())
            {
                Tests.Check(source.Status == expected && (caption != null) == (expected == Detection.Found),
                    "dual display expected " + expected + ", got " + source.Status);
                if (caption == null) Tests.Check(!source.Confirm() && source.Identity == 0, "silent, no stale selection");
            }
        }

        public static void Run()
        {
            var scene = new DisplayScene();
            var first = new Layer { State = LayerState.Caption };
            var second = new Layer { State = LayerState.Pending };
            scene.Factory = target => target == scene.First ? first : second;
            var source = new OverlaySource(scene);
            Expect(source, Detection.Pending);
            second.State = LayerState.Unclear;
            Expect(source, Detection.Unclear);
            second.State = LayerState.Caption;
            Expect(source, Detection.Ambiguous);
            Tests.Check(first.Copies + second.Copies == 0, "no ambiguous input passed to OCR");
            second.State = LayerState.Empty;
            Expect(source, Detection.Found);
            long initial = source.Identity;
            scene.Reverse = true;
            scene.Tool = null;
            Expect(source, Detection.Found);
            Tests.Check(initial == source.Identity && first.Copies == 2 && second.Copies == 0,
                "z-order and auxiliary changes preserve identity");
            second.State = LayerState.Caption;
            Tests.Check(!source.Confirm() && source.Status == Detection.Ambiguous, "new content during OCR");
            first.State = LayerState.Empty;
            Expect(source, Detection.Found);
            Tests.Check(initial != source.Identity && second.Copies == 1, "switch to left-hand display");
            scene.Second.Above.Add(new Rectangle(-800, -50, 30, 12));
            Tests.Check(!source.Confirm() && source.Status == Detection.Obstructed, "late obstruction");
            Expect(source, Detection.Obstructed);
            scene.Second.Above.Clear();
            second.State = LayerState.Empty;
            Expect(source, Detection.LayerReady);
            first.State = LayerState.Caption;
            scene.Tool = DisplayScene.Canvas(12, new Rectangle(110, 45, 52, 52));
            Expect(source, Detection.Obstructed);
            scene.Tool = null;
            Expect(source, Detection.Found);
            Tests.Check(scene.Opens == 2, "one reusable capture per display");
            scene.Detached = true;
            Tests.Check(!source.Confirm() && second.Closed, "detach invalidates pending audio");
            Expect(source, Detection.Found);
            source.EndWatch();
            Tests.Check(first.Closed && second.Closed, "all displays released");

            var conflicts = new DisplayScene();
            var blocked = new OverlaySource(conflicts);
            conflicts.Second.Process++;
            Expect(blocked, Detection.Ambiguous);
            conflicts.Second.Process--;
            var bounds = conflicts.Second.Bounds;
            conflicts.Second.Bounds = conflicts.First.Bounds;
            Expect(blocked, Detection.Ambiguous);
            conflicts.Second.Bounds = bounds;
            conflicts.Tool.Bounds = new Rectangle(500, 200, 350, 90);
            Expect(blocked, Detection.LayoutUnknown);
            Tests.Check(conflicts.Opens == 0, "conflicting identity or role rejected before capture");
            conflicts.Tool = null;
            conflicts.Factory = target => target == conflicts.First ?
                new Layer { State = LayerState.Caption } : null;
            Expect(blocked, Detection.CheckingLayout);
            Expect(blocked, Detection.Retrying);
            Expect(blocked, Detection.Retrying);
            Tests.Check(conflicts.Opens == 2, "failed capture never repeatedly reopens");
            blocked.EndWatch();

            // Pixel-level evidence for empty versus unclassifiable.
            using (var pixels = new Bitmap(160, 90, PixelFormat.Format32bppPArgb))
            {
                var data = pixels.LockBits(new Rectangle(0, 0, 160, 90), ImageLockMode.ReadWrite, pixels.PixelFormat);
                try
                {
                    foreach (byte a in new byte[] { 0, 1, 47, 255 })
                    {
                        Marshal.WriteByte(data.Scan0, 3, a);
                        Rectangle area;
                        bool empty;
                        using (var image = CaptionPixels.Crop(data.Scan0, data.Stride, 160, 90, out area, out empty))
                            Tests.Check(image == null && empty == (a == 0), "alpha evidence " + a);
                    }
                }
                finally { pixels.UnlockBits(data); }
            }
            Console.WriteLine("PASS  dual display: blank, pending, unclear, switch, tool, obstruction, conflict, detach and release");
        }
    }
}

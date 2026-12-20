using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace SkydiveVoice
{
    internal static class PanelTests
    {
        // Simulate the overlay surface alone. Different RGB values under
        // alpha=0 must have no impact on extraction, including at the edges.
        internal sealed class Surface : IOverlayLayer
        {
            public Rectangle Area;
            public Bitmap Card;
            public bool Closed;
            public LayerState Refresh(out Rectangle region)
            {
                region = Area;
                return Card == null ? LayerState.Empty : LayerState.Caption;
            }
            public Bitmap CopyCaption() { return (Bitmap)Card.Clone(); }
            public void Dispose() { Closed = true; Clear(); }
            public void Clear()
            {
                if (Card != null) Card.Dispose();
                Card = null;
                Area = Rectangle.Empty;
            }

            public void Draw(string line, float size, bool dark, bool alternate, Color hidden)
            {
                Clear();
                using (var layer = new Bitmap(960, 540, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(layer))
                    using (var font = new Font("Microsoft YaHei UI", size, GraphicsUnit.Pixel))
                    {
                        g.Clear(Color.Transparent);
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        int w = (int)Math.Ceiling(size * line.Length) + 30;
                        int h = (int)Math.Ceiling(size) + 23;
                        var box = new Rectangle(alternate ? 50 : 310, alternate ? 259 : 80, w, h);
                        g.FillRectangle(dark ? Brushes.Black : Brushes.White, box);
                        g.DrawString(line, font, dark ? Brushes.White : Brushes.Black, box.Left + 10, box.Top + 8);
                    }
                    var data = layer.LockBits(new Rectangle(Point.Empty, layer.Size), ImageLockMode.ReadWrite, layer.PixelFormat);
                    try
                    {
                        // Deliberately put different colors under the
                        // transparent pixels around the card, never under ink.
                        int rgb = hidden.ToArgb() & 0xffffff;
                        var row = new int[layer.Width];
                        for (int y = 0; y < layer.Height; y++)
                        {
                            IntPtr start = IntPtr.Add(data.Scan0, y * data.Stride);
                            Marshal.Copy(start, row, 0, row.Length);
                            for (int x = 0; x < row.Length; x++)
                                if ((row[x] >> 24) == 0) row[x] = rgb;
                            Marshal.Copy(row, 0, start, row.Length);
                        }
                        Rectangle crop;
                        bool transparent;
                        Card = CaptionPixels.Crop(data.Scan0, data.Stride, layer.Width, layer.Height, out crop, out transparent);
                        Area = crop;
                        Tests.Check(Card != null && !transparent, "single compact panel");
                    }
                    finally { layer.UnlockBits(data); }
                }
            }
        }

        private sealed class Replies : ITextRecognizer
        {
            public int Calls;
            public Func<int, string> Answer;
            public string Read(Bitmap image) { return Answer(Calls++); }
        }

        public static void Guards()
        {
            // Deliberately featureless synthetic band. Test the vote rules
            // independently of the OS font renderer and installed languages.
            string line = "在河边等亻尔一起去书店。";
            string joined = "在河边等你一起去书店。";
            var replies = new Replies();
            var reader = new CaptionOcr(replies);
            using (var image = new Bitmap(260, 72, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(image))
                {
                    g.Clear(Color.White);
                    g.FillRectangle(Brushes.Black, 25, 25, 198, 18);
                }
                replies.Answer = i => i == 0 ? line : joined;
                Tests.Check(reader.Read(image) == joined && replies.Calls >= 6, "independent scale votes");
                replies.Calls = 0;
                replies.Answer = i => i > 0 && i <= 4 ? joined : line;
                Tests.Check(reader.Read(image) == line, "two scales are insufficient");
                replies.Calls = 0;
                replies.Answer = i => i == 0 ? line : joined.TrimEnd('。') + "！";
                Tests.Check(reader.Read(image) == line, "never rewrite punctuation");
                replies.Calls = 0;
                replies.Answer = i => i == 0 ? line : (i % 2 == 0 ? joined : joined.Replace('店','屋'));
                Tests.Check(reader.Read(image) == line, "conflicting alternatives");
                replies.Calls = 0;
                replies.Answer = i => i == 0 ? line : joined.Replace('河','海').Replace('店','屋');
                Tests.Check(reader.Read(image) == line, "two unrelated substitutions");
                foreach (var original in new[] { "中英文A亻尔准备", "编号8亻尔继续", "请你继续阅读。", "雨天亻尔亻尔继续", "イ尔今天出发。" })
                    Tests.Check(CaptionOcr.SplitIndex(original) == -1, "reject mixed or ambiguous input");
            }
            Console.WriteLine("PASS  component recheck: agreement, conflicts, punctuation, mixed input, unrelated changes");
        }

        private static bool Same(Bitmap a, Bitmap b)
        {
            if (a.Size != b.Size) return false;
            for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
                if (a.GetPixel(x, y) != b.GetPixel(x, y)) return false;
            return true;
        }

        public static void Run()
        {
            Guards();
            var scene = new DisplayScene();
            var first = new Surface();
            var second = new Surface();
            scene.Factory = c => c == scene.First ? first : second;
            var source = new OverlaySource(scene);
            var revised = new CaptionOcr("");
            var old = new SmallTextOcr(new WindowsOcr(""));
            int total = 0, correct = 0, previous = 0, lost = 0, target = 0, targetMatches = 0;
            string[] phrases = { CaptionTests.Reference, "在河边等你一起去书店。", "请你看一下湖面的颜色。" };
            try
            {
                foreach (float size in new[] { 14f, 16f, 18f, 56f / 3, 19f, 20f, 22f, 24f })
                {
                    int exact = 0;
                    foreach (bool dark in new[] { false, true })
                    foreach (string phrase in phrases)
                    {
                        first.Draw(phrase, size, dark, false, Color.SteelBlue);
                        second.Clear();
                        using (var a = source.Next())
                        {
                            long key = source.Identity;
                            first.Clear();
                            second.Draw(phrase, size, dark, true, Color.SandyBrown);
                            using (var b = source.Next())
                            {
                                Tests.Check(a != null && b != null && key != source.Identity && Same(a,b),
                                    "display origin, card offset and transparent RGB invariance");
                                string raw = old.Read(a), x = revised.Read(a), y = revised.Read(b);
                                Tests.Check(x == y, "same OCR across displays");
                                total++;
                                if (raw == phrase) previous++;
                                if (x == phrase) { correct++; exact++; }
                                if (raw == phrase && x != phrase) lost++;
                                if (phrase == CaptionTests.Reference) { target++; if (x == phrase) targetMatches++; }
                                if (x != phrase) Console.WriteLine("MISS  {0}px dark={1}  {2} -> {3}", size, dark, phrase, x);
                            }
                        }
                    }
                    Console.WriteLine("PAIR  {0}px  {1}/6 exact on both displays", size, exact);
                }
                foreach (char mark in "：，；。！？")
                foreach (bool dark in new[] { false, true })
                {
                    string sentence = CaptionTests.Reference.Replace('：', mark);
                    first.Clear();
                    second.Draw(sentence, 24, dark, true, Color.SandyBrown);
                    using (var card = source.Next())
                        Tests.Check(card != null && revised.Read(card) == sentence,
                            "large punctuation " + mark + " dark=" + dark);
                }
                Console.WriteLine("PASS  12 large punctuation controls, six marks on light and dark");
            }
            finally { source.EndWatch(); }
            Console.WriteLine("PANELS  {0} -> {1} of {2} exact pairs, lost={3}, reference={4}/{5}",
                previous, correct, total, lost, targetMatches, target);
            Tests.Check(first.Closed && second.Closed && lost == 0 && correct >= previous, "paired panel regression");
        }
    }
}

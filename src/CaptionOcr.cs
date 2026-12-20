using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SkydiveVoice
{
    // A second look for a narrow failure mode of small, anti-aliased Chinese
    // captions. Only the already isolated crop is available at this boundary.
    internal sealed class CaptionOcr : ITextRecognizer
    {
        private readonly ITextRecognizer windows;
        private readonly SmallTextOcr primary;
        private const string Components = "亻氵讠扌忄犭饣纟钅礻衤阝冫彳";
        private const string Marks = "，。！？：；、（）";

        public CaptionOcr(string language) : this(new WindowsOcr(language)) { }

        internal CaptionOcr(ITextRecognizer engine)
        {
            windows = engine;
            primary = new SmallTextOcr(engine);
        }

        public string Read(Bitmap image)
        {
            string first = primary.Read(image);
            if (String.IsNullOrEmpty(first) || first.Length > 48 || image.Width > 1200 || image.Height > 160)
                return first;
            int split = SplitIndex(first);
            if (split < 0) return RecheckLargeMarks(image, first);

            // Thin the anti-aliased edges at two strengths and vary sampling
            // phase. Agreement is counted by scale, never by repeated frames.
            using (var light = Adjust(image, 0.8, first.Length - 1))
            {
                if (light == null) return first;
                using (var strong = Adjust(image, 0.6, first.Length - 1))
                {
                    if (strong == null) return first;
                    var votes = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (double scale in new[] { 0.75, 1.25, 1.5, 2.0 })
                    {
                        string choice = null;
                        foreach (var input in new[] { light, strong })
                        {
                            using (var scaled = Resize(input, scale))
                            {
                                string proposal = windows.Read(scaled);
                                if (!Plausible(first, split, proposal)) continue;
                                if (choice != null && choice != proposal) { choice = null; break; }
                                choice = proposal;
                            }
                        }
                        if (choice == null) continue;
                        int count;
                        votes.TryGetValue(choice, out count);
                        votes[choice] = count + 1;
                        if (count + 1 == 3) return choice;
                    }
                }
            }
            return first;
        }

        // At larger pixel sizes a pair of dots can be recognized as one
        // low mark. Only change an existing interior punctuation cell if
        // all three reduced images agree and every other character matches.
        private string RecheckLargeMarks(Bitmap image, string line)
        {
            int anchors = 0;
            bool interior = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (Components.IndexOf(line[i]) >= 0) return line;
                if (Han(line[i])) anchors++;
                else if (Marks.IndexOf(line[i]) < 0) return line;
                else if (i > 0 && i < line.Length - 1) interior = true;
            }
            if (!interior || anchors < 3) return line;
            using (var normalized = Adjust(image, 1.0, line.Length, 22))
            {
                if (normalized == null) return line;
                string consensus = null;
                foreach (double scale in new[] { 0.75, 0.8, 0.875 })
                using (var smaller = Resize(normalized, scale))
                {
                    string candidate = windows.Read(smaller);
                    if (String.IsNullOrEmpty(candidate) || candidate.Length != line.Length || candidate == line ||
                        (consensus != null && candidate != consensus)) return line;
                    if (consensus != null) continue;
                    int changes = 0;
                    for (int i = 0; i < line.Length; i++)
                    {
                        if (line[i] == candidate[i]) continue;
                        if (++changes > 1 || i == 0 || i == line.Length - 1 ||
                            !Han(line[i-1]) || !Han(line[i+1]) ||
                            Marks.IndexOf(line[i]) < 0 || Marks.IndexOf(candidate[i]) < 0) return line;
                    }
                    consensus = candidate;
                }
                return consensus ?? line;
            }
        }

        private static bool Han(char c) { return c >= '\u4e00' && c <= '\u9fff'; }

        internal static int SplitIndex(string line)
        {
            if (String.IsNullOrEmpty(line) || line.Length < 5 || line.Length > 48) return -1;
            int index = -1;
            for (int i = 0; i < line.Length; i++)
            {
                if (Components.IndexOf(line[i]) >= 0)
                {
                    if (index >= 0 || i + 1 == line.Length || !Han(line[i + 1])) return -1;
                    index = i;
                }
                else if (!Han(line[i]) && Marks.IndexOf(line[i]) < 0) return -1;
            }
            return index;
        }

        internal static bool Plausible(string line, int split, string proposal)
        {
            if (String.IsNullOrEmpty(proposal) || proposal.Length != line.Length - 1 ||
                !Han(proposal[split]) || proposal[split] == line[split + 1]) return false;
            int anchors = 0, different = 0;
            for (int i = 0; i < proposal.Length; i++)
            {
                char ch = proposal[i];
                if (Components.IndexOf(ch) >= 0) return false;
                if (i == split) continue;
                char before = line[i < split ? i : i + 1];
                if (!Han(before)) { if (ch != before) return false; continue; }
                if (!Han(ch)) return false;
                if (ch == before) anchors++;
                else different++;
            }
            // Preserve all punctuation. Allow one further ambiguous glyph
            // only when the rest of a long line has strong agreement.
            return anchors >= 3 && (different == 0 || (different == 1 && anchors >= 7));
        }

        private static Bitmap Adjust(Bitmap image, double gamma, int cells, int minBand = 9)
        {
            int width = image.Width, height = image.Height;
            bool invert = image.GetPixel(0, 0).G < 128;
            var transform = new byte[256];
            for (int i = 0; i < transform.Length; i++)
                transform[i] = (byte)(255 * Math.Pow((invert ? 255 - i : i) / 255.0, gamma));
            int left = width, right = -1, top = height, bottom = -1;
            var result = image.Clone(new Rectangle(0, 0, width, height), PixelFormat.Format32bppRgb);
            try
            {
                var bits = result.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadWrite,
                    PixelFormat.Format32bppRgb);
                try
                {
                    var row = new byte[width * 4];
                    for (int y = 0; y < height; y++)
                    {
                        IntPtr address = IntPtr.Add(bits.Scan0, y * bits.Stride);
                        Marshal.Copy(address, row, 0, row.Length);
                        for (int x = 0; x < width; x++)
                        {
                            int offset = x * 4;
                            byte v = row[offset + 1];
                            if ((invert ? 255 - v : v) < 160)
                            {
                                left = Math.Min(left, x);
                                right = Math.Max(right, x);
                                top = Math.Min(top, y);
                                bottom = y;
                            }
                            row[offset] = row[offset + 1] = row[offset + 2] = transform[v];
                        }
                        Marshal.Copy(row, 0, address, row.Length);
                    }
                }
                finally { result.UnlockBits(bits); }
                int band = bottom - top + 1;
                double pitch = (right - left + 1) / (double)cells;
                if (band >= minBand && band <= 30 && pitch >= band * 0.85 && pitch <= band * 1.3)
                    return result;
            }
            catch { result.Dispose(); throw; }
            result.Dispose();
            return null;
        }

        private static Bitmap Resize(Bitmap image, double scale)
        {
            int width = (int)(image.Width * scale), height = (int)(image.Height * scale);
            var result = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            try
            {
                using (var g = Graphics.FromImage(result))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(image, new Rectangle(0, 0, width, height));
                }
                return result;
            }
            catch { result.Dispose(); throw; }
        }
    }
}

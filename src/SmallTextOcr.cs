using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;

namespace SkydiveVoice
{
    // Verify small, uniformly spaced Chinese labels against the locally rendered
    // font. Windows OCR remains authoritative when the pixels do not fit.
    internal sealed class SmallTextOcr : ITextRecognizer
    {
        private readonly ITextRecognizer engine;
        private readonly Dictionary<int, Glyphs> fonts = new Dictionary<int, Glyphs>();
        private const string Marks = "，。！？：；、（）";

        public SmallTextOcr(ITextRecognizer engine) { this.engine = engine; }

        public string Read(Bitmap image)
        {
            string original = engine.Read(image);
            if (String.IsNullOrWhiteSpace(original) || image.Width > 1800 || image.Height > 500 ||
                image.Width * image.Height > 500000) return original;
            // Font rendering is optional. Keep a successful system result if
            // the font, legacy code page or GDI+ surface is unavailable.
            try { return VerifyImage(image, original); }
            catch (ArgumentException) { return original; }
            catch (NotSupportedException) { return original; }
            catch (ExternalException) { return original; }
        }

        private string VerifyImage(Bitmap image, string original)
        {
            string[] lines = original.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            var pixels = new Ink(image);
            var bands = pixels.Lines();
            if (bands.Count == 1 && lines.Length > 1)
            {
                // OCR sometimes splits a single row at a punctuation mark.
                string row = String.Concat(lines);
                string verified = Verify(pixels, bands[0], row);
                return verified == row ? original : verified;
            }
            if (bands.Count != lines.Length || bands.Count > 6) return original;
            for (int i = 0; i < lines.Length; i++)
                lines[i] = Verify(pixels, bands[i], lines[i]);
            return String.Join(Environment.NewLine, lines);
        }

        private string Verify(Ink pixels, Rectangle band, string original)
        {
            if (band.Height < 9 || band.Height > 23 || original.Length < 3 || original.Length > 48)
                return original;
            var anchors = new StringBuilder();
            foreach (char c in original)
            {
                if (c >= 0x4e00 && c <= 0x9fff) anchors.Append(c);
                else if (Char.IsLetterOrDigit(c)) return original;
            }
            if (anchors.Length < 3) return original;

            // Search for the pitch and origin using only characters Windows saw.
            // Comparing whole glyphs lets the grid survive split or merged words.
            int best = 0, pitch = 0, x0 = 0, y0 = 0, length = 0;
            FontStyle face = FontStyle.Regular;
            foreach (var style in new[] { FontStyle.Regular, FontStyle.Bold })
            for (int size = Math.Max(11, band.Height - 2); size <= Math.Min(22, band.Height + 2); size++)
            {
                int count = (band.Width + size - 1) / size;
                if (Math.Abs(count - original.Length) > 3 || count < 3 || best >= anchors.Length) continue;
                var probe = new Glyphs(anchors.ToString(), size, style);
                for (int y = band.Top - probe.Top - 2; y <= band.Top - probe.Top + 2; y++)
                for (int x = band.Left - 2; x <= band.Left + 1; x++)
                {
                    int hits = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int score;
                        probe.Match(pixels, x + i * size, y, band, out score);
                        // Pixel squared error per character cell on a 0..255 scale.
                        if (score < 2100) hits++;
                    }
                    if (hits <= best) continue;
                    best = hits;
                    face = style;
                    pitch = size;
                    x0 = x;
                    y0 = y;
                    length = count;
                }
            }
            // Require three independent cell positions and at least one third
            // of the complete line to agree before consulting the larger set.
            if (best < 3 || best * 3 < length) return original;
            Glyphs font;
            int key = face == FontStyle.Regular ? pitch : -pitch;
            if (!fonts.TryGetValue(key, out font))
            {
                if (fonts.Count == 3) fonts.Clear();
                fonts.Add(key, font = new Glyphs(Alphabet(), pitch, face));
            }
            var result = new StringBuilder();
            for (int i = 0; i < length; i++)
            {
                int score;
                char match = font.Match(pixels, x0 + i * pitch, y0, band, out score);
                if (score > 2400 || match == '\0') return original;
                result.Append(match);
            }
            return result.ToString();
        }

        private static string Alphabet()
        {
            // GB 2312 level 1 and 2, with five unassigned code points skipped.
            var gb = Encoding.GetEncoding(936);
            var codes = new List<byte>();
            for (int row = 0xb0; row <= 0xf7; row++)
            for (int col = 0xa1; col <= 0xfe; col++)
            {
                if (row == 0xd7 && col > 0xf9) continue;
                codes.Add((byte)row);
                codes.Add((byte)col);
            }
            return gb.GetString(codes.ToArray()) + Marks;
        }

        private sealed class Glyphs
        {
            private readonly string chars;
            private readonly int size;
            private readonly byte[][] glyphs;
            public readonly int Top;

            public Glyphs(string chars, int size, FontStyle style)
            {
                this.chars = chars;
                this.size = size;
                int cols = Math.Min(96, chars.Length), rows = (chars.Length + cols - 1) / cols;
                glyphs = new byte[chars.Length][];
                using (var font = new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Pixel))
                using (var atlas = new Bitmap(cols * size, rows * size * 2, PixelFormat.Format32bppRgb))
                {
                    using (var g = Graphics.FromImage(atlas))
                    {
                        g.Clear(Color.White);
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        for (int i = 0; i < rows; i++)
                            g.DrawString(chars.Substring(i * cols, Math.Min(cols, chars.Length - i * cols)),
                                font, Brushes.Black, 0, i * size * 2, StringFormat.GenericTypographic);
                    }
                    var ink = new Ink(atlas);
                    Top = size;
                    for (int i = 0; i < chars.Length; i++)
                    {
                        var tile = glyphs[i] = new byte[size * size * 2];
                        for (int j = 0; j < tile.Length; j++)
                        {
                            tile[j] = ink.At(i % cols * size + j % size, i / cols * size * 2 + j / size);
                            if (tile[j] > 60) Top = Math.Min(Top, j / size);
                        }
                    }
                }
            }

            public char Match(Ink ink, int x, int y, Rectangle band, out int score)
            {
                int limit = 3000 * size * size;
                char best = '\0';
                var tile = new byte[size * size * 2];
                int peak = 0;
                for (int j = 0; j < tile.Length; j++)
                {
                    int row = y + j / size;
                    if (row < band.Top - 1 || row > band.Bottom) continue;
                    tile[j] = ink.At(x + j % size, row);
                    if (tile[j] > peak) peak = tile[j];
                }
                if (peak < 96) { score = 3000; return '\0'; }
                for (int i = 0; i < glyphs.Length; i++)
                {
                    byte[] candidate = glyphs[i];
                    int cost = 0;
                    for (int j = 0; j < tile.Length; j++)
                    {
                        int d = tile[j] - candidate[j];
                        cost += d * d;
                        if (cost >= limit) break;
                    }
                    if (cost < limit) { limit = cost; best = chars[i]; }
                }
                score = limit / (size * size);
                return best;
            }
        }

        private sealed class Ink
        {
            private readonly int width, height;
            private readonly byte[] values;
            public Ink(Bitmap image)
            {
                width = image.Width;
                height = image.Height;
                values = new byte[width * height];
                var data = image.LockBits(new Rectangle(Point.Empty, image.Size),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                var histogram = new int[256];
                try
                {
                    var row = new byte[width * 4];
                    for (int y = 0, i = 0; y < height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                        for (int x = 0; x < row.Length; x += 4)
                        {
                            byte v = row[x + 1];
                            values[i++] = v;
                            histogram[v]++;
                        }
                    }
                }
                finally { image.UnlockBits(data); }
                int bg = 0;
                for (int i = 1; i < 256; i++) if (histogram[i] > histogram[bg]) bg = i;
                int range = 48;
                for (int i = 0; i < 256; i++) if (histogram[i] > 2) range = Math.Max(range, Math.Abs(bg - i));
                for (int i = 0; i < values.Length; i++)
                    values[i] = (byte)Math.Min(255, Math.Abs(values[i] - bg) * 255 / range);
                // Remove outer strips from a contrasting background around a caption.
                // Never crop the source bitmap supplied to the Windows recognizer.
                if (width <= 1800 && height <= 500)
                {
                    for (int y = 0; y < height; y++)
                    {
                        int start = y * width, end = start + width - 1;
                        while (start < end && values[start] > 60) values[start++] = 0;
                        while (end >= start && values[end] > 60) values[end--] = 0;
                    }
                }
            }

            public byte At(int x, int y)
            {
                return x < 0 || y < 0 || x >= width || y >= height ? (byte)0 : values[y * width + x];
            }

            public List<Rectangle> Lines()
            {
                var bands = new List<Rectangle>();
                int start = -1, left = width, right = 0;
                for (int y = 0; y <= height; y++)
                {
                    bool ink = false;
                    for (int x = 0; x < width; x++)
                        if (At(x, y) > 60)
                        {
                            ink = true;
                            left = Math.Min(left, x);
                            right = Math.Max(right, x);
                        }
                    if (ink && start < 0) start = y;
                    if (!ink && start >= 0)
                    {
                        bands.Add(Rectangle.FromLTRB(left, start, right + 1, y));
                        start = -1;
                        left = width;
                        right = 0;
                    }
                }
                return bands;
            }
        }
    }
}

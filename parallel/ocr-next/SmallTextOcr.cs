using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SkydiveVoice
{
    // Drop-in replacement for the host's small-caption verifier. Compare whole
    // cells against local font rasters. Never infer a character from text alone.
    internal sealed class SmallTextOcr : ITextRecognizer
    {
        private readonly ITextRecognizer engine;
        private readonly Dictionary<int, Glyphs> fonts = new Dictionary<int, Glyphs>();
        private const string Marks = "，。！？：；、（）";
        private const int MaxSize = 22;

        private enum Raster { Grid, Gdi, Smooth }

        private sealed class Face
        {
            public readonly string Family;
            public readonly FontStyle Style;
            public readonly Raster Method;

            public Face(string family, Raster method = Raster.Grid, FontStyle style = FontStyle.Regular)
            {
                Family = family;
                Style = style;
                Method = method;
            }
        }

        private static readonly Face[] Faces = {
            new Face("Microsoft YaHei UI"),
            new Face("Microsoft YaHei UI", Raster.Gdi, FontStyle.Bold),
            new Face("Microsoft YaHei UI", Raster.Smooth),
            new Face("Microsoft YaHei UI", Raster.Gdi),
            new Face("SimSun"), new Face("SimHei", Raster.Gdi), new Face("DengXian")
        };

        public SmallTextOcr(ITextRecognizer engine)
        {
            if (engine == null) throw new ArgumentNullException("engine");
            this.engine = engine;
        }

        public string Read(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image");
            string original = engine.Read(image) ?? String.Empty;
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
            var pixels = new Ink(image, true);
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
            if (band.Height < 9 || band.Height > 24 || original.Length < 3 || original.Length > 64)
                return original;
            var anchors = new StringBuilder();
            var compact = new StringBuilder();
            int kana = -1;
            foreach (char c in original)
            {
                if (Char.IsWhiteSpace(c)) continue;
                if (IsHan(c)) anchors.Append(c);
                else if ((c == 'イ' || c == 'ｲ') && kana < 0) kana = compact.Length;
                else if (Char.IsLetterOrDigit(c) || c >= '\u3040' && c <= '\u30ff' ||
                    c >= '\uff61' && c <= '\uff9f' || Char.IsSurrogate(c)) return original;
                compact.Append(c);
            }
            if (compact.Length < 3 || compact.Length > 48 || anchors.Length < 2) return original;
            if (kana >= 0 && (kana + 1 >= compact.Length || !IsHan(compact[kana + 1]))) return original;

            // A two-cell caption can have just one intact anchor. In that case
            // require an explicit component and a single, position-checked join.
            int split = kana;
            if (compact.Length == 3 && split < 0)
                for (int i = 0; i < 2; i++)
                    if ("亻氵讠扌忄犭饣纟钅礻衤阝冫彳".IndexOf(compact[i]) >= 0 && IsHan(compact[i + 1]))
                        split = i;
            bool shortPair = compact.Length == 3 && split >= 0;
            if (!shortPair && anchors.Length < 3) return original;

            var fit = FindGrid(pixels, band, anchors.ToString(), compact.Length, split >= 0);
            if (fit == null || fit.Length > 48) return original;
            // Avoid constructing a complete font table when the OCR text
            // already matches the pixels of every cell, punctuation included.
            if (fit.Length == original.Length && MatchesLine(pixels, band, fit, original)) return original;
            Glyphs font;
            int key = fit.Face * 100 + fit.Pitch;
            if (!fonts.TryGetValue(key, out font))
            {
                if (fonts.Count == 4) fonts.Clear();
                fonts.Add(key, font = new Glyphs(Alphabet(), fit.Pitch, Faces[fit.Face]));
            }
            var result = new StringBuilder();
            for (int i = 0; i < fit.Length; i++)
            {
                int score;
                char match = font.Match(pixels, fit.X, fit.Y, i, band, out score);
                if (score > (shortPair ? 1500 : 2400) || match == '\0') return original;
                result.Append(match);
            }
            if (split >= 0)
            {
                // A genuine kana occupies its own position. Do not drop it unless
                // the pixels show exactly one fewer cell and all other text agrees.
                if (!IsHan(result[split]) || result[split] == compact[split + 1]) return original;
                for (int i = 0; i < result.Length; i++)
                    if (i != split && result[i] != compact[i < split ? i : i + 1]) return original;
            }
            return result.ToString();
        }

        private static bool MatchesLine(Ink pixels, Rectangle band, Grid fit, string text)
        {
            foreach (char c in text)
                if (!IsHan(c) && Marks.IndexOf(c) < 0) return false;
            var probe = new Glyphs(text, fit.Pitch, Faces[fit.Face]);
            for (int i = 0; i < text.Length; i++)
            {
                int score;
                char match = probe.Match(pixels, fit.X, fit.Y, i, band, out score);
                if (score > 100 || match != text[i]) return false;
            }
            return true;
        }

        private static bool IsHan(char c) { return c >= '\u4e00' && c <= '\u9fff'; }

        private sealed class Grid
        {
            public int Face, Pitch, X, Y, Length;
        }

        private static Grid FindGrid(Ink pixels, Rectangle band, string anchors, int chars, bool split)
        {
            Grid best = null;
            int quality = 0;
            for (int face = 0; face < Faces.Length; face++)
            for (int size = Math.Max(11, band.Height - 2); size <= Math.Min(MaxSize, band.Height + 2); size++)
            {
                var probe = new Glyphs(anchors, size, Faces[face]);
                int count = Faces[face].Method == Raster.Smooth
                    ? (int)Math.Ceiling((band.Width - 1) / probe.Advance)
                    : (band.Width + size - 1) / size;
                if (split ? count != chars - 1 : (Math.Abs(count - chars) > 3 || count < 3)) continue;
                int required = count == 2 ? 1 : Math.Max(3, (count + 2) / 3);
                for (int y = band.Top - probe.Top - 2; y <= band.Top - probe.Top + 2; y++)
                for (int x = band.Left - 2; x <= band.Left + 1; x++)
                {
                    int hits = 0, strength = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int score;
                        probe.Match(pixels, x, y, i, band, out score);
                        if (score < 2100) { hits++; strength += 2100 - score; }
                        if (hits + count - i - 1 < required ||
                            strength + (count - i - 1) * 2100 <= quality) break;
                    }
                    if (hits < required || strength <= quality) continue;
                    quality = strength;
                    best = new Grid { Face = face, Pitch = size, X = x, Y = y, Length = count };
                    if (quality >= hits * 2000 && hits * 3 >= anchors.Length * 2) return best;
                }
            }
            return best;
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
            public readonly double Advance;

            public Glyphs(string chars, int size, Face face)
            {
                this.chars = chars;
                this.size = size;
                Advance = size;
                int cols = Math.Min(96, chars.Length);
                glyphs = new byte[chars.Length][];
                Top = size;
                // Rasterize a strip at a time. GDI would otherwise copy an entire
                // multi-megabyte surface for each individual row.
                using (var font = new Font(face.Family, size, face.Style, GraphicsUnit.Pixel))
                using (var strip = new Bitmap((cols + 1) * size, size * 2, PixelFormat.Format32bppRgb))
                for (int start = 0; start < chars.Length; start += cols)
                {
                    string row = chars.Substring(start, Math.Min(cols, chars.Length - start));
                    using (var g = Graphics.FromImage(strip))
                    {
                        g.Clear(Color.White);
                        if (face.Method == Raster.Gdi)
                            TextRenderer.DrawText(g, row, font, Point.Empty, Color.Black, Color.White,
                                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        else
                        {
                            bool smooth = face.Method == Raster.Smooth;
                            g.TextRenderingHint = smooth ? TextRenderingHint.AntiAlias : TextRenderingHint.AntiAliasGridFit;
                            // Measure the advance separately from DrawString's outer padding.
                            // The typographic strip itself always uses integral cells.
                            if (smooth && start == 0)
                                Advance = (g.MeasureString(new string('\u4e00', 17), font).Width -
                                    g.MeasureString("\u4e00", font).Width) / 16;
                            g.DrawString(row, font, Brushes.Black, 0, 0, StringFormat.GenericTypographic);
                        }
                    }
                    // Edge stripping would erase the outer strokes of the
                    // first and last glyphs, especially in a two-cell probe.
                    var ink = new Ink(strip, false);
                    for (int i = 0; i < row.Length; i++)
                    {
                        var tile = glyphs[start + i] = new byte[size * size * 2];
                        for (int j = 0; j < tile.Length; j++)
                        {
                            int x = i * size + j % size, y = j / size;
                            byte value = ink.At(x, y);
                            // Fractional sampling softens strokes horizontally.
                            // Apply a matching three-tap filter to the template.
                            tile[j] = face.Method == Raster.Smooth
                                ? (byte)((ink.At(x - 1, y) + 6 * value + ink.At(x + 1, y) + 4) / 8)
                                : value;
                            if (tile[j] > 60) Top = Math.Min(Top, j / size);
                        }
                    }
                }
            }

            public char Match(Ink ink, int x, int y, int cell, Rectangle band, out int score)
            {
                // Unhinted GDI+ starts at a sixth of an em and positions glyphs
                // on a quarter-pixel grid. Resample the crop, never the input bitmap.
                int fraction = 0;
                if (Advance == size) x += cell * size;
                else
                {
                    int position = (int)Math.Round(4 * (size / 6.0 + cell * Advance));
                    x += position / 4 - size / 6;
                    fraction = position % 4;
                }
                int limit = 3000 * size * size;
                char best = '\0';
                // Scratch belongs to this frame. Cached font tables contain
                // only locally rendered glyphs and never retain caption pixels.
                byte[] tile = ink.Scratch;
                int length = size * size * 2;
                int peak = 0;
                for (int j = 0; j < length; j++)
                {
                    int row = y + j / size;
                    if (row < band.Top - 1 || row > band.Bottom) { tile[j] = 0; continue; }
                    int col = x + j % size;
                    byte value = ink.At(col, row);
                    tile[j] = fraction == 0 ? value :
                        (byte)(((4 - fraction) * value + fraction * ink.At(col + 1, row) + 2) / 4);
                    if (tile[j] > peak) peak = tile[j];
                }
                if (peak < 96) { score = 3000; return '\0'; }
                for (int i = 0; i < glyphs.Length; i++)
                {
                    byte[] candidate = glyphs[i];
                    int cost = 0;
                    for (int j = 0; j < length; j++)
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
            public readonly byte[] Scratch = new byte[MaxSize * MaxSize * 2];
            public Ink(Bitmap image, bool caption)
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
                if (caption)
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

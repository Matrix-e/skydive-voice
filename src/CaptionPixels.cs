using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SkydiveVoice
{
    // The input must be the isolated, premultiplied BGRA surface of the
    // validated overlay. Inspect alpha first. Never OCR a flattened window.
    internal static class CaptionPixels
    {
        public static Bitmap Crop(IntPtr source, int stride, int width, int height, out Rectangle crop,
            out bool transparent)
        {
            crop = Rectangle.Empty;
            transparent = false;
            if (source == IntPtr.Zero || width < 10 || height < 8 || width > 8192 || height > 4320 ||
                (long)width * height > 10000000 || stride < width * 4) return null;
            var columns = new bool[width];
            int first = -1, last = -1, left = width, right = -1, ink = 0;
            bool divided = false;
            bool hasAlpha = false;
            for (int y = 0; y < height; y++)
            {
                int start = y * stride + 3;
                bool occupied = false;
                for (int x = 0; x < width; x++)
                {
                    byte alpha = Marshal.ReadByte(source, start + 4 * x);
                    if (alpha == 0) continue;
                    hasAlpha = true;
                    if (alpha < 48) continue;
                    occupied = columns[x] = true;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    ink++;
                }
                if (!occupied) continue;
                if (first == -1) first = y;
                if ((last >= 0 && y - last > 33) || y - first >= 240 || right - left >= 1500) return null;
                if (last >= 0 && y != last + 1) divided = true;
                last = y;
            }
            // A missing frame, an unreadable panel or even faint nonzero alpha
            // must never be used as proof that a second display is empty.
            if (!hasAlpha) { transparent = true; return null; }
            if (ink < 30 || ink > (long)width * height * 9 / 10) return null;
            int gap = 0;
            for (int x = left; x <= right; x++)
            {
                gap = columns[x] ? 0 : gap + 1;
                if (gap > 64) return null;
                if (gap > 0) divided = true;
            }
            var area = Rectangle.FromLTRB(left, first, right + 1, last + 1);
            if (area.Width < 10 || area.Height < 8 || area.Width * area.Height > 300000 ||
                (area.Width == width && area.Height == height)) return null;

            // A white card needs white padding. Sparse white text on a clear
            // surface needs black padding. Ignore translucent exterior shadows.
            int bright = 0;
            // Two short, offset panels may occupy less than 65% of their joint
            // bounds. Don't let the gap turn them into "sparse lettering".
            int[] solidRows = divided ? new int[area.Width] : null;
            for (int y = first; y <= last; y++)
            {
                int adjacent = 0;
                for (int x = left; x <= right; x++)
                {
                    int p = y * stride + x * 4;
                    int alpha = Marshal.ReadByte(source, p + 3);
                    if (divided)
                    {
                        int i = x - left;
                        solidRows[i] = alpha >= 200 ? solidRows[i] + 1 : 0;
                        adjacent = solidRows[i] >= 8 ? adjacent + 1 : 0;
                        if (adjacent >= 12) return null;
                    }
                    if (alpha >= 48 && 2 * Marshal.ReadByte(source, p + 1) >= alpha) bright++;
                }
            }
            bool panel = ink * 100 > area.Width * area.Height * 65;
            if (panel && (divided || bright < 8 || ink - bright < 8)) return null;
            bool white = panel == (bright * 2 > ink);
            const int margin = 16;
            var result = new Bitmap(area.Width + margin * 2, area.Height + margin * 2, PixelFormat.Format32bppRgb);
            try
            {
                using (var g = Graphics.FromImage(result)) g.Clear(white ? Color.White : Color.Black);
                var dest = result.LockBits(new Rectangle(margin, margin, area.Width, area.Height),
                    ImageLockMode.WriteOnly, result.PixelFormat);
                try
                {
                    var line = new byte[area.Width * 4];
                    for (int y = 0; y < area.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(source, (y + first) * stride + left * 4), line, 0, line.Length);
                        for (int i = 0; i < line.Length; i += 4)
                        {
                            int a = line[i + 3];
                            for (int channel = i; channel < i + 3; channel++)
                            {
                                if (panel && a < 200) line[channel] = (byte)(white ? 255 : 0);
                                else if (white) line[channel] = (byte)Math.Min(255, line[channel] + 255 - a);
                            }
                            line[i + 3] = 255;
                        }
                        Marshal.Copy(line, 0, IntPtr.Add(dest.Scan0, y * dest.Stride), line.Length);
                    }
                }
                finally { result.UnlockBits(dest); }
                crop = area;
                return result;
            }
            catch { result.Dispose(); throw; }
        }
    }
}

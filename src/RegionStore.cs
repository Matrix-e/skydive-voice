using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SkydiveVoice
{
    // Only numeric screen bounds and the rectangle are stored next to the portable app.
    internal sealed class RegionStore
    {
        private readonly string path;
        private readonly Func<string> layout;

        public RegionStore(string path, Func<string> layout)
        {
            this.path = path;
            this.layout = layout;
        }

        public static RegionStore Local()
        {
            return new RegionStore(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SkydiveVoice.region"),
                () => String.Join("|", Screen.AllScreens.Select(s => Format(s.Bounds)).OrderBy(s => s)));
        }

        private static string Format(Rectangle r)
        {
            return String.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}", r.X, r.Y, r.Width, r.Height);
        }

        public Rectangle Load()
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > 4096) return Rectangle.Empty;
                var lines = File.ReadAllLines(path);
                if (lines.Length != 2 || lines[0] != layout()) return Rectangle.Empty;
                var fields = lines[1].Split(',');
                if (fields.Length != 4) return Rectangle.Empty;
                int[] n = new int[4];
                for (int i = 0; i < n.Length; i++)
                    if (!Int32.TryParse(fields[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i]))
                        return Rectangle.Empty;
                var area = new Rectangle(n[0], n[1], n[2], n[3]);
                if (ScreenArea.Problem(area, SystemInformation.VirtualScreen) == null &&
                    Screen.AllScreens.Any(screen => screen.Bounds.IntersectsWith(area))) return area;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return Rectangle.Empty;
        }

        public bool Save(Rectangle area)
        {
            try
            {
                if (area.IsEmpty) File.Delete(path);
                else File.WriteAllLines(path, new[] { layout(), Format(area) });
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal static class ScreenArea
    {
        public static Rectangle Between(Point a, Point b, Rectangle desktop)
        {
            return Rectangle.Intersect(desktop, Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        }

        public static string Problem(Rectangle area, Rectangle desktop)
        {
            if (area.Width < 24 || area.Height < 16) return "选区太小，请重新框选一段文字。";
            if (area.Left < desktop.Left || area.Top < desktop.Top ||
                (long)area.X + area.Width > desktop.Right || (long)area.Y + area.Height > desktop.Bottom)
                return "屏幕范围已变化，请重新框选。";
            if (area.Width > 8000 || area.Height > 8000 || (long)area.Width * area.Height > 5000000)
                return "选区太大，请只框住回复文字。";
            return null;
        }

        public static Bitmap Capture(Rectangle area)
        {
            string problem = Problem(area, SystemInformation.VirtualScreen);
            if (problem != null) throw new InvalidOperationException(problem);
            var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            try
            {
                using (var g = Graphics.FromImage(image))
                    g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                return image;
            }
            catch (Exception ex)
            {
                image.Dispose();
                throw new InvalidOperationException("无法读取此区域，请检查屏幕状态并重新框选。", ex);
            }
        }

        public static Bitmap Sample()
        {
            var image = new Bitmap(560, 92, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(image))
            using (var font = new Font("Microsoft YaHei", 32, GraphicsUnit.Pixel))
            {
                g.Clear(Color.White);
                g.DrawString("你好，欢迎使用屏幕朗读。", font, Brushes.Black, 24, 20);
            }
            return image;
        }
    }

    // This click-through outline only paints a border and never reads screen pixels.
    internal sealed class RegionOutline : Form
    {
        private readonly Timer timer = new Timer { Interval = 1800 };

        public RegionOutline(Rectangle area)
        {
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.FromArgb(5, 202, 138);
            TopMost = true;
            ShowInTaskbar = false;
            Bounds = Rectangle.Inflate(area, 3, 3);
            var ring = new Region(ClientRectangle);
            ring.Exclude(new Rectangle(3, 3, area.Width, area.Height));
            Region = ring;
            timer.Tick += (s, e) => Close();
            timer.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x08000000 | 0x20; // WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                return p;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    // A translucent color overlay. No desktop pixels are copied during selection.
    internal sealed class RegionPicker : Form
    {
        private readonly Rectangle desktop = SystemInformation.VirtualScreen;
        private Point start;
        private bool dragging;
        public Rectangle Selection { get; private set; }

        public RegionPicker()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
            Opacity = 0.46;
            Cursor = Cursors.Cross;
            DoubleBuffered = true;
            KeyPreview = true;
            Text = "拖动框选文字，Esc 取消";
            Bounds = desktop;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = desktop;
            Activate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel;
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) DialogResult = DialogResult.Cancel;
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            Capture = true;
            start = PointToScreen(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            Selection = ScreenArea.Between(start, PointToScreen(e.Location), desktop);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left) return;
            dragging = false;
            Capture = false;
            Selection = ScreenArea.Between(start, PointToScreen(e.Location), desktop);
            DialogResult = DialogResult.OK;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (dragging && Selection.Width > 0 && Selection.Height > 0)
            {
                var rect = RectangleToClient(Selection);
                using (var line = new Pen(Color.Aquamarine, 4))
                    e.Graphics.DrawRectangle(line, rect);
                return;
            }
            using (var font = new Font("Microsoft YaHei UI", 15, FontStyle.Bold))
            {
                foreach (Screen monitor in Screen.AllScreens)
                {
                    Rectangle banner = RectangleToClient(monitor.WorkingArea);
                    banner.Height = 96;
                    TextRenderer.DrawText(e.Graphics, "拖动框选回复文字     ·     按 Esc 或右键取消", font, banner,
                        Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }
    }
}

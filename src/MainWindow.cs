using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal sealed class MainWindow : Form
    {
        private static readonly Color Ink = Color.FromArgb(28, 47, 55);
        private static readonly Color Muted = Color.FromArgb(82, 105, 111);
        private static readonly Color Accent = Color.FromArgb(0, 111, 97);
        private static readonly Color Soft = Color.FromArgb(220, 242, 236);
        private static readonly Color Alert = Color.FromArgb(175, 55, 43);
        private readonly ScreenReader reader;
        private readonly Func<Rectangle?> choose;
        private readonly Func<Rectangle, Bitmap> capture;
        private readonly TextBox preview = new TextBox();
        private readonly ActionButton pick, listen, sample, clear, forget, locate;
        private readonly RegionStore store;
        private readonly Label state = new Label();
        private readonly float scale;
        private Rectangle area;
        private CancellationTokenSource active;
        private bool closing, demo, f8Down, covered;
        private RegionOutline outline;

        public MainWindow(ScreenReader reader) : this(reader, ChooseRegion, ScreenArea.Capture, RegionStore.Local()) { }

        internal MainWindow(ScreenReader reader, Func<Rectangle?> choose, Func<Rectangle, Bitmap> capture,
            RegionStore store = null)
        {
            this.reader = reader;
            this.choose = choose;
            this.capture = capture;
            this.store = store;
            Text = "Skydive Voice  ·  屏幕朗读";
            AutoScaleMode = AutoScaleMode.None;
            using (var graphics = CreateGraphics()) scale = graphics.DpiX / 96f;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(245, 248, 248);
            Font = UiFont(14, false);
            DoubleBuffered = KeyPreview = true;
            MinimumSize = SizeFromClientSize(new Size(Px(458), Px(418)));
            var working = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(Px(516), working.Width - Px(32)),
                Math.Min(Px(498), working.Height - Px(48)));
            ResizeRedraw = true;

            pick = ButtonFor("框选区域", PickArea);
            locate = ButtonFor("看位置", (s, e) => ShowOutline());
            forget = ButtonFor("忘记", (s, e) => Forget());
            sample = ButtonFor("试听示例", async (s, e) => await StartAsync(true));
            clear = ButtonFor("清空", (s, e) => SetText(""));
            listen = ButtonFor("开始朗读", async (s, e) =>
            {
                if (active == null) await StartAsync(false);
                else Stop();
            });
            preview.Multiline = preview.ReadOnly = true;
            preview.BorderStyle = BorderStyle.None;
            preview.ScrollBars = ScrollBars.Vertical;
            preview.BackColor = Color.White;
            preview.ForeColor = Ink;
            preview.Font = UiFont(17, false);
            preview.AccessibleName = "识别预览";
            preview.Visible = false;
            state.TextAlign = ContentAlignment.MiddleLeft;
            state.AutoEllipsis = true;
            state.Font = UiFont(13, false);
            Controls.AddRange(new Control[] { preview, state });
            if (store != null) area = store.Load();
            SetState(area.IsEmpty ? "只需框选一次。下次打开可直接开始朗读。" :
                "已恢复上次选区。确认位置后，点击开始或按 F8。");
            Shown += (s, e) =>
            {
                if (area.IsEmpty) return;
                MoveAside();
                listen.Focus();
            };
            UpdateButtons();
            Arrange();
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F8 && e.Modifiers == Keys.None)
                {
                    e.Handled = true;
                    if (!f8Down && listen.Enabled) listen.PerformClick();
                    f8Down = true;
                }
                if (e.KeyCode == Keys.Escape && active != null)
                {
                    e.SuppressKeyPress = true;
                    Stop();
                }
            };
            KeyUp += (s, e) => { if (e.KeyCode == Keys.F8) f8Down = false; };
            Deactivate += (s, e) => f8Down = false;
        }

        private int Px(int n) { return (int)Math.Round(n * scale); }
        private Font UiFont(int size, bool bold)
        {
            return new Font("Microsoft YaHei UI", Px(size), bold ? FontStyle.Bold : FontStyle.Regular,
                GraphicsUnit.Pixel);
        }

        private ActionButton ButtonFor(string label, EventHandler click)
        {
            var button = new ActionButton { Text = label, Font = UiFont(14, true) };
            button.Click += click;
            Controls.Add(button);
            return button;
        }

        private void Arrange()
        {
            int w = ClientSize.Width, h = ClientSize.Height;
            pick.SetBounds(w - Px(127), Px(93), Px(102), Px(40));
            locate.SetBounds(w - Px(206), Px(94), Px(74), Px(38));
            forget.SetBounds(w - Px(268), Px(94), Px(58), Px(38));
            sample.SetBounds(w - Px(127), Px(154), Px(102), Px(32));
            clear.SetBounds(w - Px(197), Px(154), Px(61), Px(32));
            preview.SetBounds(Px(40), Px(212), w - Px(80), h - Px(344));
            state.SetBounds(Px(26), h - Px(112), w - Px(52), Px(38));
            listen.SetBounds(Px(25), h - Px(70), w - Px(50), Px(48));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (listen != null && WindowState != FormWindowState.Minimized) Arrange();
        }

        private void SetState(string text, bool error = false)
        {
            state.Text = text;
            state.ForeColor = error ? Alert : Muted;
        }

        private void SetText(string text)
        {
            if (preview.Text == text) return;
            preview.Text = text;
            preview.Visible = text.Length != 0;
            clear.Enabled = active == null && text.Length != 0;
            if (text.Length != 0)
            {
                preview.SelectionStart = text.Length;
                preview.ScrollToCaret();
            }
            Invalidate();
        }

        private void UpdateButtons()
        {
            bool busy = active != null;
            Text = busy ? (demo ? "Skydive Voice  ·  试听中" : "Skydive Voice  ·  朗读中") :
                "Skydive Voice  ·  屏幕朗读";
            pick.Enabled = sample.Enabled = !busy;
            pick.Text = area.IsEmpty ? "框选区域" : "重新框选";
            locate.Visible = forget.Visible = !area.IsEmpty;
            locate.Enabled = forget.Enabled = !busy;
            clear.Enabled = !busy && preview.TextLength > 0;
            listen.Enabled = busy ? !active.IsCancellationRequested : !area.IsEmpty;
            listen.Text = !busy ? "开始朗读" : active.IsCancellationRequested ? "正在停止…" :
                demo ? "停止试听" : "停止朗读";
            listen.Fill = busy ? Alert : Accent;
            listen.ForeColor = Color.White;
            pick.Fill = area.IsEmpty ? Accent : Soft;
            pick.ForeColor = area.IsEmpty ? Color.White : Accent;
            sample.Fill = clear.Fill = locate.Fill = forget.Fill = BackColor;
            sample.ForeColor = clear.ForeColor = locate.ForeColor = Accent;
            forget.ForeColor = Muted;
            Invalidate(true);
        }

        private void HideOutline()
        {
            if (outline != null && !outline.IsDisposed) outline.Close();
            outline = null;
        }

        private void ShowOutline()
        {
            if (active != null || area.IsEmpty) return;
            HideOutline();
            MoveAside();
            outline = new RegionOutline(area);
            outline.Show(this);
            SetState("绿色边框标出选区。位置有变化时，请重新框选。");
        }

        private void Forget()
        {
            if (active != null) return;
            HideOutline();
            area = Rectangle.Empty;
            SetText("");
            bool forgotten = store == null || store.Save(area);
            SetState(forgotten ? "已忘记选区。重新框选后才能开始。" :
                "无法删除坐标文件。请检查 SkydiveVoice.region 的写入权限。", !forgotten);
            UpdateButtons();
        }

        private static Rectangle? ChooseRegion()
        {
            using (var picker = new RegionPicker())
            {
                if (picker.ShowDialog() != DialogResult.OK) return null;
                return picker.Selection;
            }
        }

        private void PickArea(object sender, EventArgs args)
        {
            if (active != null) return;
            HideOutline();
            Hide();
            try
            {
                Rectangle? selection = choose();
                if (!selection.HasValue) return;
                string error = ScreenArea.Problem(selection.Value, SystemInformation.VirtualScreen);
                if (error != null) { SetState(error, true); return; }
                area = selection.Value;
                SetText("");
                MoveAside();
                bool saved = store == null || store.Save(area);
                SetState(!saved ? "选区仅本次有效，无法写入坐标文件。" :
                    Bounds.IntersectsWith(area) ? "请把本窗口移出选区，或开始后将它最小化。" :
                    "已记住选区。点击开始或按 F8 朗读。", !saved);
            }
            catch (Exception error) { SetState("框选失败。" + error.Message, true); }
            finally
            {
                Show();
                Activate();
                UpdateButtons();
                if (!area.IsEmpty) listen.Focus();
            }
        }

        private void MoveAside()
        {
            if (!Bounds.IntersectsWith(area)) return;
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            foreach (var screen in Screen.AllScreens)
            {
                var box = screen.WorkingArea;
                foreach (int x in new[] { box.Right - Width, box.Left })
                foreach (int y in new[] { box.Top, box.Bottom - Height })
                {
                    var target = new Rectangle(x, y, Width, Height);
                    if (!box.Contains(target) || target.IntersectsWith(area)) continue;
                    Location = target.Location;
                    return;
                }
            }
        }

        private bool Covered()
        {
            return WindowState != FormWindowState.Minimized && Bounds.IntersectsWith(area);
        }

        private async Task StartAsync(bool isDemo)
        {
            if (active != null || (!isDemo && area.IsEmpty)) return;
            HideOutline();
            if (!isDemo) MoveAside();
            active = new CancellationTokenSource();
            demo = isDemo;
            UpdateButtons();
            SetText("");
            try
            {
                if (isDemo)
                {
                    SetState("正在识别并朗读内置示例，不读取屏幕。");
                    await reader.PreviewAsync(ScreenArea.Sample, SetText, active.Token);
                    SetState("试听结束。示例来自内置图片。");
                }
                else
                {
                    Rectangle target = area;
                    await reader.WatchAsync(() => capture(target), Covered, SetText,
                        blocked =>
                        {
                            if (covered != blocked) { covered = blocked; Invalidate(); }
                            SetState(blocked ? "采集暂停，请移开本窗口或将它最小化。" :
                                "最小化后继续朗读。在本窗口按 F8 或 Esc 停止。", blocked);
                        }, active.Token);
                }
            }
            catch (OperationCanceledException)
            {
                if (isDemo) SetState("试听已停止。");
                else if (!area.IsEmpty) SetState("已停止。再次开始时会重新朗读当前画面。");
            }
            catch (Exception error) { SetState(error.Message, true); }
            finally
            {
                active.Dispose();
                active = null;
                covered = false;
                UpdateButtons();
                if (closing) Close();
            }
        }

        private void Stop()
        {
            if (active == null || active.IsCancellationRequested) return;
            active.Cancel();
            UpdateButtons();
        }

        protected override void WndProc(ref Message message)
        {
            // A display mode change can put unrelated content at the old coordinates.
            const int DisplayChange = 0x007e;
            if (message.Msg == DisplayChange && !area.IsEmpty)
            {
                area = Rectangle.Empty;
                HideOutline();
                if (store != null) store.Save(area);
                Stop();
                SetText("");
                SetState("显示设置已变化，请重新框选。", true);
                UpdateButtons();
            }
            base.WndProc(ref message);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (active != null)
            {
                closing = true;
                e.Cancel = true;
                Stop();
            }
            base.OnFormClosing(e);
        }

        private void Draw(Graphics g, string text, Rectangle bounds, int size, Color color, bool bold = false,
            bool centered = false)
        {
            using (var font = UiFont(size, bold))
                TextRenderer.DrawText(g, text, font, bounds, color, TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
                    (centered ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int w = ClientSize.Width, h = ClientSize.Height;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PaintTile(g, new Rectangle(Px(25), Px(23), Px(40), Px(40)), Accent, Px(12));
            using (var pen = new Pen(Color.White, Px(3)))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                int[] bars = { 3, 8, 12, 6, 3 };
                for (int i = 0; i < bars.Length; i++)
                    g.DrawLine(pen, Px(35 + 5 * i), Px(43 - bars[i]), Px(35 + 5 * i), Px(43 + bars[i]));
            }
            Draw(g, "Skydive Voice", new Rectangle(Px(74), Px(17), w - Px(228), Px(49)), 23, Ink, true);
            Rectangle tag = new Rectangle(w - Px(140), Px(27), Px(115), Px(30));
            PaintTile(g, tag, Soft, Px(15));
            string mode = active == null ? "本地  ·  未启动" :
                demo ? "试听中" : covered ? "采集暂停" : "正在朗读";
            Draw(g, mode, tag, 13, Accent, true, true);
            Draw(g, "朗读区域", new Rectangle(Px(23), Px(85), Px(150), Px(27)), 15, Ink, true);
            string description = area.IsEmpty ? "尚未选择  ·  拖动框住屏幕文字" :
                String.Format("{0} × {1} 像素", area.Width, area.Height);
            Draw(g, description, new Rectangle(Px(23), Px(111), w - Px(area.IsEmpty ? 147 : 294), Px(26)), 13, Muted);
            Draw(g, "识别预览", new Rectangle(Px(23), Px(154), Px(158), Px(32)), 15, Ink, true);
            Rectangle panel = new Rectangle(Px(25), Px(194), w - Px(50), h - Px(308));
            if (panel.Height <= 0) return;
            PaintTile(g, panel, Color.White, Px(14));
            if (preview.TextLength == 0)
            {
                int mid = panel.Top + panel.Height / 2;
                string title = active == null ? "识别出的文字会显示在这里" : "正在等待文字";
                Draw(g, title, new Rectangle(0, mid - Px(30), w, Px(30)), 16, Ink, true, true);
                Draw(g, "只读屏幕可见内容，稳定后朗读新增部分", new Rectangle(0, mid + Px(2), w, Px(28)),
                    13, Muted, false, true);
            }
        }

        private static void PaintTile(Graphics g, Rectangle rect, Color color, int radius)
        {
            int d = Math.Min(2 * radius, rect.Height);
            using (var path = new GraphicsPath())
            using (var brush = new SolidBrush(color))
            {
                path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
                path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
                path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
                path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(brush, path);
            }
        }

        private sealed class ActionButton : Button
        {
            public Color Fill;
            private bool hovered;

            public ActionButton()
            {
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
            }

            protected override void OnMouseEnter(EventArgs e) { hovered = true; base.OnMouseEnter(e); Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { hovered = false; base.OnMouseLeave(e); Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var bg = !Enabled ? Color.FromArgb(232, 238, 238) : hovered ? ControlPaint.Dark(Fill, 0.08f) : Fill;
                PaintTile(e.Graphics, ClientRectangle, bg, Height / 4);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Enabled ? ForeColor : Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -5, -5));
            }
        }
    }
}

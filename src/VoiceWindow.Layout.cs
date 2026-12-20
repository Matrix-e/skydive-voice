using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal sealed partial class VoiceWindow
    {
        private static readonly Color Ink = Color.FromArgb(27, 37, 50);
        private static readonly Color Muted = Color.FromArgb(70, 85, 101);
        private static readonly Color Accent = Color.FromArgb(15, 92, 171);
        private static readonly Color Danger = Color.FromArgb(171, 42, 43);
        private static readonly Color Amber = Color.FromArgb(151, 78, 0);
        private static readonly Color Rule = Color.FromArgb(214, 221, 229);
        private static readonly Color Footer = Color.FromArgb(245, 247, 249);
        private const int WindowWidth = 552, MarginX = 24, Body = WindowWidth - MarginX * 2;
        private readonly Dictionary<int, Font> fonts = new Dictionary<int, Font>();
        private readonly ToolTip tips = new ToolTip();
        private readonly Label status = new Label(), detail = new Label(), round = new Label(), alert = new Label();
        private readonly Label results = new Label(), pending = new Label(), rate = new Label();
        private readonly Label voiceLabel = new Label(), speedLabel = new Label();
        private readonly Label shortcuts = new Label(), trayHint = new Label();
        private readonly Label[] legends = new Label[5], counters = new Label[4], captions = new Label[4];
        private readonly ActionButton pause = new ActionButton(), stop = new ActionButton(), preview = new ActionButton();
        private enum Mark { Scan, Warning, Error, Pause, Stop, Sound }
        private Mark mark;
        private float scale;
        private int extra;
        private bool layoutReady;

        private int P(int n) { return (int)Math.Round(scale * n); }

        private Font Ui(int size, bool bold = false)
        {
            int key = P(size) * (bold ? -1 : 1);
            Font font;
            if (!fonts.TryGetValue(key, out font))
            {
                font = new Font("Microsoft YaHei UI", P(size), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                fonts.Add(key, font);
            }
            return font;
        }

        private void DisposeLayout()
        {
            tips.Dispose();
            foreach (var f in fonts.Values) f.Dispose();
            fonts.Clear();
        }

        private void LabelFor(Label label, string name, string text, ContentAlignment alignment = ContentAlignment.MiddleLeft)
        {
            label.Name = name;
            label.UseMnemonic = false;
            label.AutoEllipsis = true;
            label.TextAlign = alignment;
            label.Text = text;
            label.TabStop = false;
            Controls.Add(label);
        }

        private void AddCommand(ActionButton button, string name, int order, EventHandler click)
        {
            button.Name = name;
            button.TabIndex = order;
            button.UseMnemonic = false;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.Click += click;
            Controls.Add(button);
        }

        private void InitializeWindow()
        {
            SuspendLayout();
            Text = "Skydive Voice";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = KeyPreview = true;
            Icon = MakeIcon();

            LabelFor(status, "status", "");
            LabelFor(detail, "detail", "");
            LabelFor(round, "poll", "", ContentAlignment.MiddleRight);
            LabelFor(alert, "warning", "");
            alert.Visible = false;
            LabelFor(results, "results", "本次朗读统计");
            LabelFor(pending, "pending", "", ContentAlignment.MiddleRight);
            string[] names = { "请求", "引擎完成", "取消", "失败" };
            string[] meanings = { "已提交的朗读请求", "语音引擎已返回成功，无法确认扬声器听感",
                "已取消的朗读请求", "朗读过程中发生错误的请求" };
            for (int i = 0; i < names.Length; i++)
            {
                LabelFor(captions[i] = new Label(), "caption" + i, names[i]);
                LabelFor(counters[i] = new Label(), "total" + i, "0");
                tips.SetToolTip(counters[i], meanings[i]);
                tips.SetToolTip(captions[i], meanings[i]);
            }
            tips.SetToolTip(results, "启用或恢复监控时重新计数，试听不计入。");
            LabelFor(voiceLabel, "voiceLabel", "本地音色");
            LabelFor(speedLabel, "speedLabel", "语速");
            LabelFor(rate, "rate", "", ContentAlignment.MiddleCenter);
            string[] marks = { "慢 −10", "−5", "标准 0", "+5", "快 +10" };
            for (int i = 0; i < marks.Length; i++)
                LabelFor(legends[i] = new Label(), "tick" + i, marks[i], ContentAlignment.MiddleCenter);
            LabelFor(shortcuts, "keys", "F8  暂停或恢复       Esc  停止");
            LabelFor(trayHint, "trayHint", "最小化至托盘", ContentAlignment.MiddleRight);

            AddCommand(pause, "toggle", 0, (s, e) => Toggle());
            AddCommand(stop, "stop", 1, (s, e) => SetMode(MonitorMode.Stopped));
            stop.Text = "停止";
            AddCommand(preview, "preview", 3, (s, e) => Preview());
            pause.Primary = true;
            pause.AccessibleDescription = "F8 切换暂停和恢复。暂停保留已读记录。";
            stop.AccessibleDescription = "Esc 停止朗读并清除已读记录。";
            preview.AccessibleDescription = "只播放内置中文样例，试听期间暂停标注检测。";
            tips.SetToolTip(pause, pause.AccessibleDescription);
            tips.SetToolTip(stop, stop.AccessibleDescription);
            tips.SetToolTip(preview, preview.AccessibleDescription);

            voice.Name = "voice";
            voice.AccessibleName = "中文音色";
            voice.TabIndex = 2;
            voice.DropDownStyle = ComboBoxStyle.DropDownList;
            voice.DrawMode = DrawMode.OwnerDrawFixed;
            voice.DrawItem += DrawVoice;
            voice.DropDown += (s, e) =>
            {
                int width = voice.Width;
                foreach (string name in voice.Items)
                    width = Math.Max(width, TextRenderer.MeasureText(name, voice.Font).Width + P(40));
                voice.DropDownWidth = Math.Min(width, P(Body));
            };
            speed.Name = "speed";
            speed.AccessibleName = "语速";
            speed.TabIndex = 4;
            speed.AutoSize = false;
            speed.TickStyle = TickStyle.BottomRight;
            speed.TickFrequency = 1;
            speed.SmallChange = 1;
            speed.LargeChange = 5;
            tips.SetToolTip(speed, "方向键每次调节 1 档，0 为标准语速。");
            Controls.AddRange(new Control[] { voice, speed });
            layoutReady = true;
            using (var g = CreateGraphics()) ArrangeWindow(g.DpiX / 96f);
            ResumeLayout(false);
        }

        private void DrawVoice(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index >= 0)
            {
                Rectangle box = Rectangle.Inflate(e.Bounds, -P(7), 0);
                TextRenderer.DrawText(e.Graphics, voice.Items[e.Index].ToString(), voice.Font, box,
                    voice.Enabled ? e.ForeColor : SystemColors.GrayText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            e.DrawFocusRectangle();
        }

        private void Place(Control c, int x, int y, int width, int height, int fontSize, bool bold = false)
        {
            c.Font = Ui(fontSize, bold);
            c.SetBounds(P(x), P(y), P(x + width) - P(x), P(y + height) - P(y));
        }

        private void ArrangeWindow(float dpiScale)
        {
            SuspendLayout();
            scale = dpiScale;
            bool contrast = SystemInformation.HighContrast;
            BackColor = contrast ? SystemColors.Window : Color.White;
            ForeColor = contrast ? SystemColors.WindowText : Ink;
            Font = Ui(15);
            Color secondary = contrast ? ForeColor : Muted;
            extra = 0;
            if (alert.Text.Length > 0)
            {
                int h = TextRenderer.MeasureText(alert.Text, Ui(15), new Size(P(Body - 6), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                extra = Math.Max(30, Math.Min(84, (int)Math.Ceiling(h / scale) + 10));
            }
            ClientSize = new Size(P(WindowWidth), P(398 + extra));
            Place(status, 56, 19, 244, 40, 22, true);
            Place(pause, 310, 20, 122, 38, 15, true);
            Place(stop, 442, 20, 86, 38, 15);
            Place(detail, MarginX, 66, Body, 27, 15);
            Place(round, 406, 66, 122, 27, 14);
            Place(alert, MarginX, 93, Body, extra, 15);
            detail.ForeColor = round.ForeColor = secondary;
            alert.ForeColor = contrast ? ForeColor : Danger;
            FitDetail();

            Place(results, MarginX, 124 + extra, 146, 28, 16, true);
            Place(pending, 177, 124 + extra, 351, 28, 14);
            pending.ForeColor = contrast ? ForeColor : Accent;
            int[] starts = { 24, 144, 308, 430 };
            for (int i = 0; i < counters.Length; i++)
            {
                int x = starts[i], w = i == 1 ? 72 : 42;
                int right = i == 3 ? WindowWidth - MarginX : starts[i + 1] - 23;
                Place(captions[i], x, 155 + extra, w, 34, 15);
                captions[i].ForeColor = secondary;
                Place(counters[i], x + w, 155 + extra, right - x - w, 34, CountSize(counters[i]), true);
            }
            Place(voiceLabel, MarginX, 229 + extra, 82, 36, 16);
            voice.ItemHeight = P(30);
            Place(voice, 112, 229 + extra, 298, 36, 16);
            Place(preview, 420, 228 + extra, 108, 38, 15);
            Place(speedLabel, MarginX, 282 + extra, 52, 32, 16);
            speed.BackColor = BackColor;
            Place(speed, 103, 283 + extra, 316, 30, 15);
            Place(rate, 420, 278 + extra, 108, 34, 20, true);
            rate.ForeColor = contrast ? ForeColor : Accent;
            for (int i = 0; i < legends.Length; i++)
            {
                Place(legends[i], 82 + 73 * i, 313 + extra, 66, 24, 14);
                legends[i].ForeColor = secondary;
            }
            Place(shortcuts, MarginX, 355 + extra, 310, 42, 14);
            Place(trayHint, 354, 355 + extra, 174, 42, 14);
            shortcuts.BackColor = trayHint.BackColor = contrast ? BackColor : Footer;
            shortcuts.ForeColor = trayHint.ForeColor = secondary;
            ResumeLayout(false);
            Invalidate(true);
        }

        private void FitDetail()
        {
            round.Visible = round.Text.Length > 0;
            detail.Width = round.Text.Length > 0 ? P(378) : P(Body);
        }

        private void SetStatus(string title, string message, int polls, Mark next)
        {
            status.Text = title;
            detail.Text = message;
            round.Text = polls > 0 ? "第 " + polls + " 轮" : "";
            FitDetail();
            if (next != mark) { mark = next; Invalidate(new Rectangle(P(20), P(18), P(34), P(44))); }
        }

        private Mark StatusIcon(Detection state, bool monitoring, bool sample, bool ending)
        {
            if (output == null) return Mark.Error;
            if (ending) return Mark.Stop;
            if (sample) return Mark.Sound;
            if (!monitoring) return prefs.Mode == MonitorMode.Paused ? Mark.Pause : Mark.Stop;
            switch (state)
            {
                case Detection.Unsupported: return Mark.Error;
                case Detection.Unconfirmed: case Detection.LayoutUnknown: case Detection.Ambiguous:
                case Detection.Unclear: case Detection.Obstructed: case Detection.Retrying: return Mark.Warning;
                default: return Mark.Scan;
            }
        }

        private static int CountSize(Label counter)
        {
            return counter.Text.Length >= 5 ? 14 : counter.Text.Length == 4 ? 16 : 20;
        }

        private void SetResults(int requested, int completed, int interrupted, int failed, bool sample, bool located)
        {
            int[] values = { requested, completed, interrupted, failed };
            for (int i = 0; i < counters.Length; i++)
            {
                var counter = counters[i];
                counter.Text = values[i].ToString();
                counter.AccessibleName = captions[i].Text + " " + counter.Text;
                counter.ForeColor = !SystemInformation.HighContrast && i == 3 && failed > 0 ? Danger : ForeColor;
                counter.Font = Ui(CountSize(counter), true);
            }
            pending.Text = sample ? "试听不计入统计" :
                requested > completed + interrupted + failed ? "等待引擎返回" :
                located && requested == 0 ? "尚未提交朗读" : "";
        }

        private void SetWarning(string message)
        {
            if (alert.Text == (message ?? "")) return;
            alert.Text = message ?? "";
            alert.Visible = alert.Text.Length > 0;
            ArrangeWindow(scale);
        }

        private void UpdateControls()
        {
            rate.Text = speed.Value.ToString("+0;-0;0");
            speed.AccessibleDescription = "当前 " + rate.Text + "，从负 10 到正 10，0 为标准语速。";
            if (voice.Text != tips.GetToolTip(voice)) tips.SetToolTip(voice, voice.Text);
            shortcuts.Text = !pause.Enabled ? (stop.Enabled ? "Esc  停止" : "") :
                prefs.Mode == MonitorMode.Stopped ? "F8  启用朗读" : "F8  暂停或恢复       Esc  停止";
            pause.Symbol = prefs.Mode == MonitorMode.Automatic ? Symbol.Pause : Symbol.Play;
            stop.Symbol = Symbol.Stop;
            preview.Symbol = audition || requestPreview ? Symbol.Stop : Symbol.Sound;
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (layoutReady) ArrangeWindow(e.DeviceDpiNew / 96f);
        }

        private enum Symbol { Pause, Play, Stop, Sound }

        private static void DrawSymbol(Graphics g, Symbol symbol, Color color, float x, float y, float size)
        {
            var saved = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(size / 16, size / 16);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, 1.6f))
            {
                switch (symbol)
                {
                    case Symbol.Pause:
                        g.FillRectangle(brush, 3, 2, 3, 12);
                        g.FillRectangle(brush, 10, 2, 3, 12);
                        break;
                    case Symbol.Stop:
                        g.FillRectangle(brush, 2.5f, 2.5f, 11, 11);
                        break;
                    case Symbol.Play:
                        g.FillPolygon(brush, new[] { new Point(3, 1), new Point(14, 8), new Point(3, 15) });
                        break;
                    case Symbol.Sound:
                        g.FillPolygon(brush, new[] { new Point(0, 5), new Point(3, 5), new Point(8, 1),
                            new Point(8, 15), new Point(3, 11), new Point(0, 11) });
                        g.DrawArc(pen, 4, 4.5f, 7, 7, -52, 104);
                        g.DrawArc(pen, .5f, 1, 14, 14, -48, 96);
                        break;
                }
            }
            g.Restore(saved);
        }

        private sealed class ActionButton : Button
        {
            public bool Primary;
            public Symbol Symbol;
            private bool hover;
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                bool contrast = SystemInformation.HighContrast;
                bool pressed = Capture && hover;
                Color fill = Primary ? Accent : Color.White;
                Color text = Primary ? Color.White : Ink;
                Color border = Primary ? Accent : Color.FromArgb(139, 153, 168);
                if (hover && Enabled)
                {
                    fill = Primary ? (pressed ? Color.FromArgb(9, 59, 118) : Color.FromArgb(11, 75, 146))
                        : (pressed ? Color.FromArgb(215, 228, 242) : Color.FromArgb(238, 244, 251));
                    border = Primary ? fill : Accent;
                }
                if (!Enabled)
                {
                    fill = Footer;
                    text = Color.FromArgb(101, 111, 123);
                    border = Rule;
                }
                if (contrast)
                {
                    fill = Primary && Enabled ? SystemColors.Highlight : SystemColors.Window;
                    text = !Enabled ? SystemColors.GrayText : Primary ? SystemColors.HighlightText : SystemColors.WindowText;
                    border = text;
                }
                g.Clear(Parent.BackColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float factor = Height / 38f;
                using (var path = Rounded(Width - 1, Height - 1, 4 * factor))
                using (var background = new SolidBrush(fill))
                using (var stroke = new Pen(border, Math.Max(1, factor)))
                {
                    g.FillPath(background, path);
                    g.DrawPath(stroke, path);
                }
                const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                int width = TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags).Width;
                int start = (Width - width - (int)(23 * factor)) / 2;
                DrawSymbol(g, Symbol, text, start, (Height - 16 * factor) / 2, 16 * factor);
                int left = start + (int)(23 * factor);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Width - left, Height), text, flags);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), text, fill);
            }
        }

        private static GraphicsPath Rounded(float w, float h, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(w - d, 0, d, d, 270, 90);
            path.AddArc(w - d, h - d, d, d, 0, 90);
            path.AddArc(0, h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
        private static Icon MakeIcon()
        {
            using (var image = new Bitmap(48, 48))
            using (var g = Graphics.FromImage(image))
            using (var path = Rounded(47, 47, 10))
            using (var fill = new SolidBrush(Accent))
            using (var pen = new Pen(Color.White, 3.5f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(fill, path);
                pen.StartCap = pen.EndCap = LineCap.Round;
                int[] bars = { 4, 10, 14, 8, 4 };
                for (int i = 0; i < bars.Length; i++) g.DrawLine(pen, 10 + 7*i, 24-bars[i], 10 + 7*i, 24+bars[i]);
                IntPtr handle = image.GetHicon();
                try { return (Icon)Icon.FromHandle(handle).Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        private void PaintMark(Graphics g)
        {
            Color color = mark == Mark.Warning ? Amber : mark == Mark.Error ? Danger :
                mark == Mark.Pause || mark == Mark.Stop ? Muted : Accent;
            if (SystemInformation.HighContrast) color = ForeColor;
            var saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(P(MarginX), P(27));
            g.ScaleTransform(scale, scale);
            using (var p = new Pen(color, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round,
                LineJoin = LineJoin.Round })
            {
                if (mark == Mark.Scan)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        int x = i % 2 == 0 ? 2 : 22, y = i < 2 ? 3 : 21;
                        g.DrawLines(p, new[] { new Point(x, y + (i < 2 ? 5 : -5)), new Point(x, y),
                            new Point(x + (i % 2 == 0 ? 5 : -5), y) });
                    }
                    g.DrawLine(p, 6, 12, 18, 12);
                }
                else if (mark == Mark.Sound) DrawSymbol(g, Symbol.Sound, color, 1, 1, 22);
                else
                {
                    if (mark == Mark.Warning)
                        g.DrawPolygon(p, new[] { new Point(12, 2), new Point(23, 21), new Point(1, 21) });
                    else g.DrawEllipse(p, 1.5f, 1.5f, 21, 21);
                    if (mark == Mark.Error || mark == Mark.Warning)
                    {
                        g.DrawLine(p, 12, 9, 12, 13);
                        g.DrawLine(p, 12, 16.6f, 12, 16.9f);
                    }
                    else DrawSymbol(g, mark == Mark.Pause ? Symbol.Pause : Symbol.Stop, color, 5, 5, 14);
                }
            }
            g.Restore(saved);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!layoutReady) return;
            var g = e.Graphics;
            using (var brush = new SolidBrush(shortcuts.BackColor))
                g.FillRectangle(brush, 0, P(354 + extra), Width, P(45));
            using (var line = new Pen(SystemInformation.HighContrast ? ForeColor : Rule))
            {
                foreach (int y in new[] { 108, 206 })
                    g.DrawLine(line, P(MarginX), P(y + extra), P(WindowWidth - MarginX), P(y + extra));
                foreach (int x in new[] { 121, 285, 407 })
                    g.DrawLine(line, P(x), P(163 + extra), P(x), P(181 + extra));
                g.DrawLine(line, 0, P(354 + extra), ClientSize.Width, P(354 + extra));
            }
            PaintMark(g);
        }
    }
}

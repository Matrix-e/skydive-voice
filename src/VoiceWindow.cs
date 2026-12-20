using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal sealed partial class VoiceWindow : Form
    {
        private readonly VoiceStore store;
        private readonly VoicePreferences prefs;
        private readonly LocalVoice[] voices;
        private readonly Func<string, int, IVoiceOutput> create;
        private readonly OverlayReader reader;
        private readonly ComboBox voice = new ComboBox();
        private readonly TrackBar speed = new TrackBar();
        private readonly NotifyIcon tray;
        private readonly ToolStripMenuItem trayPause, trayStop;
        private IVoiceOutput output;
        private Detection detection;
        private CancellationTokenSource active;
        private bool audition, requestPreview, closing, started, keyHeld;
        private string warning;

        internal VoiceWindow(Settings settings, VoiceStore store, IOverlaySource source,
            ITextRecognizer ocr, LocalVoice[] available, Func<string, int, IVoiceOutput> create, bool useTray)
        {
            this.store = store;
            this.create = create;
            prefs = store.Load(settings);
            voices = available.Where(v => v.IsChinese).ToArray();
            InitializeWindow();
            foreach (var v in voices) voice.Items.Add(v.DisplayName);
            if (voices.Length == 0) voice.Items.Add("没有可用的中文语音");
            voice.Enabled = voices.Length != 0;
            if (!voice.Enabled) voice.SelectedIndex = 0;
            else
            {
                try { voice.SelectedIndex = Array.IndexOf(voices, LocalVoice.Resolve(voices, prefs.Voice)); }
                catch (InvalidOperationException e) { warning = e.Message; }
            }
            speed.Minimum = -10;
            speed.Maximum = 10;
            speed.Value = prefs.Rate;
            reader = new OverlayReader(source, ocr, null, settings);
            if (voice.Enabled && voice.SelectedIndex >= 0) SelectVoice(false);
            voice.SelectedIndexChanged += (s, e) => SelectVoice(true);
            speed.ValueChanged += (s, e) => SelectVoice(true);
            if (useTray)
            {
                var menu = new ContextMenuStrip();
                menu.Items.Add("打开 Skydive Voice", null, (s,e) => Restore());
                trayPause = new ToolStripMenuItem("暂停", null, (s,e) => Toggle());
                trayStop = new ToolStripMenuItem("停止", null, (s,e) => SetMode(MonitorMode.Stopped));
                menu.Items.Add(trayPause);
                menu.Items.Add(trayStop);
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("退出", null, (s,e) => Close());
                tray = new NotifyIcon { Icon = Icon, Text = Text, ContextMenuStrip = menu, Visible = true };
                tray.DoubleClick += (s,e) => Restore();
            }
            Shown += (s,e) => { started = true; Reconcile(); };
            Resize += (s,e) => { if (tray != null && WindowState == FormWindowState.Minimized) Hide(); };
            KeyDown += (s,e) =>
            {
                if (e.KeyCode == Keys.F8 && e.Modifiers == Keys.None)
                {
                    e.SuppressKeyPress = true;
                    if (!keyHeld && pause.Enabled) Toggle();
                    keyHeld = true;
                }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; SetMode(MonitorMode.Stopped); }
            };
            KeyUp += (s,e) => { if (e.KeyCode == Keys.F8) keyHeld = false; };
            Deactivate += (s,e) => keyHeld = false;
            RefreshState();
        }

        public void Restore()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private void Save()
        {
            if (!store.Save(prefs)) warning = "无法保存设置，请检查程序目录写入权限。";
        }

        private void SelectVoice(bool save)
        {
            if (!voice.Enabled || voice.SelectedIndex < 0) return;
            try
            {
                var choice = voices[voice.SelectedIndex];
                var next = create(choice.Id, speed.Value);
                prefs.Voice = choice.Id;
                prefs.Rate = speed.Value;
                output = next;
                reader.Select(next);
                warning = null;
                if (save) Save();
            }
            catch (Exception)
            {
                warning = "无法使用所选音色，请选择其他中文音色。";
                prefs.Mode = MonitorMode.Paused;
                output = null;
                Cancel();
            }
            if (started) Reconcile();
        }

        private void Toggle()
        {
            SetMode(prefs.Mode == MonitorMode.Automatic ? MonitorMode.Paused : MonitorMode.Automatic);
        }

        private void SetMode(MonitorMode mode)
        {
            if (closing) return;
            requestPreview = false;
            prefs.Mode = mode;
            warning = null;
            Save();
            if (mode != MonitorMode.Automatic || audition) Cancel();
            Reconcile();
        }

        private void Preview()
        {
            requestPreview = !audition && !requestPreview;
            warning = null;
            Cancel();
            Reconcile();
        }

        private void Cancel()
        {
            if (active != null && !active.IsCancellationRequested) active.Cancel();
        }

        // One task at a time. Even a fast stop/restart waits for an outstanding
        // native OCR call and its cancelled speaker to release their resources.
        private void Reconcile()
        {
            if (closing) { if (active == null) Close(); return; }
            if (active == null && prefs.Mode == MonitorMode.Stopped) reader.Reset();
            if (active == null && output != null &&
                (requestPreview || prefs.Mode == MonitorMode.Automatic)) Run(requestPreview);
            RefreshState();
        }

        private async void Run(bool sample)
        {
            audition = sample;
            requestPreview = false;
            detection = Detection.Waiting;
            var run = active = new CancellationTokenSource();
            try
            {
                if (sample)
                {
                    var selected = output;
                    await Task.Run(() => selected.Speak(WindowsSpeech.PreviewText, run.Token), run.Token);
                }
                else
                {
                    var progress = new Progress<Detection>(value =>
                    {
                        if (active != run || run.IsCancellationRequested || closing) return;
                        detection = value;
                        RefreshState();
                    });
                    await reader.WatchAsync(progress, run.Token);
                }
            }
            catch (OperationCanceledException)
            {
                if (!run.IsCancellationRequested)
                {
                    warning = "系统中断了朗读，请检查设备后重试。";
                    prefs.Mode = MonitorMode.Paused;
                }
            }
            catch (Exception e)
            {
                warning = e is InvalidOperationException ? e.Message : "本地朗读出错，请检查语音和 OCR 后重试。";
                if (!sample) prefs.Mode = MonitorMode.Paused;
            }
            finally
            {
                active = null;
                audition = false;
                run.Dispose();
                Reconcile();
            }
        }

        private void RefreshState()
        {
            bool sample = audition || requestPreview;
            bool auto = prefs.Mode == MonitorMode.Automatic;
            bool ending = active != null && active.IsCancellationRequested;
            pause.Text = auto ? "暂停朗读" : prefs.Mode == MonitorMode.Paused ? "恢复朗读" : "启用朗读";
            pause.Enabled = output != null && !ending && !sample;
            stop.Enabled = sample || (prefs.Mode != MonitorMode.Stopped && output != null);
            preview.Enabled = output != null && !ending;
            preview.Text = sample ? "停止试听" : "试听";
            speed.Enabled = output != null && !sample;
            voice.Enabled = voices.Length > 0 && !sample;
            ShowState(auto, ending, sample, detection, reader.Rejection, reader.Polls,
                reader.Requested, reader.Completed, reader.Interrupted, reader.Failed);
        }

        private void ShowState(bool auto, bool ending, bool sample, Detection detection, string reason, int polls,
            int requested, int completed, int interrupted, int failed)
        {
            string title = "等待标注", message = "仅在确认 Skydive 独立标注层后朗读。";
            if (output == null) { title = "需要中文音色"; message = "选择可用的本机中文语音后再朗读。"; }
            else if (ending) { title = "正在停止"; message = "正在释放本次朗读资源。"; }
            else if (sample) { title = "正在试听"; message = "试听内置短句，期间暂停检测标注。"; }
            else if (!auto)
            {
                title = prefs.Mode == MonitorMode.Paused ? "已暂停" : "已停止";
                message = prefs.Mode == MonitorMode.Paused
                    ? "检测和朗读已暂停，恢复时保留已读记录。" : "检测和朗读已停止，已读记录已清空。";
            }
            else switch (detection)
            {
                case Detection.Pending: title = "等待图层画面"; message = "仍有显示器未返回标注图层，暂不朗读。"; break;
                case Detection.LayerReady: title = "等待标注文字"; message = "标注图层为空。系统可能显示黄框，暂停可结束捕获。"; break;
                case Detection.Unclear: title = "无法分离标注"; message = "有图层包含不明确的内容，暂不朗读。"; break;
                case Detection.Found: title = "已定位标注区域"; message = "仅朗读稳定新增文字。系统可能显示黄框，暂停可结束捕获。"; break;
                case Detection.NoText: title = "未识别到文字"; message = "已定位标注区域，等待可识别的文字。"; break;
                case Detection.Unconfirmed: title = "来源未确认"; message = (reason ?? "窗口身份未通过") + "。复查期间暂不朗读。"; break;
                case Detection.LayoutUnknown: title = "图层布局未确认"; message = (reason ?? "图层与显示器边界不符") + "。复查期间暂不朗读。"; break;
                case Detection.CheckingLayout: title = "正在复核图层布局"; message = "等待再次确认所有图层，暂不取图。"; break;
                case Detection.SetChanged: title = "标注图层已变化"; message = "已丢弃旧画面，正在重新核对来源。"; break;
                case Detection.RegionChanged: title = "标注区域变化中"; message = "两次检查的位置或大小不一致，等待稳定。"; break;
                case Detection.Retrying: title = "正在重连标注层"; message = "已丢弃失效画面，将自动重试。系统可能显示黄框。"; break;
                case Detection.Ambiguous: title = "发现多个候选"; message = "有多个标注或来源冲突，暂不朗读。"; break;
                case Detection.Obstructed: title = "标注不可见"; message = (reason ?? "无法确认标注可见") + "，暂不朗读。"; break;
                case Detection.Unsupported: title = "捕获已停止"; message = "系统已关闭捕获或不允许访问。确认后可暂停再恢复。"; break;
            }
            bool monitoring = auto && !sample && !ending && output != null;
            bool retry = monitoring && (detection == Detection.Unconfirmed || detection == Detection.LayoutUnknown ||
                detection == Detection.SetChanged || detection == Detection.Retrying);
            SetStatus(title, message, retry ? polls : 0,
                StatusIcon(detection, monitoring, sample, ending));
            SetResults(requested, completed, interrupted, failed, sample, monitoring && detection == Detection.Found);
            SetWarning(warning);
            UpdateControls();
            if (tray != null)
            {
                tray.Text = "Skydive Voice · " + title + (retry ? " " + round.Text : "");
                trayPause.Text = pause.Text;
                trayPause.Enabled = pause.Enabled;
                trayStop.Enabled = stop.Enabled;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            if (active != null) { e.Cancel = true; Cancel(); }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                Cancel();
                if (tray != null) { tray.Visible = false; tray.ContextMenuStrip.Dispose(); tray.Dispose(); }
                if (Icon != null) Icon.Dispose();
                DisposeLayout();
            }
            base.Dispose(disposing);
        }

    }
}

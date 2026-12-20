#if TEST_CAPTURE
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Text;

namespace SkydiveVoice
{
    // Extra test-only gate, downstream of the normal OverlaySource. Never
    // supply the expected answer to OCR, the tracker, or the speech engine.
    internal sealed class SampleCheck : ITextRecognizer, IVoiceOutput, IProgress<Detection>
    {
        private readonly string expected;
        private readonly ITextRecognizer ocr;
        private readonly IVoiceOutput speaker;
        private readonly Action<string> notify;
        private int reads, matches, starts, completed, canceled, failed;
        public volatile Detection State;

        internal SampleCheck(string sample, ITextRecognizer engine, IVoiceOutput output, Action<string> progress)
        {
            if (String.IsNullOrWhiteSpace(sample)) throw new ArgumentException("需要自造测试句。");
            expected = sample;
            ocr = engine;
            speaker = output;
            notify = progress;
        }

        public int Reads { get { return Volatile.Read(ref reads); } }
        public int Matches { get { return Volatile.Read(ref matches); } }
        public int Starts { get { return Volatile.Read(ref starts); } }
        public int Completed { get { return Volatile.Read(ref completed); } }
        public int Canceled { get { return Volatile.Read(ref canceled); } }
        public int Failed { get { return Volatile.Read(ref failed); } }

        public string Summary()
        {
            return String.Format("OCR {0} 次，整句一致 {1} 次，朗读请求 {2} 次，完成 {3} 次，取消 {4} 次，失败 {5} 次",
                Reads, Matches, Starts, Completed, Canceled, Failed);
        }

        public void Report(Detection value)
        {
            State = value;
            notify("图层 " + value + "  " + Summary());
        }

        public string Read(Bitmap image)
        {
            string text = ocr.Read(image);
            bool same = String.Equals(text, expected, StringComparison.Ordinal);
            Interlocked.Increment(ref reads);
            if (same) Interlocked.Increment(ref matches);
            if (Reads <= 2 || !same || Reads % 5 == 0)
                notify((same ? "整句一致  " : "整句未匹配，静默  ") + Summary());
            return same ? text : null;
        }

        public void Speak(string text, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!String.Equals(text, expected, StringComparison.Ordinal))
                throw new InvalidOperationException("增量与测试句不一致，已阻止播放。");
            Interlocked.Increment(ref starts);
            notify("提交朗读  " + Summary());
            try
            {
                speaker.Speak(text, cancel);
                Interlocked.Increment(ref completed);
                notify("引擎报告完成  " + Summary());
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref canceled);
                notify("已取消  " + Summary());
                throw;
            }
            catch
            {
                Interlocked.Increment(ref failed);
                notify("播放失败  " + Summary());
                throw;
            }
        }

        public void Synthesize(string text, Stream output) { throw new NotSupportedException(); }

        // Explicit, interactive operator action only. Never called by any test
        // suite. No reading of the desktop, window titles, or other controls.
        internal static int Manual()
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
            {
                Console.WriteLine("请在本地交互式控制台运行，不能重定向。");
                return 2;
            }
            bool first;
            using (var single = new EventWaitHandle(false, EventResetMode.AutoReset,
                @"Local\SkydiveVoice.ShowWindow.v2", out first))
            {
                if (!first) { Console.WriteLine("请先退出正在运行的朗读程序，避免重复播放。"); return 2; }
                Console.WriteLine("仅限自造标注。先清空其他标注，确认没有私人内容。输入一条测试句，留空退出。");
                string sample;
                var previous = Console.InputEncoding;
                try
                {
                    Console.InputEncoding = Encoding.Unicode;
                    sample = Console.ReadLine();
                }
                finally { Console.InputEncoding = previous; }
                if (String.IsNullOrWhiteSpace(sample)) return 0;
                Console.WriteLine("将检测独立标注层 90 秒，系统可能显示黄框。整句匹配后会出声，不保存正文。");
                Console.WriteLine("按 Y 开始，其他键退出。运行中按 Esc 结束。");
                if (Console.ReadKey(true).Key != ConsoleKey.Y) return 0;

                var settings = new Settings(Environment.GetEnvironmentVariable);
                var prefs = new VoiceStore(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..",
                    "SkydiveVoice.settings")).Load(settings);
                var catalog = new SpeechCatalog(WindowsSpeech.GetVoices(),
                    Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")));
                var selected = LocalVoice.Resolve(catalog.Voices, prefs.Voice);
                if (!selected.IsChinese) { Console.WriteLine("没有可用的中文音色。"); return 2; }
                var voice = catalog.Create(selected.Id, prefs.Rate);
                Console.WriteLine("音色 " + selected + "  语速 " + prefs.Rate);
                var check = new SampleCheck(sample, new CaptionOcr(settings.Language), voice,
                    s => Console.WriteLine("{0:HH:mm:ss}  {1}", DateTime.Now, s));
                var reader = new OverlayReader(new OverlaySource(new NativeOverlayWindows()), check, check, settings);
                using (var stop = new CancellationTokenSource(90000))
                {
                    ConsoleCancelEventHandler onCancel = (s, e) => { e.Cancel = true; stop.Cancel(); };
                    Console.CancelKeyPress += onCancel;
                    var watch = reader.WatchAsync(check, stop.Token);
                    try
                    {
                        try
                        {
                            while (!watch.IsCompleted && !stop.IsCancellationRequested)
                            {
                                if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Escape) stop.Cancel();
                                Thread.Sleep(100);
                            }
                        }
                        finally
                        {
                            stop.Cancel();
                            try { watch.GetAwaiter().GetResult(); }
                            catch (OperationCanceledException) { if (!watch.IsCanceled) throw; }
                        }
                    }
                    finally
                    {
                        Console.CancelKeyPress -= onCancel;
                        Console.WriteLine("本轮汇总  " + check.Summary());
                        Console.WriteLine("引擎完成不代表已听到扬声器。");
                    }
                    return check.Completed > 0 && check.Failed == 0 ? 0 : 1;
                }
            }
        }
    }
}
#endif

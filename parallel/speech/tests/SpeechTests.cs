using System;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SkydiveVoice
{
    internal static class SpeechTests
    {
        private static int checks;

        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                TrackerTests.Run();
                Console.WriteLine("PASS  tests/TrackerTests.cs");
                Tracking();
                InvalidInputs();
                Console.WriteLine("PASS  {0} additional checks without opening a voice", checks);
                if (args.Length == 0)
                {
                    Console.WriteLine(WindowsSpeech.Describe());
                    AudioTests.Run();
                    Console.WriteLine("PASS  tests/AudioTests.cs");
                    SilentSpeech();
                    Console.WriteLine("PASS  named voice, WAV, completion and in-flight cancellation");
                }
                Console.WriteLine("PASS  {0} module checks plus host tests", checks);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("FAIL  " + e);
                return 1;
            }
        }

        private static void Check(bool condition, string label)
        {
            if (!condition) throw new Exception(label);
            checks++;
        }

        private static T Expect<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T e) { checks++; return e; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        private static void Tracking()
        {
            Expect<ArgumentOutOfRangeException>(() => new ReadingTracker(7));
            var slow = new ReadingTracker(6);
            for (int i = 0; i < 5; i++) Check(slow.Observe("书店") == null, "too soon");
            Check(slow.Observe("……") == null, "noise");
            for (int i = 0; i < 5; i++) Check(slow.Observe("书店") == null, "noise resets the run");
            Check(slow.Observe("书 店。") == "书 店。", "six stable frames");
            Check(slow.Observe("书店") == null, "no re-trigger");

            var watch = new ReadingTracker(2);
            Check(watch.Observe("示例") == null && watch.Observe("示例文字") == null, "growing text");
            Check(watch.Observe("示 例\n文字。") == "示 例\n文字。", "use latest original");
            Check(watch.Observe("示例文字。新句") == null, "transient suffix");
            Check(watch.Observe(null) == null, "missing frame");
            Check(watch.Observe("示例文字，新句") == null, "resume needs confirmation");
            Check(watch.Observe("示例文字。“新句！”") == "“新句！”", "quoted suffix");
            watch.Reset();
            Check(watch.Observe("ＡＢＣ：１．５") == null, "full-width text");
            Check(watch.Observe("ABC 1 . 5") == "ABC 1 . 5", "decimal and whitespace");
            Check(watch.Observe("ABC\u200B 1.5。") == null, "invisible spacing");
            Check(watch.Observe("ABC 15") == null && watch.Observe("ABC 15") == "ABC 15", "15 differs from 1.5");

            var t = new ReadingTracker(1);
            Check(t.Observe("标题\n第一站\n第二站") == "标题\n第一站\n第二站", "first view");
            Check(t.Observe("标题\r\n第二站\n第三站。") == "第三站。", "scroll below heading");
            Check(t.Observe("第二站") == null, "middle crop");
            Check(t.Observe("标题\n第二站\n第三站\n第四站") == "第四站", "restored and appended");
            Check(t.Observe("第四站\n好！") == "好！", "short new reply");
            Check(t.Observe("好！\n是。") == "是。", "short overlap with boundaries");
            Check(t.Observe("好！\n是。\n是。") == "是。", "explicit repeated line");
            Check(t.Observe("标题\n第一站\n第二站\n另一条路线") == "另一条路线", "page revisited with addition");
            t.Reset();
            Check(t.Observe("甲\n乙") == "甲\n乙", "initial pair");
            Check(t.Observe("乙\n丙") == "丙", "rolled pair");
            Check(t.Observe("甲\n乙\n丙") == null, "expanding a clipped window should not replay the last line");
            Check(t.Observe("乙\n丙\n丁") == "丁", "roll again");
            Check(t.Observe("甲\n乙\n丙\n丁\n戊") == "戊", "restored window with one new line");
            t.Reset();
            Check(t.Observe("总长为1") == "总长为1", "integer");
            Check(t.Observe("总长为1.5公里") == "1.5公里", "extend numeric token");
            Check(t.Observe("总长为1.5公里\n2号入口") == "2号入口", "new number");
            Check(t.Observe("余量1000") == "余量1000", "four-digit amount");
            Check(t.Observe("余量100") == "余量100", "shorter amount is not clipping");
            Check(t.Observe("示例温度-1") == "示例温度-1", "signed value");
            Check(t.Observe("示例温度-1.5度") == "-1.5度", "preserve sign when extending number");
            t.Reset();
            string repeated = new string('甲', 20000);
            Check(t.Observe("起点" + repeated) != null, "long input");
            Check(t.Observe(repeated + "终点") == "终点", "long rolling overlap");
            Check(t.Observe(repeated + "终点") == null, "long repeat");
        }

        private sealed class Unseekable : MemoryStream
        {
            public override bool CanSeek { get { return false; } }
        }

        private static void InvalidInputs()
        {
            var voice = new WindowsSpeech(-10, null);
            var missing = new WindowsSpeech(10, "Missing test voice");
            var cancelled = new CancellationToken(true);
            Check(Expect<OperationCanceledException>(() => missing.Speak("测试", cancelled))
                .CancellationToken == cancelled, "pre-cancellation preserves token");
            Expect<ArgumentNullException>(() => voice.Synthesize("样例", null));
            using (var stream = new Unseekable())
                Expect<ArgumentException>(() => voice.Synthesize("样例", stream));
            using (var stream = new MemoryStream(new byte[0], false))
                Expect<ArgumentException>(() => voice.Synthesize("样例", stream));
            using (var stream = new MemoryStream())
            {
                Expect<ArgumentException>(() => voice.Synthesize("  ", stream));
                stream.WriteByte(42);
                Expect<ArgumentException>(() => voice.Synthesize("样例", stream));
                Check(stream.CanWrite && stream.Length == 1 && stream.ToArray()[0] == 42, "preserve non-empty stream");
            }
        }

        private static void SilentSpeech()
        {
            using (var synth = new SpeechSynthesizer())
            using (var wave = new MemoryStream())
            using (var stop = new CancellationTokenSource())
            {
                string name = synth.GetInstalledVoices().First(v => v.Enabled &&
                    v.VoiceInfo.Culture.Name == "zh-CN").VoiceInfo.Name;
                Check(WindowsSpeech.Describe().Contains(name), "describe installed voice");
                var named = new WindowsSpeech(0, " " + name.ToUpperInvariant() + " ");
                wave.Position = 4;
                named.Synthesize("纯文本 <tag> & 中文示例。", wave);
                Check(wave.CanWrite && wave.Length > 44 && Encoding.ASCII.GetString(wave.GetBuffer(), 0, 4) == "RIFF",
                    "stream ownership and initial position");
                wave.SetLength(0);
                var missing = new WindowsSpeech(0, "Missing test voice");
                var error = Expect<InvalidOperationException>(() => missing.Synthesize("隐藏样例", wave));
                Check(!error.ToString().Contains("隐藏样例") && wave.Length == 0, "no OCR text in error");

                synth.SelectVoice(name);
                synth.SetOutputToWaveStream(wave);
                WindowsSpeech.Play(synth, new Prompt("第一段示范。"), CancellationToken.None);
                WindowsSpeech.Play(synth, new Prompt("第二段示范。"), CancellationToken.None);
                synth.SetOutputToNull();
                Check(wave.Length > 44 && synth.State == SynthesizerState.Ready, "wait for completion");

                var finished = new TaskCompletionSource<bool>();
                synth.SpeakStarted += (sender, e) => stop.Cancel();
                synth.SpeakCompleted += (sender, e) => finished.TrySetResult(e.Cancelled);
                var longPrompt = new Prompt(String.Concat(Enumerable.Repeat("公园到书店的示范路线。", 100)));
                var stopped = Expect<OperationCanceledException>(() => WindowsSpeech.Play(synth, longPrompt, stop.Token));
                Check(stopped.CancellationToken == stop.Token, "mid-speech cancellation preserves token");
                Check(finished.Task.Wait(5000) && finished.Task.Result, "engine confirms prompt was cancelled");
            }
        }
    }
}

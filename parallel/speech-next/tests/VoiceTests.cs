using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace SkydiveVoice
{
    internal static class VoiceTests
    {
        private static int checks;

        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                Policy();
                bool core = args.Contains("--core");
                LocalVoice[] voices = core ? new LocalVoice[0] : WindowsSpeech.GetVoices();
                bool desktop = voices.Any(v => v.Language == "zh-CN" && v.Engine == "sapi");
                if (SpeechTests.Main(desktop ? new string[0] : new[] { "--core" }) != 0) return 1;
                if (!core)
                {
                    if (!desktop && voices.Any(v => v.Language == "zh-CN")) AudioTests.Run();
                    Installed(voices);
                    var winrt = voices.FirstOrDefault(v => v.Engine == "winrt" && v.Language == "zh-CN");
                    if (winrt != null)
                    {
                        Cancellation(winrt);
                        if (args.Contains("--muted")) MutedPlayer(winrt);
                    }
                    else Console.WriteLine("SKIP  no installed WinRT zh-CN voice");
                }
                Console.WriteLine("PASS  {0} additional voice checks", checks);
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

        private static void Policy()
        {
            var a = new LocalVoice("sapi", "test", "同名", "zh-CN");
            var b = new LocalVoice("winrt", "test", "同名", "zh-CN");
            var c = new LocalVoice("sapi", "other", "Test English", "en-US");
            var all = new[] { c, a, b };
            Check(a.IsChinese && !c.IsChinese && a.Id != b.Id, "engine-qualified IDs");
            Check(LocalVoice.Resolve(all, null) == a, "Chinese default");
            Check(LocalVoice.Resolve(all, b.Id) == b, "exact ID");
            Check(LocalVoice.Resolve(all, " TEST ENGLISH ") == c, "legacy name");
            Expect<InvalidOperationException>(() => LocalVoice.Resolve(all, "同名"));
            Expect<InvalidOperationException>(() => LocalVoice.Resolve(new LocalVoice[0], ""));
            Expect<InvalidOperationException>(() => LocalVoice.Resolve(new[] { c }, ""));
            Expect<InvalidOperationException>(() => LocalVoice.Resolve(new[] { a }, b.Id));
            Expect<ArgumentOutOfRangeException>(() => WindowsSpeech.Create(a.Id, 11));
            var stop = new CancellationToken(true);
            var unavailable = new WindowsSpeech(0, "unavailable-id");
            Check(Expect<OperationCanceledException>(() => unavailable.Preview(stop)).CancellationToken == stop,
                "cancel before opening a device");
            using (var wave = new MemoryStream())
            {
                Expect<OperationCanceledException>(() => unavailable.SynthesizePreview(wave, stop));
                Check(wave.Length == 0 && wave.CanWrite, "pre-cancel leaves output untouched");
            }
        }

        private static void Installed(LocalVoice[] voices)
        {
            var ids = voices.Select(v => v.Id).ToArray();
            Check(ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() == ids.Length, "unique voice IDs");
            Check(ids.SequenceEqual(WindowsSpeech.GetVoices().Select(v => v.Id)), "repeatable enumeration");
            Expect<InvalidOperationException>(() => WindowsSpeech.Create("winrt:missing-test-voice", 0));
            var tracker = new ReadingTracker(1);
            Check(tracker.Observe("示例原文。") == "示例原文。", "tracker start");
            var chinese = new Dictionary<string, byte[]>();
            foreach (var voice in voices)
            {
                var output = WindowsSpeech.Create(voice.Id, 0);
                Check(output.Voice.Id == voice.Id && output.Rate == 0, "voice selection");
                Check(WindowsSpeech.Describe().Contains(voice.DisplayName), "voice description");
                byte[] pcm = Sample(output);
                Console.WriteLine("PCM   {0} bytes  {1}  {2}", pcm.Length, voice, voice.Id);
                if (!voice.IsChinese)
                {
                    using (var wave = new MemoryStream())
                    {
                        Expect<InvalidOperationException>(() => output.SynthesizePreview(wave, CancellationToken.None));
                        Check(wave.Length == 0, "prevent empty non-Chinese preview");
                    }
                }
                if (voice.Language == "zh-CN")
                {
                    foreach (var item in chinese)
                        if (item.Value.SequenceEqual(pcm)) Console.WriteLine("SAME  {0} and {1}", item.Key, voice.Id);
                    chinese.Add(voice.Id, pcm);
                    int slow = Sample(WindowsSpeech.Create(voice.Id, -10)).Length;
                    int fast = Sample(WindowsSpeech.Create(voice.Id, 10)).Length;
                    Check(slow > pcm.Length && pcm.Length > fast, "speaking rate " + voice.DisplayName);
                    Check(tracker.Observe("示例原文。") == null, "selection does not reset history");
                }
            }
            if (chinese.Count > 0)
            {
                var live = new SwitchableVoiceOutput("", 0);
                var original = live.Current;
                Check(original.Voice.Language == "zh-CN", "no implicit switch to another language");
                string next = chinese.Keys.Last();
                live.Select(next, 1);
                var selected = live.Current;
                Check(selected.Voice.Id == next && selected.Rate == 1 && original.Rate == 0, "switch snapshot");
                Expect<InvalidOperationException>(() => live.Select("winrt:test-missing", 1));
                Expect<ArgumentOutOfRangeException>(() => live.Select(next, -11));
                Check(live.Current == selected, "failed switch keeps selection");
                using (var wave = new MemoryStream())
                {
                    live.Synthesize(WindowsSpeech.PreviewText, wave);
                    Check(wave.Length > 46, "switched IVoiceOutput");
                }
                live.Select(original.Voice.Id, original.Rate);
                Check(Sample(live.Current).Length > 0, "return to original selection");
                Check(tracker.Observe("示例原文。新增一行。") == "新增一行。", "tracker survives switching");
            }
        }

        private static byte[] Sample(WindowsSpeech output)
        {
            using (var wave = new MemoryStream())
            using (var token = new CancellationTokenSource(15000))
            {
                if (output.Voice.IsChinese) output.SynthesizePreview(wave, token.Token);
                else output.Synthesize("This is a local test.", wave, token.Token);
                Check(wave.CanWrite && wave.Length > 44, "caller owns WAV stream");
                wave.Position = 0;
                using (var r = new BinaryReader(wave, Encoding.ASCII, true))
                {
                    Check(new string(r.ReadChars(4)) == "RIFF" && r.ReadUInt32() == wave.Length - 8 &&
                        new string(r.ReadChars(4)) == "WAVE", "RIFF header and length");
                    int bits = 0;
                    while (wave.Position + 8 <= wave.Length)
                    {
                        string tag = new string(r.ReadChars(4));
                        int size = r.ReadInt32();
                        long end = wave.Position + size;
                        Check(size >= 0 && end <= wave.Length, "WAV chunk bounds");
                        if (tag == "fmt ")
                        {
                            Check(size >= 16 && r.ReadUInt16() == 1, "uncompressed PCM");
                            wave.Position += 12;
                            bits = r.ReadUInt16();
                        }
                        if (tag == "data")
                        {
                            Check(bits == 8 || bits == 16, "PCM precision");
                            byte[] samples = r.ReadBytes(size);
                            int active = 0;
                            for (int i = 0; i + bits / 8 <= samples.Length; i += bits / 8)
                            {
                                int s = bits == 8 ? (samples[i] - 128) * 256 : (int)BitConverter.ToInt16(samples, i);
                                if (Math.Abs(s) > 256) active++;
                            }
                            Check(active > 100, "non-silent PCM");
                            return samples;
                        }
                        wave.Position = end + (size & 1);
                    }
                }
                throw new Exception("Missing WAV data");
            }
        }

        private sealed class StopOnWrite : MemoryStream
        {
            public CancellationTokenSource Stop;
            public override void Write(byte[] buffer, int offset, int count)
            {
                base.Write(buffer, offset, count);
                Stop.Cancel();
            }
        }

        private static void Cancellation(LocalVoice voice)
        {
            var output = WindowsSpeech.Create(voice.Id, 0);
            using (var stop = new CancellationTokenSource())
            using (var wave = new StopOnWrite { Stop = stop })
            {
                var cancelled = Expect<OperationCanceledException>(() => output.SynthesizePreview(wave, stop.Token));
                Check(cancelled.CancellationToken == stop.Token && wave.Length > 0 && wave.CanWrite,
                    "cancellation while copying WAV");
            }
            using (var stop = new CancellationTokenSource())
            using (var wave = new MemoryStream())
            {
                var longText = String.Concat(Enumerable.Repeat(WindowsSpeech.PreviewText, 50));
                stop.CancelAfter(10);
                var cancelled = Expect<OperationCanceledException>(() => output.Synthesize(longText, wave, stop.Token));
                Check(cancelled.CancellationToken == stop.Token && wave.CanWrite, "cancel long synthesis");
            }
            Check(Sample(output).Length > 0, "synthesis after cancellation");
        }

        private static void MutedPlayer(LocalVoice voice)
        {
            using (var synth = new SpeechSynthesizer())
            {
                synth.Voice = SpeechSynthesizer.AllVoices.Single(v => v.Id == voice.NativeId);
                foreach (bool interrupt in new[] { false, true })
                {
                    var op = synth.SynthesizeTextToStreamAsync("你好。");
                    var done = new TaskCompletionSource<bool>();
                    op.Completed = (sender, status) => done.TrySetResult(true);
                    done.Task.Wait();
                    SpeechSynthesisStream audio;
                    try { audio = op.GetResults(); }
                    finally { op.Close(); }
                    using (audio)
                    using (var player = new MediaPlayer())
                    using (var stop = new CancellationTokenSource(10000))
                    {
                        player.IsMuted = true;
                        Check(player.IsMuted, "refuse unmuted test playback");
                        if (interrupt)
                        {
                            bool opened = false;
                            player.MediaOpened += (sender, e) => { opened = true; stop.Cancel(); };
                            Expect<OperationCanceledException>(() => WinRtSpeech.Play(player, audio, stop.Token));
                            Check(opened, "cancel after MediaOpened");
                        }
                        else WinRtSpeech.Play(player, audio, stop.Token);
                        Check(player.Source == null, "source detached");
                    }
                }
            }
            Console.WriteLine("PASS  muted WinRT player completion, cancellation and source release");
        }
    }
}

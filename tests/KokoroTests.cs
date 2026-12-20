#if TEST_CAPTURE
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Windows.Media.Playback;

namespace SkydiveVoice
{
    internal static class KokoroTests
    {
        const string Sample = "公园有两只小鸟。\n它们在唱歌。";

        private static void Reject<T>(Action test) where T : Exception
        {
            try { test(); }
            catch (T) { return; }
            throw new Exception("expected " + typeof(T).Name);
        }

        private static void VerifyWave(byte[] wave, int tag)
        {
            Tests.Check(wave.Length == 4844 && Encoding.ASCII.GetString(wave, 0, 4) == "RIFF" &&
                Encoding.ASCII.GetString(wave, 8, 4) == "WAVE" && BitConverter.ToInt32(wave, 4) == wave.Length - 8 &&
                BitConverter.ToInt16(wave, 20) == 1 && BitConverter.ToInt16(wave, 22) == 1 &&
                BitConverter.ToInt32(wave, 24) == 24000 && BitConverter.ToInt16(wave, 34) == 16 &&
                BitConverter.ToInt32(wave, 40) == 4800 && wave[44] == tag, "mono 24k 16-bit WAV");
        }

        public static void Run(string python)
        {
            string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
            var windows = WindowsSpeech.GetVoices();
            var disabled = new SpeechCatalog(windows, Path.Combine(root, "build", Guid.NewGuid().ToString("N")));
            Tests.Check(disabled.Voices.SequenceEqual(windows), "no unverified options");
            Reject<InvalidOperationException>(() => disabled.Create("kokoro:zf_001", 0));
            var selected = windows.First(v => v.IsChinese);
            Tests.Check(disabled.Create(selected.Id, 0) is WindowsSpeech, "Microsoft route");
            Console.WriteLine("PASS  missing runtime hides both voices, preserves {0} Chinese Microsoft choices",
                windows.Count(v => v.IsChinese));

            int calls = 0, plays = 0;
            var catalog = new SpeechCatalog(windows, (id, rate, text, token) => {
                Tests.Check(text == Sample && rate == -2, "request preserved");
                calls++;
                return Enumerable.Repeat((byte)(id == "zf_001" ? 1 : 2), 4800).ToArray();
            }, (bytes, token) => { VerifyWave(bytes, 2); plays++; });
            Tests.Check(catalog.Voices.Take(windows.Length).SequenceEqual(windows) &&
                catalog.Voices.Skip(windows.Length).Select(v => v.Id).SequenceEqual(
                    new[] { "kokoro:zf_001", "kokoro:zm_010" }), "append only");
            Tests.Check(LocalVoice.Resolve(catalog.Voices, selected.Id) == selected, "selection preserved");
            var store = new VoiceStore(Path.Combine(root, "SkydiveVoice.settings"));
            var prefs = store.Load(new Settings(k => null));
            if (!String.IsNullOrEmpty(prefs.Voice) && !prefs.Voice.StartsWith("kokoro:", StringComparison.OrdinalIgnoreCase))
                Tests.Check(LocalVoice.Resolve(catalog.Voices, prefs.Voice).Id ==
                    LocalVoice.Resolve(windows, prefs.Voice).Id, "original saved Windows preference");
            var first = catalog.Create("kokoro:zf_001", -2);
            var second = catalog.Create("kokoro:zm_010", -2);
            using (var wave = new MemoryStream())
            {
                first.Synthesize(Sample, wave);
                VerifyWave(wave.ToArray(), 1);
            }
            second.Speak(Sample, CancellationToken.None);
            Reject<OperationCanceledException>(() => second.Speak(Sample, new CancellationToken(true)));
            Reject<InvalidOperationException>(() => catalog.Create("kokoro:unknown", 0));
            Reject<ArgumentOutOfRangeException>(() => catalog.Create("kokoro:zm_010", 11));
            Tests.Check(calls == 2 && plays == 1, "canceled calls do not play");
            Console.WriteLine("PASS  simulated voices, saved Microsoft ID, rate, memory WAV, cancellation and invalid IDs");

            foreach (var size in new[] { 0, 481, KokoroSpeech.Limit + 2, 480 })
            {
                var packet = Encoding.ASCII.GetBytes("SVK1").Concat(BitConverter.GetBytes(size)).ToArray();
                Reject<InvalidDataException>(() => KokoroWorker.ReadResponse(new MemoryStream(packet)));
            }
            var broken = new SpeechCatalog(windows, (id, r, t, c) => new byte[480], (w, c) => plays++);
            Reject<InvalidOperationException>(() => broken.Create("kokoro:zf_001", 0).Speak(Sample, CancellationToken.None));
            Tests.Check(plays == 1, "bad audio stays silent");
            Console.WriteLine("PASS  invalid, truncated, oversized and silent output rejected");
            if (python == null) return;
            var pipes = new SpeechCatalog(windows, KokoroWorker.Mock(root, python), (w, c) => plays++);
            foreach (var name in new[] { "zf_001", "zm_010" })
            {
                using (var output = new MemoryStream())
                {
                    pipes.Create("kokoro:" + name, -2).Synthesize(Sample, output);
                    VerifyWave(output.ToArray(), name == "zf_001" ? 1 : 2);
                }
            }
            var probe = pipes.Create("kokoro:zf_001", -2);
            Reject<InvalidOperationException>(() => probe.Speak("模拟错误", CancellationToken.None));
            var timer = Stopwatch.StartNew();
            using (var stop = new CancellationTokenSource(300))
                Reject<OperationCanceledException>(() => probe.Speak("模拟中断", stop.Token));
            Tests.Check(timer.ElapsedMilliseconds < 4000 && plays == 1, "kill only the mocked child on cancel");
            using (var wave = new MemoryStream())
            {
                probe.Synthesize(Sample, wave);
                VerifyWave(wave.ToArray(), 1);
                using (var muted = new MediaPlayer())
                using (var stop = new CancellationTokenSource(10000))
                {
                    muted.IsMuted = true;
                    muted.Volume = 0;
                    Tests.Check(muted.IsMuted && muted.Volume == 0, "refuse unmuted playback");
                    KokoroSpeech.PlayWave(muted, wave.ToArray(), stop.Token);
                    Tests.Check(muted.Source == null, "player released the synthetic stream");
                }
            }
            Console.WriteLine("PASS  mock process UTF-8 pipes, nonzero exit, cancellation, recovery and muted PCM end/release");
        }
    }
}
#endif

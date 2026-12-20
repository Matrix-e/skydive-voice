using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace SkydiveVoice
{
    // Keep the Windows order and IDs. A downloaded model alone never makes a voice available.
    internal sealed class SpeechCatalog
    {
        private readonly Func<string, int, string, CancellationToken, byte[]> render;
        private readonly Action<byte[], CancellationToken> play;
        public readonly LocalVoice[] Voices;

        public SpeechCatalog(LocalVoice[] windows, string root)
            : this(windows, KokoroWorker.Discover(root), KokoroSpeech.Play) { }

        internal SpeechCatalog(LocalVoice[] windows,
            Func<string, int, string, CancellationToken, byte[]> render, Action<byte[], CancellationToken> play)
        {
            this.render = render;
            this.play = play;
            Voices = render == null ? windows : windows.Concat(new[] {
                new LocalVoice("kokoro", "zf_001", "Kokoro · zf_001", "zh-CN"),
                new LocalVoice("kokoro", "zm_010", "Kokoro · zm_010", "zh-CN")
            }).ToArray();
        }

        public IVoiceOutput Create(string id, int rate)
        {
            var voice = LocalVoice.Resolve(Voices, id);
            if (voice.Engine == "kokoro")
                return new KokoroSpeech(voice.NativeId, rate, render, play);
            return WindowsSpeech.Create(voice.Id, rate);
        }
    }

    internal sealed class KokoroWorker
    {
        private readonly string python, script, root;
        private KokoroWorker(string root)
        {
            this.root = root;
            python = Path.Combine(root, @"runtime\kokoro\Scripts\python.exe");
            script = Path.Combine(root, @"kokoro\worker.py");
        }

#if TEST_CAPTURE
        internal static Func<string, int, string, CancellationToken, byte[]> Mock(string root, string interpreter)
        {
            return new KokoroWorker(root, interpreter).Run;
        }
        private KokoroWorker(string root, string interpreter)
        {
            this.root = root;
            python = interpreter;
            script = Path.Combine(root, @"tests\mock_kokoro.py");
        }
#endif

        public static Func<string, int, string, CancellationToken, byte[]> Discover(string root)
        {
            try
            {
                var worker = new KokoroWorker(root);
                string marker = Path.Combine(root, @"runtime\kokoro\skydive-zh.ok");
                if (!File.Exists(worker.python) || !File.Exists(worker.script) || !File.Exists(marker) ||
                    new FileInfo(marker).Length != 64) return null;
                using (var hash = SHA256.Create())
                using (var stream = File.OpenRead(worker.script))
                {
                    var digest = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                    if (digest != File.ReadAllText(marker)) return null;
                }
                string pack = Path.Combine(root, @"models\Kokoro-82M-v1.1-zh");
                foreach (string file in new[] { "config.json", "kokoro-v1_1-zh.pth", @"voices\zf_001.pt", @"voices\zm_010.pt" })
                    if (!File.Exists(Path.Combine(pack, file))) return null;
                return worker.Run;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static byte[] ReadResponse(Stream stream)
        {
            using (var input = new BinaryReader(stream, Encoding.ASCII, true))
            {
                if (input.ReadUInt32() != 0x314B5653) throw new InvalidDataException();
                int size = input.ReadInt32();
                if (size < 480 || size > KokoroSpeech.Limit || size % 2 != 0) throw new InvalidDataException();
                var pcm = input.ReadBytes(size);
                if (pcm.Length != size || stream.ReadByte() != -1) throw new InvalidDataException();
                return pcm;
            }
        }

        private byte[] Run(string id, int rate, string text, CancellationToken cancel)
        {
            // No shell, temporary audio, text arguments, downloads or inherited console.
            var info = new ProcessStartInfo(python, "-I -B -u \"" + script + "\" --render " +
                id + " " + rate.ToString(CultureInfo.InvariantCulture)) {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            var request = new UTF8Encoding(false, true).GetBytes(text);
            cancel.ThrowIfCancellationRequested();
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using (var process = new Process { StartInfo = info })
            {
                if (!process.Start()) throw new IOException();
                timeout.CancelAfter(120000);
                Action abort = () => {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                };
                using (timeout.Token.Register(abort))
                {
                    try
                    {
                        process.BeginErrorReadLine();
                        using (Stream pipe = process.StandardInput.BaseStream)
                            pipe.Write(request, 0, request.Length);
                        byte[] pcm = ReadResponse(process.StandardOutput.BaseStream);
                        process.WaitForExit();
                        if (process.ExitCode != 0 || timeout.IsCancellationRequested) throw new IOException();
                        return pcm;
                    }
                    finally { abort(); }
                }
            }
        }
    }

    internal sealed class KokoroSpeech : IVoiceOutput
    {
        internal const int Limit = 48000 * 180;
        private readonly string id;
        private readonly int rate;
        private readonly Func<string, int, string, CancellationToken, byte[]> render;
        private readonly Action<byte[], CancellationToken> play;

        internal KokoroSpeech(string id, int rate, Func<string, int, string, CancellationToken, byte[]> render,
            Action<byte[], CancellationToken> play)
        {
            if (id != "zf_001" && id != "zm_010") throw new ArgumentException("未知的本地音色。");
            if (rate < -10 || rate > 10) throw new ArgumentOutOfRangeException("rate");
            this.id = id;
            this.rate = rate;
            this.render = render;
            this.play = play;
        }

        private byte[] Wave(string text, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (String.IsNullOrWhiteSpace(text) || text.Length > 2048)
                throw new InvalidOperationException("Kokoro 每次需要 1 至 2048 个字符。");
            try
            {
                var pcm = render(id, rate, text, cancel);
                cancel.ThrowIfCancellationRequested();
                if (pcm == null || pcm.Length < 480 || pcm.Length > Limit || pcm.Length % 2 != 0 ||
                    !pcm.Any(b => b != 0)) throw new InvalidDataException();
                using (var buffer = new MemoryStream())
                using (var wave = new BinaryWriter(buffer))
                {
                    wave.Write(Encoding.ASCII.GetBytes("RIFF"));
                    wave.Write(36 + pcm.Length);
                    wave.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                    wave.Write(16);
                    wave.Write((short)1);
                    wave.Write((short)1);
                    wave.Write(24000);
                    wave.Write(48000);
                    wave.Write((short)2);
                    wave.Write((short)16);
                    wave.Write(Encoding.ASCII.GetBytes("data"));
                    wave.Write(pcm.Length);
                    wave.Write(pcm);
                    return buffer.ToArray();
                }
            }
            catch (Exception)
            {
                cancel.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Kokoro 本地合成失败，请检查模型和离线运行环境。");
            }
        }

        public void Synthesize(string text, Stream wave)
        {
            if (wave == null || !wave.CanWrite || !wave.CanSeek || wave.Length != 0)
                throw new ArgumentException("请提供空的可写 WAV 输出流。");
            var data = Wave(text, CancellationToken.None);
            wave.Position = 0;
            wave.Write(data, 0, data.Length);
        }

        public void Speak(string text, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (String.IsNullOrWhiteSpace(text)) return;
            var data = Wave(text, cancel);
            cancel.ThrowIfCancellationRequested();
            play(data, cancel);
            cancel.ThrowIfCancellationRequested();
        }

        internal static void Play(byte[] wave, CancellationToken cancel)
        {
            using (var player = new MediaPlayer()) PlayWave(player, wave, cancel);
        }

        internal static void PlayWave(MediaPlayer player, byte[] wave, CancellationToken cancel)
        {
            using (var audio = new InMemoryRandomAccessStream())
            {
                using (var writer = new DataWriter(audio))
                {
                    writer.WriteBytes(wave);
                    var operation = writer.StoreAsync();
                    var done = new TaskCompletionSource<bool>();
                    operation.Completed = (s, status) => done.TrySetResult(true);
                    try
                    {
                        try { done.Task.Wait(cancel); }
                        catch (OperationCanceledException)
                        {
                            operation.Cancel();
                            done.Task.Wait();
                            throw;
                        }
                        if (operation.GetResults() != wave.Length) throw new IOException();
                    }
                    finally { operation.Close(); writer.DetachStream(); }
                }
                cancel.ThrowIfCancellationRequested();
                audio.Seek(0);
                using (var source = MediaSource.CreateFromStream(audio, "audio/wav"))
                {
                    var ended = new TaskCompletionSource<bool>();
                    player.AutoPlay = false;
                    player.MediaEnded += (s, e) => ended.TrySetResult(true);
                    player.MediaFailed += (s, e) => ended.TrySetResult(false);
                    try
                    {
                        player.Source = source;
                        cancel.ThrowIfCancellationRequested();
                        player.Play();
                        if (!ended.Task.Wait(200000, cancel) || !ended.Task.Result)
                            throw new InvalidOperationException("本地音频播放失败。");
                    }
                    finally { player.Source = null; }
                }
            }
        }
    }
}

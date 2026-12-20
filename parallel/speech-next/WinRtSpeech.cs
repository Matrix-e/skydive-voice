using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace SkydiveVoice
{
    internal static class WinRtSpeech
    {
        internal static void Render(LocalVoice voice, int rate, string text, Stream destination,
            CancellationToken cancel)
        {
            using (var synth = new SpeechSynthesizer())
            {
                synth.Voice = SpeechSynthesizer.AllVoices.First(v =>
                    v.Id.Equals(voice.NativeId, StringComparison.OrdinalIgnoreCase));
                // Map the host's -10..10 to 0.5x..2x, preserving the default at zero.
                if (rate != 0) synth.Options.SpeakingRate = Math.Pow(2.0, rate / 10.0);
                cancel.ThrowIfCancellationRequested();
                using (var audio = Finish(synth.SynthesizeTextToStreamAsync(text), cancel))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (destination != null) CopyWave(audio, destination, cancel);
                    else
                    {
                        using (var player = new MediaPlayer()) Play(player, audio, cancel);
                    }
                }
            }
        }

        // Framework csc uses split Windows metadata. Bridge the WinRT completion
        // directly, and close the operation only once it reaches a terminal state.
        private static T Finish<T>(IAsyncOperation<T> operation, CancellationToken cancel)
        {
            var done = new TaskCompletionSource<bool>();
            try
            {
                operation.Completed = (sender, status) => done.TrySetResult(true);
                try { done.Task.Wait(cancel); }
                catch (OperationCanceledException)
                {
                    operation.Cancel();
                    done.Task.Wait();
                }
                // A cancellation can race with a successful result. Hand ownership
                // back to the caller's using block even in that case.
                return operation.GetResults();
            }
            finally { operation.Close(); }
        }

        private static void CopyWave(SpeechSynthesisStream audio, Stream output, CancellationToken cancel)
        {
            ulong remaining = audio.Size;
            if (remaining < 44) throw new InvalidDataException("本机语音返回的 WAV 数据不完整。");
            using (var reader = new DataReader(audio.GetInputStreamAt(0)))
            {
                byte[] block = new byte[32768];
                while (remaining > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    uint count = Finish(reader.LoadAsync((uint)Math.Min(remaining, (ulong)block.Length)), cancel);
                    cancel.ThrowIfCancellationRequested();
                    if (count == 0) throw new EndOfStreamException("本机语音流提前结束。");
                    if (count != block.Length) block = new byte[count];
                    reader.ReadBytes(block);
                    output.Write(block, 0, block.Length);
                    remaining -= count;
                }
            }
        }

        internal static void Play(MediaPlayer player, SpeechSynthesisStream audio, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var done = new TaskCompletionSource<Exception>();
            TypedEventHandler<MediaPlayer, object> ended = (sender, e) => done.TrySetResult(null);
            TypedEventHandler<MediaPlayer, MediaPlayerFailedEventArgs> failed = (sender, e) =>
                done.TrySetResult(e.ExtendedErrorCode ?? new InvalidOperationException("音频设备播放失败。"));
            using (var source = MediaSource.CreateFromStream(audio, audio.ContentType))
            {
                player.AutoPlay = false;
                player.MediaEnded += ended;
                player.MediaFailed += failed;
                try
                {
                    player.Source = source;
                    cancel.ThrowIfCancellationRequested();
                    player.Play();
                    done.Task.Wait(cancel);
                    cancel.ThrowIfCancellationRequested();
                    if (done.Task.Result != null) throw done.Task.Result;
                }
                finally
                {
                    player.MediaEnded -= ended;
                    player.MediaFailed -= failed;
                    player.Source = null; // Stop this player only, including on cancellation.
                }
            }
        }
    }
}

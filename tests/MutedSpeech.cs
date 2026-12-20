#if TEST_CAPTURE
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;
using Sapi = System.Speech.Synthesis;

namespace SkydiveVoice
{
    // This adapter never selects an audible endpoint. It feeds the same
    // WinRT stream to the PCM check and the host's player, with local mute
    // set and verified before assigning a media source.
    internal sealed class MutedSpeech : IVoiceOutput
    {
        private readonly LocalVoice voice;
        private int opened, playing, ended, failed, detached, canceled, synthesized;
        public int Playing { get { return Volatile.Read(ref playing); } }
        public int Ended { get { return Volatile.Read(ref ended); } }
        public int Canceled { get { return Volatile.Read(ref canceled); } }

        public MutedSpeech(LocalVoice selected)
        {
            Tests.Check(selected.IsChinese && selected.Engine == "winrt", "muted WinRT test voice");
            voice = selected;
        }

        private static T Finish<T>(IAsyncOperation<T> op)
        {
            var done = new TaskCompletionSource<bool>();
            op.Completed = (s, status) => done.TrySetResult(true);
            if (!done.Task.Wait(10000)) { op.Cancel(); done.Task.Wait(); }
            try { return op.GetResults(); }
            finally { op.Close(); }
        }

        private static void VerifyAudio(SpeechSynthesisStream audio)
        {
            Tests.Check(audio.Size > 44 && audio.Size <= 10000000, "invalid sample audio size");
            using (var input = new DataReader(audio.GetInputStreamAt(0)))
            using (var wave = new MemoryStream())
            {
                ulong remaining = audio.Size;
                while (remaining > 0)
                {
                    uint size = Finish<uint>(input.LoadAsync((uint)Math.Min(remaining, 32768UL)));
                    Tests.Check(size > 0, "short speech stream");
                    var data = new byte[size];
                    input.ReadBytes(data);
                    wave.Write(data, 0, data.Length);
                    remaining -= size;
                }
                wave.Position = 0;
                AudioTests.CheckPcm(wave);
            }
            audio.Seek(0);
        }

        public void Speak(string text, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using (var synth = new SpeechSynthesizer())
            {
                synth.Voice = SpeechSynthesizer.AllVoices.Single(v => v.Id == voice.NativeId);
                using (var audio = Finish(synth.SynthesizeTextToStreamAsync(text)))
                using (var player = new MediaPlayer())
                {
                    VerifyAudio(audio);
                    Interlocked.Increment(ref synthesized);
                    player.IsMuted = true;
                    player.Volume = 0;
                    Tests.Check(player.IsMuted && player.Volume == 0, "refuse unmuted playback");
                    int reachedPlaying = 0;
                    var session = player.PlaybackSession;
                    TypedEventHandler<MediaPlaybackSession, object> changed = (s, e) =>
                    {
                        if (s.PlaybackState == MediaPlaybackState.Playing &&
                            Interlocked.Exchange(ref reachedPlaying, 1) == 0)
                            Interlocked.Increment(ref playing);
                    };
                    player.MediaOpened += (s, e) => Interlocked.Increment(ref opened);
                    player.MediaEnded += (s, e) => Interlocked.Increment(ref ended);
                    player.MediaFailed += (s, e) => Interlocked.Increment(ref failed);
                    session.PlaybackStateChanged += changed;
                    try { WinRtSpeech.Play(player, audio, cancel); }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref canceled);
                        throw;
                    }
                    finally
                    {
                        session.PlaybackStateChanged -= changed;
                        Tests.Check(player.Source == null, "media source detached");
                        Interlocked.Increment(ref detached);
                    }
                }
            }
        }

        public void VerifyCounts(int completed, int interrupted)
        {
            int total = completed + interrupted;
            Console.WriteLine("EVENT  {0}  PCM={1} opened={2} playing={3} ended={4} canceled={5} failed={6} detached={7}",
                voice.DisplayName, synthesized, opened, playing, ended, canceled, failed, detached);
            Tests.Check(synthesized == total && opened == total && playing == total && ended == completed &&
                canceled == interrupted && failed == 0 && detached == total, "verified playback events");
        }

        public void Synthesize(string text, Stream wave) { throw new NotSupportedException(); }

        public static void Desktop(LocalVoice selected, string recognized)
        {
            int starts = 0, completed = 0, errors = 0;
            using (var synth = new Sapi.SpeechSynthesizer())
            using (var wave = new MemoryStream())
            using (var stop = new CancellationTokenSource(15000))
            {
                synth.SelectVoice(selected.DisplayName);
                Tests.Check(synth.Voice.Id == selected.NativeId, "desktop voice");
                synth.SetOutputToWaveStream(wave);
                synth.SpeakStarted += (s, e) => Interlocked.Increment(ref starts);
                synth.SpeakCompleted += (s, e) => {
                    if (e.Cancelled || e.Error != null) Interlocked.Increment(ref errors);
                    Interlocked.Increment(ref completed);
                };
                WindowsSpeech.Play(synth, new Sapi.Prompt(recognized, Sapi.SynthesisTextFormat.Text), stop.Token);
                synth.SetOutputToNull();
                wave.Position = 0;
                AudioTests.CheckPcm(wave);
            }
            Console.WriteLine("EVENT  {0}  SAPI memory stream started={1} completed={2} errors={3}",
                selected.DisplayName, starts, completed, errors);
            Tests.Check(starts == 1 && completed == 1 && errors == 0, "SAPI memory-only events");
        }
    }
}
#endif

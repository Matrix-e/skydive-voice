using System;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;

namespace SkydiveVoice
{
    // Optional stable reference for ScreenReader. Switch at an utterance boundary
    // without recreating its OCR loop, queue or ReadingTracker.
    internal sealed class SwitchableVoiceOutput : IVoiceOutput
    {
        private volatile WindowsSpeech current;

        public SwitchableVoiceOutput(string voiceId, int rate) { Select(voiceId, rate); }
        public WindowsSpeech Current { get { return current; } }

        public void Select(string voiceId, int rate)
        {
            // Create validates the entire replacement before publishing it.
            current = WindowsSpeech.Create(voiceId, rate);
        }

        public void Speak(string text, CancellationToken cancel) { current.Speak(text, cancel); }
        public void Synthesize(string text, Stream wave) { current.Synthesize(text, wave); }
    }

    // One output per selection. The host serializes calls and owns the stop token.
    internal sealed class WindowsSpeech : IVoiceOutput
    {
        public const string PreviewText = "你好，这是本地语音试听。今天阳光很好，我们去公园走走吧。";
        private readonly string requested;
        private readonly LocalVoice selected;
        public int Rate { get; private set; }

        // Legacy callers can construct the output even on machines without voices.
        public WindowsSpeech(int rate, string voiceName) : this(rate, voiceName, false) { }

        private WindowsSpeech(int rate, string requested, bool resolveNow)
        {
            if (rate < -10 || rate > 10)
                throw new ArgumentOutOfRangeException("rate", "语速必须在 -10 到 10 之间。");
            Rate = rate;
            this.requested = requested;
            if (resolveNow) selected = LocalVoice.Resolve(GetVoices(), requested);
        }

        public static LocalVoice[] GetVoices() { return LocalVoice.Enumerate(); }

        public static WindowsSpeech Create(string voiceId, int rate)
        {
            return new WindowsSpeech(rate, voiceId, true);
        }

        public LocalVoice Voice
        {
            get { return selected ?? LocalVoice.Resolve(GetVoices(), requested); }
        }

        public static string Describe()
        {
            var voices = GetVoices();
            return "本机朗读语音  " + (voices.Length == 0 ? "未找到" :
                String.Join("、", voices.Select(v => v.ToString())));
        }

        public void Preview(CancellationToken cancel)
        {
            CheckPreview(cancel);
            Speak(PreviewText, cancel);
        }

        public void SynthesizePreview(Stream wave, CancellationToken cancel)
        {
            CheckPreview(cancel);
            Synthesize(PreviewText, wave, cancel);
        }

        private void CheckPreview(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            // Some English-only desktop voices accept Chinese but emit only a WAV header.
            if (!Voice.IsChinese)
                throw new InvalidOperationException("所选音色未标为中文，请选择中文音色试听。");
        }

        public void Speak(string text, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!String.IsNullOrWhiteSpace(text)) Render(text, null, cancel);
        }

        public void Synthesize(string text, Stream wave)
        {
            Synthesize(text, wave, CancellationToken.None);
        }

        public void Synthesize(string text, Stream wave, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (wave == null) throw new ArgumentNullException("wave", "请提供 WAV 输出流。");
            if (!wave.CanWrite || !wave.CanSeek || wave.Length != 0)
                throw new ArgumentException("WAV 输出流必须为空、可写且可定位。", "wave");
            if (String.IsNullOrWhiteSpace(text)) throw new ArgumentException("合成文字不能为空。", "text");
            Render(text, wave, cancel);
        }

        private void Render(string text, Stream wave, CancellationToken cancel)
        {
            LocalVoice voice = Voice;
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (wave != null) wave.Position = 0;
                if (voice.Engine == "winrt") WinRtSpeech.Render(voice, Rate, text, wave, cancel);
                else Desktop(voice, text, wave, cancel);
                cancel.ThrowIfCancellationRequested();
            }
            catch (Exception e)
            {
                if (cancel.IsCancellationRequested) throw new OperationCanceledException("已停止朗读。", e, cancel);
                throw new InvalidOperationException(wave == null
                    ? "朗读失败，请检查所选音色和默认音频设备。"
                    : "合成失败，请检查所选音色和 WAV 输出流。", e);
            }
        }

        private void Desktop(LocalVoice voice, string text, Stream wave, CancellationToken cancel)
        {
            using (var synth = new SpeechSynthesizer())
            {
                synth.SelectVoice(voice.DisplayName);
                // SAPI selects by name. Reject a missing or ambiguous selection.
                if (!synth.Voice.Id.Equals(voice.NativeId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("所选桌面语音已变更，请重新选择。");
                synth.Rate = Rate;
                var prompt = new Prompt(text, SynthesisTextFormat.Text);
                cancel.ThrowIfCancellationRequested();
                if (wave == null) synth.SetOutputToDefaultAudioDevice();
                else synth.SetOutputToWaveStream(wave);

                if (wave != null && !cancel.CanBeCanceled) synth.Speak(prompt);
                else Play(synth, prompt, cancel);
                if (wave != null)
                {
                    synth.SetOutputToNull(); // Finalize RIFF lengths, leave wave open.
                    if (wave.Length <= 46) throw new InvalidDataException("音色未生成语音，请检查文字语种。");
                }
            }
        }

        // On a worker thread, SAPI dispatches completion independently of the caller.
        internal static void Play(SpeechSynthesizer synth, Prompt prompt, CancellationToken cancel)
        {
            var done = new TaskCompletionSource<SpeakCompletedEventArgs>();
            EventHandler<SpeakCompletedEventArgs> completed = (sender, e) => done.TrySetResult(e);
            synth.SpeakCompleted += completed;
            try
            {
                cancel.ThrowIfCancellationRequested();
                synth.SpeakAsync(prompt);
                try { done.Task.Wait(cancel); }
                catch (OperationCanceledException)
                {
                    synth.SpeakAsyncCancelAll();
                    throw;
                }
                cancel.ThrowIfCancellationRequested();
                if (done.Task.Result.Error != null) throw done.Task.Result.Error;
                if (done.Task.Result.Cancelled) throw new InvalidOperationException("播放意外中断。");
            }
            finally { synth.SpeakCompleted -= completed; }
        }
    }
}

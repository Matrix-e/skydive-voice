using System;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;

namespace SkydiveVoice
{
    // ScreenReader owns the queue. Each call owns just one local SAPI synthesizer.
    internal sealed class WindowsSpeech : IVoiceOutput
    {
        private readonly int rate;
        private readonly string voiceName;

        public WindowsSpeech(int rate, string voiceName)
        {
            if (rate < -10 || rate > 10)
                throw new ArgumentOutOfRangeException("rate", "语速必须在 -10 到 10 之间。");
            this.rate = rate;
            this.voiceName = (voiceName ?? "").Trim();
        }

        private static string[] ChineseVoices(SpeechSynthesizer synth)
        {
            return synth.GetInstalledVoices()
                .Where(v => v.Enabled && v.VoiceInfo.Culture.Name.Equals("zh-CN", StringComparison.OrdinalIgnoreCase))
                .Select(v => v.VoiceInfo.Name).ToArray();
        }

        public static string Describe()
        {
            try
            {
                using (var synth = new SpeechSynthesizer())
                {
                    string[] names = ChineseVoices(synth);
                    return "中文朗读语音  " + (names.Length == 0 ? "未找到" : String.Join("、", names));
                }
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("无法列出本机中文语音，请检查 Windows 语音组件。", e);
            }
        }

        public void Speak(string text, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (String.IsNullOrWhiteSpace(text)) return;
            Render(text, null, cancel);
        }

        public void Synthesize(string text, Stream wave)
        {
            if (wave == null) throw new ArgumentNullException("wave", "请提供 WAV 输出流。");
            if (!wave.CanWrite || !wave.CanSeek || wave.Length != 0)
                throw new ArgumentException("WAV 输出流必须为空、可写且可定位。", "wave");
            if (String.IsNullOrWhiteSpace(text))
                throw new ArgumentException("合成文字不能为空。", "text");
            Render(text, wave, CancellationToken.None);
        }

        private void Render(string text, Stream wave, CancellationToken cancel)
        {
            string error = "无法初始化 Windows 语音组件。";
            try
            {
                using (var synth = new SpeechSynthesizer())
                {
                    string[] voices = ChineseVoices(synth);
                    error = voices.Length == 0 ? "未找到可用的简体中文朗读语音。"
                        : "无法使用指定的简体中文语音，请检查 SV_VOICE。";
                    string name = voices.First(n => voiceName.Length == 0 ||
                        n.Equals(voiceName, StringComparison.OrdinalIgnoreCase));
                    synth.SelectVoice(name);
                    synth.Rate = rate;
                    // OCR text must never be interpreted as SSML.
                    error = "无法准备朗读内容，请检查文字格式。";
                    var prompt = new Prompt(text, SynthesisTextFormat.Text);
                    cancel.ThrowIfCancellationRequested();
                    if (wave != null)
                    {
                        error = "语音合成失败，请检查 WAV 输出流。";
                        wave.Position = 0;
                        synth.SetOutputToWaveStream(wave);
                        synth.Speak(prompt);
                        synth.SetOutputToNull(); // Finalize RIFF lengths without closing the caller's stream.
                    }
                    else
                    {
                        error = "朗读失败，请检查默认音频输出设备。";
                        synth.SetOutputToDefaultAudioDevice();
                        Play(synth, prompt, cancel);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                if (cancel.IsCancellationRequested)
                    throw new OperationCanceledException("已停止朗读。", e, cancel);
                throw new InvalidOperationException(error, e);
            }
        }

        // Run on a worker thread. Tests use the same completion/cancellation path with a silent sink.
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

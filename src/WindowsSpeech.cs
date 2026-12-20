using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;

namespace SkydiveVoice
{
    // Call from a worker thread. System.Speech dispatches completion events
    // through the current synchronization context.
    internal sealed class WindowsSpeech : IVoiceOutput
    {
        private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
        private readonly int rate;
        private readonly string voiceName;

        public WindowsSpeech(int rate, string voiceName)
        {
            if (rate < -10 || rate > 10) throw new ArgumentOutOfRangeException("rate");
            this.rate = rate;
            this.voiceName = (voiceName ?? "").Trim();
        }

        private static string[] Voices(SpeechSynthesizer synth)
        {
            return synth.GetInstalledVoices(Chinese).Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToArray();
        }

        public static string Describe()
        {
            using (var synth = new SpeechSynthesizer())
            {
                string[] voices = Voices(synth);
                return "中文朗读语音  " + (voices.Length == 0 ? "未找到" : string.Join("、", voices));
            }
        }

        public void Speak(string text, CancellationToken cancel)
        {
            Write(text, null, cancel);
        }

        public void Synthesize(string text, Stream wave)
        {
            if (wave == null) throw new ArgumentNullException("wave");
            Write(text, wave, CancellationToken.None);
        }

        private void Write(string text, Stream wave, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using (var synth = new SpeechSynthesizer())
            {
                string voice = Voices(synth).FirstOrDefault(v => voiceName.Length == 0 ||
                    v.Equals(voiceName, StringComparison.OrdinalIgnoreCase));
                if (voice == null) throw new InvalidOperationException(voiceName.Length == 0
                    ? "未找到可用的简体中文朗读语音。"
                    : "未找到简体中文语音“" + voiceName + "”，请检查配置。");
                try
                {
                    synth.SelectVoice(voice);
                    synth.Rate = rate;
                    if (wave != null)
                    {
                        synth.SetOutputToWaveStream(wave);
                        synth.Speak(text);
                        synth.SetOutputToNull(); // Finalize the WAV header before returning.
                        return;
                    }

                    synth.SetOutputToDefaultAudioDevice();
                    var done = new TaskCompletionSource<SpeakCompletedEventArgs>();
                    synth.SpeakCompleted += (sender, e) => done.TrySetResult(e);
                    cancel.ThrowIfCancellationRequested();
                    synth.SpeakAsync(text);
                    try
                    {
                        done.Task.Wait(cancel);
                        cancel.ThrowIfCancellationRequested();
                        if (done.Task.Result.Error != null) throw done.Task.Result.Error;
                    }
                    finally
                    {
                        if (!done.Task.IsCompleted) synth.SpeakAsyncCancelAll();
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    throw new InvalidOperationException(wave == null
                        ? "朗读失败，请检查默认音频输出设备。"
                        : "语音合成失败，请检查 WAV 输出流。", e);
                }
            }
        }
    }
}

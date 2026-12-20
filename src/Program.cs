using System;
using System.Windows.Forms;

namespace SkydiveVoice
{
    internal sealed class Settings
    {
        public readonly int IntervalMs;
        public readonly int StableFrames;
        public readonly string Language;
        public readonly int Rate;
        public readonly string Voice;

        public Settings(Func<string, string> read)
        {
            IntervalMs = Number(read, "SV_INTERVAL_MS", 650, 300, 5000);
            StableFrames = Number(read, "SV_STABLE_FRAMES", 2, 1, 6);
            Language = (read("SV_LANGUAGE") ?? "").Trim();
            Rate = Number(read, "SV_RATE", 0, -10, 10);
            Voice = (read("SV_VOICE") ?? "").Trim();
        }

        private static int Number(Func<string, string> read, string key, int fallback, int min, int max)
        {
            string raw = read(key);
            if (String.IsNullOrWhiteSpace(raw)) return fallback;
            int value;
            if (!Int32.TryParse(raw, out value) || value < min || value > max)
                throw new ArgumentException(key + " 需要填写 " + min + " 到 " + max + " 之间的整数。");
            return value;
        }
    }

    internal static class Program
    {
        // Keep voice selection and preview usable even without an OCR language.
        private sealed class LocalOcr : ITextRecognizer
        {
            private readonly string language;
            private ITextRecognizer recognizer;
            public LocalOcr(string language) { this.language = language; }
            public string Read(System.Drawing.Bitmap image)
            {
                if (recognizer == null) recognizer = new CaptionOcr(language);
                return recognizer.Read(image);
            }
        }

        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                // Reopening the launcher only restores the window. It never starts capture.
                bool first;
                using (var activate = new System.Threading.EventWaitHandle(false,
                    System.Threading.EventResetMode.AutoReset, @"Local\SkydiveVoice.ShowWindow.v2", out first))
                {
                    if (!first) { activate.Set(); return; }
                    var settings = new Settings(Environment.GetEnvironmentVariable);
                    var store = new VoiceStore(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SkydiveVoice.settings"));
                    LocalVoice[] installed;
                    try { installed = WindowsSpeech.GetVoices(); }
                    catch (InvalidOperationException) { installed = new LocalVoice[0]; }
                    var speech = new SpeechCatalog(installed, AppDomain.CurrentDomain.BaseDirectory);
                    using (var window = new VoiceWindow(settings, store,
                        new OverlaySource(new NativeOverlayWindows()), new LocalOcr(settings.Language),
                        speech.Voices, speech.Create, true))
                    using (var timer = new Timer { Interval = 300 })
                    {
                        timer.Tick += (s, e) =>
                        {
                            if (activate.WaitOne(0)) window.Restore();
                        };
                        timer.Start();
                        Application.Run(window);
                    }
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Skydive Voice", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
        }
    }
}

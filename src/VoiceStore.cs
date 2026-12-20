using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SkydiveVoice
{
    internal enum MonitorMode { Automatic, Paused, Stopped }

    internal sealed class VoicePreferences
    {
        public string Voice;
        public int Rate;
        public MonitorMode Mode;
    }

    // No text, pixels, window handles or selection coordinates are persisted.
    internal sealed class VoiceStore
    {
        private readonly string file;
        public VoiceStore(string file) { this.file = file; }

        public VoicePreferences Load(Settings defaults)
        {
            var fallback = new VoicePreferences { Voice = defaults.Voice, Rate = defaults.Rate };
            try
            {
                if (!File.Exists(file)) return fallback;
                fallback.Mode = MonitorMode.Stopped;
                if (new FileInfo(file).Length > 8192) return fallback;
                string[] lines = File.ReadAllLines(file);
                int rate;
                MonitorMode mode;
                if (lines.Length == 4 && lines[0] == "SV1" &&
                    Enum.TryParse(lines[1], out mode) && Enum.IsDefined(typeof(MonitorMode), mode) &&
                    Int32.TryParse(lines[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out rate) &&
                    rate >= -10 && rate <= 10)
                    return new VoicePreferences { Voice = lines[3], Rate = rate, Mode = mode };
            }
            catch (IOException) { fallback.Mode = MonitorMode.Stopped; }
            catch (UnauthorizedAccessException) { fallback.Mode = MonitorMode.Stopped; }
            return fallback;
        }

        public bool Save(VoicePreferences choice)
        {
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(temp, new[] { "SV1", choice.Mode.ToString(),
                    choice.Rate.ToString(CultureInfo.InvariantCulture), choice.Voice }, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}

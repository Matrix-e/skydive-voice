using System;
using System.IO;
using System.Text;
using System.Threading;

namespace SkydiveVoice
{
    internal static class AudioTests
    {
        public static void Run()
        {
            var speech = new WindowsSpeech(0, "");
            using (var wave = new MemoryStream())
            {
                speech.Synthesize("这是本地朗读测试。", wave);
                wave.Position = 0;
                CheckPcm(wave);
            }

            Expect<ArgumentOutOfRangeException>(() => new WindowsSpeech(11, ""));
            Expect<ArgumentOutOfRangeException>(() => new WindowsSpeech(-11, ""));
            var missing = new WindowsSpeech(0, "Nonexistent test voice");
            using (var wave = new MemoryStream())
                Expect<InvalidOperationException>(() => missing.Synthesize("测试", wave));
            // Pre-cancelled work must exit before voice selection or playback.
            Expect<OperationCanceledException>(() => missing.Speak("测试", new CancellationToken(true)));
        }

        private static void Expect<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("AudioTests expected " + typeof(T).Name);
        }

        // Check the actual PCM payload, excluding RIFF metadata and padding.
        internal static void CheckPcm(MemoryStream wave)
        {
            using (var reader = new BinaryReader(wave, Encoding.ASCII, true))
            {
                if (new string(reader.ReadChars(4)) != "RIFF" || reader.ReadUInt32() != wave.Length - 8 ||
                    new string(reader.ReadChars(4)) != "WAVE")
                    throw new Exception("Invalid WAV header");

                int bits = 0;
                while (wave.Position + 8 <= wave.Length)
                {
                    string tag = new string(reader.ReadChars(4));
                    int size = reader.ReadInt32();
                    long end = wave.Position + size;
                    if (size < 0 || end > wave.Length) throw new Exception("Invalid WAV chunk length");
                    if (tag == "fmt ")
                    {
                        if (size < 16 || reader.ReadUInt16() != 1) throw new Exception("Expected PCM");
                        wave.Position += 12;
                        bits = reader.ReadUInt16();
                    }
                    if (tag == "data")
                    {
                        if (bits != 8 && bits != 16) throw new Exception("Unexpected PCM format");
                        int active = 0;
                        while (wave.Position < end)
                        {
                            int sample = bits == 8 ? (reader.ReadByte() - 128) * 256 : reader.ReadInt16();
                            if (Math.Abs(sample) > 256) active++;
                        }
                        if (active < 100) throw new Exception("Synthesized WAV is silent or too short");
                        Console.WriteLine("TTS  {0} bytes, {1}-bit PCM, {2} active samples", size, bits, active);
                        return;
                    }
                    wave.Position = end + (size & 1);
                }
                throw new Exception("Missing WAV data");
            }
        }
    }
}

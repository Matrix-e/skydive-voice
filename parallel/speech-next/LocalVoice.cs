using System;
using System.Collections.Generic;
using System.Linq;
using DesktopSynth = System.Speech.Synthesis.SpeechSynthesizer;
using WinRtSynth = Windows.Media.SpeechSynthesis.SpeechSynthesizer;

namespace SkydiveVoice
{
    // Only copy metadata. Never retain a voice object owned by a disposed engine.
    internal sealed class LocalVoice
    {
        public string Id { get; private set; }
        public string DisplayName { get; private set; }
        public string Language { get; private set; }
        public string Engine { get; private set; }
        internal string NativeId { get; private set; }

        internal LocalVoice(string engine, string nativeId, string name, string language)
        {
            Engine = engine;
            NativeId = nativeId;
            Id = engine + ":" + nativeId;
            DisplayName = name;
            Language = language;
        }

        public bool IsChinese
        {
            get { return Language.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) ||
                Language.Equals("zh", StringComparison.OrdinalIgnoreCase); }
        }

        public override string ToString()
        {
            return DisplayName + " (" + Language + ", " + Engine + ")";
        }

        internal static LocalVoice[] Enumerate()
        {
            var voices = new List<LocalVoice>();
            Exception desktopError = null;
            try
            {
                using (var synth = new DesktopSynth())
                {
                    foreach (var item in synth.GetInstalledVoices().Where(v => v.Enabled))
                    {
                        var v = item.VoiceInfo;
                        voices.Add(new LocalVoice("sapi", v.Id, v.Name, v.Culture.Name));
                    }
                }
            }
            catch (Exception e) { desktopError = e; }

            // Either engine can be unavailable independently on a Windows installation.
            try
            {
                foreach (var v in WinRtSynth.AllVoices)
                    voices.Add(new LocalVoice("winrt", v.Id, v.DisplayName, v.Language));
            }
            catch (Exception e)
            {
                if (desktopError != null && voices.Count == 0)
                    throw new InvalidOperationException("无法列出本机语音，请检查 Windows 语音组件。",
                        new AggregateException(desktopError, e));
            }

            return voices.Where(v => !String.IsNullOrWhiteSpace(v.NativeId) &&
                    !String.IsNullOrWhiteSpace(v.DisplayName) && !String.IsNullOrWhiteSpace(v.Language))
                .GroupBy(v => v.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .OrderByDescending(v => v.Language.Equals("zh-CN", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(v => v.IsChinese)
                .ThenBy(v => v.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static LocalVoice Resolve(LocalVoice[] voices, string requested)
        {
            if (voices.Length == 0) throw new InvalidOperationException("本机没有可用的朗读语音。");
            string key = (requested ?? "").Trim();
            if (key.Length == 0)
            {
                var chinese = voices.FirstOrDefault(v => v.Language.Equals("zh-CN", StringComparison.OrdinalIgnoreCase));
                if (chinese == null) throw new InvalidOperationException("未找到简体中文语音，请手动选择其他本机音色。");
                return chinese;
            }
            var exact = voices.FirstOrDefault(v => v.Id.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            // Older SV_VOICE preferences contain a display name. Never guess between namesakes.
            var byName = voices.Where(v => v.DisplayName.Equals(key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (byName.Length == 1) return byName[0];
            if (byName.Length > 1) throw new InvalidOperationException("有多个同名音色，请按音色 ID 选择。");
            throw new InvalidOperationException("所选音色不可用，请刷新列表并重新选择。");
        }
    }
}

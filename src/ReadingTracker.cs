using System;
using System.Collections.Generic;
using System.Text;

namespace SkydiveVoice
{
    // One tracker per selected region. Only normalized text is used for matching.
    internal sealed class ReadingTracker
    {
        private const int HistorySize = 8;
        private readonly int stableFrames;
        private readonly List<string> recent = new List<string>();
        private Frame previous;
        private string candidate;
        private int matches;

        public ReadingTracker(int stableFrames)
        {
            if (stableFrames < 1) throw new ArgumentOutOfRangeException("stableFrames");
            this.stableFrames = stableFrames;
        }

        public void Reset()
        {
            recent.Clear();
            previous = null;
            candidate = null;
            matches = 0;
        }

        public string Observe(string text)
        {
            Frame frame = new Frame(text);
            if (candidate != frame.Key)
            {
                candidate = frame.Key;
                matches = 0;
            }
            // Blanks interrupt stability but keep the last reading and history.
            if (candidate.Length == 0 || matches == stableFrames || ++matches < stableFrames)
                return null;

            int overlap = previous == null ? 0 : Overlap(previous, frame);
            // Keep the longer frame as a reference through temporary clipping.
            if (overlap == frame.Key.Length) return null;
            previous = frame;
            bool seen = recent.Remove(frame.Key);
            recent.Add(frame.Key);
            if (recent.Count > HistorySize) recent.RemoveAt(0);
            if (seen) return null;

            return overlap == 0 ? frame.Text : frame.Text.Substring(frame.Positions[overlap]);
        }

        private static int Overlap(Frame before, Frame after)
        {
            if (after.Key.StartsWith(before.Key, StringComparison.Ordinal))
                return before.Key.Length;
            if (after.Key.Length >= 3 && before.Key.StartsWith(after.Key, StringComparison.Ordinal))
                return after.Key.Length;

            // A scrolled frame can start with the tail of the previous one.
            // Require explicit boundaries for short matches to avoid losing e.g. 好 in 你好 → 好的.
            int length = Math.Min(before.Key.Length, after.Key.Length);
            for (int count = length; count > 0; count--)
            {
                int start = before.Key.Length - count;
                if (String.CompareOrdinal(before.Key, start, after.Key, 0, count) != 0) continue;
                if (count >= 3 || (before.Boundary(start) && after.Boundary(count))) return count;
            }
            return 0;
        }

        private sealed class Frame
        {
            public readonly string Text;
            public readonly string Key;
            // Maps a normalized character offset back to the original OCR text for speech.
            public readonly int[] Positions;

            public Frame(string text)
            {
                Text = (text ?? "").Trim();
                Positions = new int[Text.Length];
                var key = new StringBuilder(Text.Length);
                for (int i = 0; i < Text.Length; i++)
                {
                    char c = Text[i];
                    if (Char.IsWhiteSpace(c) || "，,。！？!?；;：:、…“”‘’\"'（）()【】「」《》".IndexOf(c) >= 0)
                        continue;
                    // Keep a decimal point between digits so 1.5 and 15 differ.
                    if (c == '.' && (i == 0 || i + 1 == Text.Length ||
                        !Char.IsDigit(Text[i - 1]) || !Char.IsDigit(Text[i + 1]))) continue;
                    Positions[key.Length] = i;
                    key.Append(c);
                }
                Key = key.ToString();
            }

            public bool Boundary(int offset)
            {
                if (offset == 0 || offset == Key.Length) return true;
                for (int i = Positions[offset - 1] + 1; i < Positions[offset]; i++)
                    if ("\r\n。！？.!?；;".IndexOf(Text[i]) >= 0) return true;
                return false;
            }
        }
    }
}

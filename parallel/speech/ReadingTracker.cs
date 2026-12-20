using System;
using System.Collections.Generic;
using System.Text;

namespace SkydiveVoice
{
    // One serial observer per region. The host creates a fresh instance on start.
    internal sealed class ReadingTracker
    {
        private const int HistorySize = 8;
        private readonly int stableFrames;
        private readonly List<string> recent = new List<string>(HistorySize);
        private Frame previous;
        private string candidate;
        private int matches;

        public ReadingTracker(int stableFrames)
        {
            if (stableFrames < 1 || stableFrames > 6)
                throw new ArgumentOutOfRangeException("stableFrames", "稳定帧数必须在 1 到 6 之间。");
            this.stableFrames = stableFrames;
        }

        public void Reset()
        {
            previous = null;
            recent.Clear();
            candidate = null;
            matches = 0;
        }

        public string Observe(string text)
        {
            var frame = new Frame(text);
            if (candidate != frame.Key)
            {
                candidate = frame.Key;
                matches = 0;
            }
            // A blank (including a covered region) interrupts only the pending run.
            if (candidate.Length == 0 || matches == stableFrames) return null;
            if (++matches < stableFrames) return null;

            // A cropped view must not replace the longer reference. Otherwise
            // restoring the region could read the clipped part a second time.
            if (previous != null && previous.Contains(frame.Key)) return null;

            bool seen = recent.Remove(frame.Key);
            int skip = seen || previous == null ? 0 : PreviouslyRead(frame);

            previous = frame;
            if (recent.Count == HistorySize) recent.RemoveAt(0);
            recent.Add(frame.Key);
            return seen ? null : frame.Addition(skip);
        }

        private int PreviouslyRead(Frame frame)
        {
            int skip = Overlap(previous, frame);
            // A recently visited page can return with new text already appended.
            foreach (string key in recent)
                if (key.Length > skip && key.Length < frame.Key.Length &&
                    (key.Length >= 3 || frame.Boundary(key.Length)) &&
                    frame.Key.StartsWith(key, StringComparison.Ordinal))
                    skip = key.Length;

            // Overlapping views A/B and B/C cover A/B/C when more lines fit again.
            // Require shared content, not mere adjacency: A/B/B can be a new reply.
            if (skip == 0 || !frame.Boundary(skip)) return skip;
            foreach (string key in recent)
            {
                if (key.Length >= frame.Key.Length) continue;
                int start = frame.Key.IndexOf(key, StringComparison.Ordinal);
                int end = start + key.Length;
                if (start > 0 && start < skip && end > skip && frame.Boundary(start) && frame.Boundary(end))
                    skip = end;
            }
            return skip;
        }

        private static int Overlap(Frame before, Frame after)
        {
            if (after.Key.StartsWith(before.Key, StringComparison.Ordinal)) return before.Key.Length;

            // First skip any unchanged complete lines (e.g. a fixed heading).
            // Never discard a common partial word from two different replies.
            int head = 0;
            int limit = Math.Min(before.Key.Length, after.Key.Length);
            for (int i = 0; i < limit && before.Key[i] == after.Key[i]; i++)
                if (before.Boundary(i + 1) && after.Boundary(i + 1)) head = i + 1;

            // Match the old suffix against the new prefix after the heading.
            // KMP keeps long, repetitive OCR frames linear even without a match.
            int size = limit - head;
            int[] failure = new int[size];
            for (int i = 1, k = 0; i < size; i++)
            {
                while (k > 0 && after.Key[head + i] != after.Key[head + k]) k = failure[k - 1];
                if (after.Key[head + i] == after.Key[head + k]) k++;
                failure[i] = k;
            }
            int count = 0;
            for (int i = before.Key.Length - size; i < before.Key.Length; i++)
            {
                while (count > 0 && before.Key[i] != after.Key[head + count]) count = failure[count - 1];
                if (before.Key[i] == after.Key[head + count]) count++;
            }
            // 甲\n乙 → 乙\n丙 overlaps. 你好 → 好的 does not.
            while (count > 0)
            {
                int start = before.Key.Length - count;
                bool whole = before.Boundary(start) && after.Boundary(head + count);
                if (!before.InNumber(start) && (count >= 3 || whole)) break;
                count = failure[count - 1];
            }
            return head + count;
        }

        private sealed class Frame
        {
            private readonly string text;
            private readonly int[] positions;
            public readonly string Key;

            public Frame(string input)
            {
                text = (input ?? "").Trim();
                positions = new int[text.Length];
                var key = new StringBuilder(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c >= '！' && c <= '～') c = (char)(c - 0xFEE0);
                    if (Char.IsWhiteSpace(c) || Char.IsControl(c) ||
                        "\u200B\uFEFF,。!?;:、…“”‘’\"'()[]{}【】「」『』《》〈〉~—".IndexOf(c) >= 0) continue;
                    if (c == '.' && !(AdjacentDigit(i, -1) && AdjacentDigit(i, 1))) continue;
                    positions[key.Length] = i;
                    key.Append(c);
                }
                Key = key.ToString();
            }

            private bool AdjacentDigit(int index, int step)
            {
                index += step;
                while (index >= 0 && index < text.Length && (text[index] == ' ' || text[index] == '　'))
                    index += step;
                return index >= 0 && index < text.Length && Char.IsDigit(text[index]);
            }

            public bool Boundary(int offset)
            {
                if (offset == 0 || offset == Key.Length) return true;
                for (int i = positions[offset - 1] + 1; i < positions[offset]; i++)
                    if ("\r\n。！？.!?；;．".IndexOf(text[i]) >= 0) return true;
                return false;
            }

            public bool Contains(string key)
            {
                int start = Key.IndexOf(key, StringComparison.Ordinal);
                while (start >= 0)
                {
                    int end = start + key.Length;
                    if ((key.Length >= 3 && !InNumber(start) && !InNumber(end)) ||
                        (Boundary(start) && Boundary(end))) return true;
                    start = Key.IndexOf(key, start + 1, StringComparison.Ordinal);
                }
                return false;
            }

            public bool InNumber(int offset)
            {
                if (offset == 0 || offset == Key.Length) return false;
                if (Key[offset] == '.' || Key[offset - 1] == '.') return true;
                char left = Key[offset - 1];
                return (Char.IsDigit(left) || left == '-' || left == '+' || left == '−') &&
                    Char.IsDigit(Key[offset]) && positions[offset - 1] + 1 == positions[offset];
            }

            public string Addition(int offset)
            {
                if (offset == 0) return text;
                if (offset == Key.Length) return null;
                // Extending 1 to 1.5 should say the number, not a detached decimal fraction.
                while (InNumber(offset)) offset--;
                int start = positions[offset];
                while (start > 0 && "“‘（【「『《〈".IndexOf(text[start - 1]) >= 0) start--;
                return text.Substring(start);
            }
        }
    }
}

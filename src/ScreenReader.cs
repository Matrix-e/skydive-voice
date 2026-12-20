using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace SkydiveVoice
{
    internal sealed class ScreenReader
    {
        private readonly ITextRecognizer ocr;
        private readonly IVoiceOutput voice;
        private readonly Settings settings;

        public ScreenReader(ITextRecognizer ocr, IVoiceOutput voice, Settings settings)
        {
            this.ocr = ocr;
            this.voice = voice;
            this.settings = settings;
        }

        // Only capture and OCR run off the UI thread. The caller owns the UI callbacks.
        private Task<string> ReadAsync(Func<Bitmap> capture, CancellationToken token)
        {
            return Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using (Bitmap image = capture())
                {
                    token.ThrowIfCancellationRequested();
                    return ocr.Read(image) ?? "";
                }
            }, token);
        }

        public async Task PreviewAsync(Func<Bitmap> sample, Action<string> display, CancellationToken token)
        {
            string text = await ReadAsync(sample, token);
            token.ThrowIfCancellationRequested();
            if (String.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("未能识别示例文字。");
            display(text);
            await Task.Run(() => voice.Speak(text, token), token);
        }

        public async Task WatchAsync(Func<Bitmap> capture, Func<bool> covered, Action<string> display,
            Action<bool> showCoverage, CancellationToken stop)
        {
            // A fresh queue and tracker per start. Either worker failing stops its peer.
            using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop))
            using (var pending = new BlockingCollection<string>(3))
            {
                var token = lifetime.Token;
                var speaker = Task.Run(() =>
                {
                    try
                    {
                        foreach (string text in pending.GetConsumingEnumerable(token))
                        {
                            token.ThrowIfCancellationRequested();
                            voice.Speak(text, token);
                        }
                    }
                    finally { lifetime.Cancel(); }
                }, token);
                var scanner = ScanAsync(capture, covered, display, showCoverage, pending, lifetime);
                await Task.WhenAll(speaker, scanner);
            }
        }

        private async Task ScanAsync(Func<Bitmap> capture, Func<bool> covered, Action<string> display,
            Action<bool> showCoverage, BlockingCollection<string> pending, CancellationTokenSource lifetime)
        {
            var tracker = new ReadingTracker(settings.StableFrames);
            var token = lifetime.Token;
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    bool blocked = covered();
                    showCoverage(blocked);
                    if (blocked) tracker.Observe("");
                    // Don't let slow playback create an unbounded backlog of old messages.
                    else if (pending.Count < pending.BoundedCapacity)
                    {
                        string text = await ReadAsync(capture, token);
                        token.ThrowIfCancellationRequested();
                        if (covered()) tracker.Observe("");
                        else
                        {
                            display(text);
                            string addition = tracker.Observe(text);
                            if (!String.IsNullOrWhiteSpace(addition)) pending.Add(addition, token);
                        }
                    }
                    await Task.Delay(settings.IntervalMs, token);
                }
            }
            finally { lifetime.Cancel(); }
        }
    }
}

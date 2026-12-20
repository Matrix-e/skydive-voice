using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace SkydiveVoice
{
    // One monitor for the lifetime of the form. Only the monitor thread touches
    // the source, tracker and queue. The speaker never owns window handles.
    internal sealed class OverlayReader
    {
        private readonly IOverlaySource source;
        private readonly ITextRecognizer ocr;
        private volatile IVoiceOutput voice;
        private readonly ReadingTracker tracker;
        private readonly int interval;
        private sealed class Segment
        {
            public string Frame, Addition;
        }

        // Observe advances the deduplication state at enqueue time. Keep a
        // bounded record of confirmed completions so cancellation can undo
        // speculative observations without submitting old text for playback.
        private readonly Queue<string> completed = new Queue<string>();
        private readonly Queue<Segment> pending = new Queue<Segment>();
        private readonly int stableFrames;
        private Segment active;
        private long identity;
        private Task playing;
        private CancellationTokenSource sound;
        private bool noText;

        // Non-text, per-watch totals. "Completed" means that Speak returned
        // successfully. It is not a measurement at the speakers.
        public int Requested { get; private set; }
        public int Completed { get; private set; }
        public int Interrupted { get; private set; }
        public int Failed { get; private set; }
        public int Polls { get; private set; }
        public string Rejection { get; private set; }
#if TEST_CAPTURE
        // A simulated monitor advances virtual time without sleeping.
        internal Func<int, bool> TestWait { get; set; }
#endif

        public OverlayReader(IOverlaySource source, ITextRecognizer ocr, IVoiceOutput voice, Settings settings)
        {
            this.source = source;
            this.ocr = ocr;
            this.voice = voice;
            interval = settings.IntervalMs;
            stableFrames = settings.StableFrames;
            tracker = new ReadingTracker(stableFrames);
        }

        // Call only after the previous WatchAsync has exited. Pause preserves
        // already observed text. A deliberate stop clears the session.
        public void Reset() { tracker.Reset(); completed.Clear(); identity = 0; }

        public void Select(IVoiceOutput output) { voice = output; }

        public Task WatchAsync(IProgress<Detection> progress, CancellationToken stop)
        {
            Polls = Requested = Completed = Interrupted = Failed = 0;
            Rejection = null;
            return Task.Run(() => Watch(progress, stop), stop);
        }

        private void Watch(IProgress<Detection> progress, CancellationToken stop)
        {
            Detection? reported = null;
            int lastEvents = 0, pendingPolls = 0;
            Func<int, bool> wait = stop.WaitHandle.WaitOne;
#if TEST_CAPTURE
            if (TestWait != null) wait = TestWait;
#endif
            try
            {
                while (true)
                {
                    stop.ThrowIfCancellationRequested();
                    ReadOne(stop);
                    Polls++;
                    pendingPolls = source.Status == Detection.Pending ? pendingPolls + 1 : 0;
                    for (int elapsed = 0; elapsed < interval; )
                    {
                        stop.ThrowIfCancellationRequested();
                        if (playing != null && playing.IsCompleted) Finish(false);
                        if (playing != null || pending.Count > 0)
                        {
                            if (!source.Confirm()) Silence();
                            else if (playing == null)
                            {
                                var next = active = pending.Dequeue();
                                sound = CancellationTokenSource.CreateLinkedTokenSource(stop);
                                var token = sound.Token;
                                Requested++;
                                playing = Task.Run(() => {
                                    token.ThrowIfCancellationRequested();
                                    voice.Speak(next.Addition, token);
                                }, token);
                            }
                        }
                        var state = noText && source.Status == Detection.Found ? Detection.NoText : source.Status;
                        int events = Requested + Completed + Interrupted + Failed;
                        bool rechecking = state == Detection.Unconfirmed || state == Detection.LayoutUnknown ||
                            state == Detection.SetChanged || state == Detection.Retrying;
                        if (reported != state || lastEvents != events || Rejection != source.Rejection ||
                            (rechecking && elapsed == 0 && Polls % 4 == 0))
                        {
                            reported = state;
                            lastEvents = events;
                            Rejection = source.Rejection;
                            progress.Report(state);
                        }
                        // Faster retries only where no text was admitted. Once
                        // OCR succeeds the configured stability cadence applies.
                        int delay = interval - elapsed;
                        if (playing != null) delay = Math.Min(150, delay);
                        else if (state == Detection.LayoutUnknown) delay = Math.Min(200, delay);
                        else if (state == Detection.CheckingLayout ||
                            (state == Detection.Pending && pendingPolls <= 3)) delay = Math.Min(100, delay);
                        if (wait(delay)) stop.ThrowIfCancellationRequested();
                        if (playing == null) break;
                        elapsed += delay;
                    }
                }
            }
            finally
            {
                try { Silence(); }
                finally { source.EndWatch(); }
            }
        }

        private void ReadOne(CancellationToken stop)
        {
            noText = false;
            using (Bitmap frame = source.Next())
            {
                stop.ThrowIfCancellationRequested();
                if (frame == null || source.Status != Detection.Found || source.Identity == 0)
                {
                    Silence();
                    return;
                }
                if (identity != source.Identity)
                {
                    Silence();
                    Reset();
                    identity = source.Identity;
                }
                if (pending.Count >= 3) { tracker.Observe(null); return; }
                string text = ocr.Read(frame);
                stop.ThrowIfCancellationRequested();
                if (!source.Confirm()) { Silence(); return; }
                if (String.IsNullOrWhiteSpace(text)) { noText = true; Silence(); return; }
                string addition = tracker.Observe(text);
                if (!String.IsNullOrWhiteSpace(addition))
                    pending.Enqueue(new Segment { Frame = text, Addition = addition });
            }
        }

        private void Silence()
        {
            bool dropped = pending.Count != 0;
            pending.Clear();
            if (playing != null) Finish(true);
            if (dropped) RestoreCompleted();
            tracker.Observe(null);
        }

        private void RestoreCompleted()
        {
            tracker.Reset();
            foreach (string text in completed)
                for (int i = 0; i < stableFrames; i++) tracker.Observe(text);
            tracker.Observe(null);
        }

        private void Finish(bool interrupt)
        {
            bool success = false;
            try
            {
                if (interrupt && !playing.IsCompleted) sound.Cancel();
                playing.GetAwaiter().GetResult();
                Completed++;
                completed.Enqueue(active.Frame);
                if (completed.Count > 8) completed.Dequeue();
                success = true;
            }
            catch (OperationCanceledException)
            {
                if (!sound.IsCancellationRequested) { Failed++; throw; }
                Interrupted++;
            }
            catch { Failed++; throw; }
            finally
            {
                if (!success) RestoreCompleted();
                sound.Dispose();
                sound = null;
                playing = null;
                active = null;
            }
        }
    }
}

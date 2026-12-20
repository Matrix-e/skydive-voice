using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace SkydiveVoice
{
    internal enum Detection
    {
        Waiting, Pending, LayerReady, Unclear, Unconfirmed, LayoutUnknown, CheckingLayout, SetChanged, RegionChanged,
        Ambiguous, Obstructed, Retrying, Unsupported, Found, NoText
    }

    internal interface IOverlaySource
    {
        Bitmap Next();
        bool Confirm();
        void EndWatch();
        Detection Status { get; }
        string Rejection { get; }
        long Identity { get; }
    }

    // Verified on the user-supplied annotation. Fail closed on different builds.
    // Reject ordinary application windows before requesting ANY pixels.
    internal sealed class OverlayCandidate
    {
        public IntPtr Handle;
        public uint Process;
        public string Package, ClassName;
        public bool HasTitle, Owned;
        public int Style, Extended;
        public bool Visible;
        public Rectangle Bounds;
        public readonly List<Rectangle> Above = new List<Rectangle>();

        public const int Popup = unchecked((int)0x80000000);
        public const string OverlayClass = "OpenAI.Skydive.Overlay";
        // Topmost, click-through, tool, layered, no redirection bitmap and no activation.
        public const int Required = 0x8 | 0x20 | 0x80 | 0x80000 | 0x200000 | 0x08000000;

        public static bool StyleMatches(int style, int extra)
        {
            return (style & Popup) != 0 && (style & (0x00c00000 | 0x40000000)) == 0 &&
                (extra & Required) == Required;
        }

        public static bool KnownPackage(string family)
        {
            return String.Equals(family, "OpenAI.Codex_2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase);
        }

        // Only fixed categories leave the verifier, never titles, coordinates
        // or process identifiers. The same checks guard all entry points.
        public string Rejection()
        {
            if (!Visible) return "可见性或捕获保护状态未通过";
            if (Handle == IntPtr.Zero || Process == 0 || !KnownPackage(Package)) return "进程或应用包身份未通过";
            if (!StyleMatches(Style, Extended) || ClassName != OverlayClass) return "窗口类型或样式不符";
            if (HasTitle || Owned) return "窗口标题或从属关系不符";
            if (Bounds.Width < 24 || Bounds.Height < 12 || Bounds.Width > 8192 || Bounds.Height > 4320 ||
                (long)Bounds.Width * Bounds.Height > 10000000) return "图层尺寸超出支持范围";
            return null;
        }

        public bool Eligible() { return Rejection() == null; }

        public OverlayCandidate Snapshot()
        {
            // Candidate providers may reuse their objects. Retain only the
            // attributes compared by Same, never a previous occlusion list.
            return new OverlayCandidate { Handle = Handle, Process = Process, Package = Package,
                ClassName = ClassName, Style = Style, Extended = Extended, Bounds = Bounds,
                Visible = Visible, HasTitle = HasTitle, Owned = Owned };
        }

        public bool Same(OverlayCandidate other)
        {
            return other != null && other.Eligible() && Handle == other.Handle && Process == other.Process &&
                ClassName == other.ClassName && Package == other.Package && Bounds == other.Bounds &&
                Style == other.Style && Extended == other.Extended;
        }
    }

    // Only a valid frame with alpha == 0 everywhere is evidence of an empty
    // surface. All other non-caption states stop arbitration before OCR.
    internal enum LayerState { Pending, Empty, Caption, Unclear, Unavailable, Denied }

    internal interface IOverlayLayer : IDisposable
    {
        LayerState Refresh(out Rectangle region);
        Bitmap CopyCaption();
    }

    internal interface IOverlayWindows
    {
        IEnumerable<OverlayCandidate> Candidates();
        bool IsDisplay(Rectangle bounds);
        bool OnScreen(Rectangle content);
        IOverlayLayer Open(OverlayCandidate candidate);
    }

    internal sealed class OverlaySource : IOverlaySource
    {
        private sealed class Slot
        {
            public OverlayCandidate Target;
            public IOverlayLayer Layer;
            public long OpenedAt, RetryAt;
            public int Failures, Changes;

            public void Retry(long now)
            {
                Close();
                Changes = 0;
                RetryAt = now + Math.Min(30000, 1000 << Failures);
                Failures = Math.Min(Failures + 1, 5);
            }

            public void Healthy(long now)
            {
                Changes = 0;
                if (now - OpenedAt >= 10000) Failures = 0;
            }

            public void Close()
            {
                var old = Layer;
                Layer = null;
                if (old != null) old.Dispose();
            }
        }

        private readonly IOverlayWindows windows;
        private readonly Func<long> milliseconds;
        private readonly Dictionary<IntPtr, Slot> slots = new Dictionary<IntPtr, Slot>();
        private readonly Dictionary<IntPtr, uint> denied = new Dictionary<IntPtr, uint>();
        private readonly List<Rectangle> tools = new List<Rectangle>();
        private bool layoutLost;
        private List<OverlayCandidate> proposedCanvases;
        private OverlayCandidate last, verified;
        private Rectangle visibleArea;
        private long generation;
        public Detection Status { get; private set; }
        public string Rejection { get; private set; }
        public long Identity { get; private set; }

        public OverlaySource(IOverlayWindows windows, Func<long> clock = null)
        {
            this.windows = windows;
            var elapsed = Stopwatch.StartNew();
            milliseconds = clock ?? (() => elapsed.ElapsedMilliseconds);
        }

        internal static bool CannotRetry(Exception error)
        {
            return error is UnauthorizedAccessException || error is NotSupportedException ||
                error is OperationCanceledException || error is System.Security.SecurityException ||
                error.HResult == unchecked((int)0x80070005) || error.HResult == unchecked((int)0x800704C7) ||
                error.HResult == unchecked((int)0x80004004);
        }

        private bool Denied(OverlayCandidate target)
        {
            uint process;
            return denied.TryGetValue(target.Handle, out process) && process == target.Process;
        }

        private void Fault(Slot slot, bool permanent)
        {
            if (permanent)
            {
                denied[slot.Target.Handle] = slot.Target.Process;
                slot.Close();
                Status = Detection.Unsupported;
            }
            else
            {
                slot.Retry(milliseconds());
                Status = Detection.Retrying;
            }
        }

        // Only display-sized layers are supported as annotation canvases.
        // A small same-process square was observed alongside them. Its role
        // is not known, so never capture it and treat overlaps as obstructions.
        private List<OverlayCandidate> Canvases()
        {
            tools.Clear();
            var group = new List<OverlayCandidate>();
            var others = new List<OverlayCandidate>();
            var handles = new HashSet<IntPtr>();
            uint process = 0;
            foreach (var item in windows.Candidates())
            {
                Rejection = item.Rejection();
                if (Rejection != null) { Status = Detection.Unconfirmed; return null; }
                if ((process != 0 && process != item.Process) || !handles.Add(item.Handle))
                { Status = Detection.Ambiguous; return null; }
                process = item.Process;
                if (!windows.IsDisplay(item.Bounds)) { others.Add(item); continue; }
                if (group.Exists(c => c.Bounds.IntersectsWith(item.Bounds)))
                { Status = Detection.Ambiguous; return null; }
                group.Add(item);
            }
            foreach (var other in others)
            {
                var box = other.Bounds;
                var canvas = group.Find(c => c.Bounds.Contains(box));
                if (group.Count == 0) Rejection = "没有图层与整块显示器边界吻合";
                else if (canvas == null)
                    Rejection = group.FindAll(c => c.Bounds.IntersectsWith(box)).Count > 1
                        ? "额外窗口横跨多个图层" : "额外窗口未完全落在图层内";
                else if (box.Width != box.Height) Rejection = "额外窗口长宽不等";
                else if (box.Width > Math.Min(canvas.Bounds.Width, canvas.Bounds.Height) / 8)
                    Rejection = "额外方窗超出尺寸限制";
                else if (other.Style != canvas.Style || other.Extended != canvas.Extended)
                    Rejection = "额外方窗与图层样式不符";
                if (Rejection != null)
                { Status = Detection.LayoutUnknown; return null; }
                tools.Add(box);
            }
            if (group.Count == 0) return null;
            return group;
        }

        private bool Sync(List<OverlayCandidate> group, bool confirming)
        {
            bool changed = false;
            foreach (var key in new List<IntPtr>(slots.Keys))
            {
                var slot = slots[key];
                if (group.Exists(c => slot.Target.Same(c))) continue;
                slots.Remove(key);
                slot.Close();
                changed = true;
            }
            if (group.Exists(Denied))
            {
                ReleaseSlots();
                Status = Detection.Unsupported;
                return false;
            }
            if (confirming && (changed || slots.Count != group.Count))
            { Status = Detection.SetChanged; return false; }

            foreach (var target in group)
            {
                Slot slot;
                if (!slots.TryGetValue(target.Handle, out slot))
                    slots.Add(target.Handle, slot = new Slot { Target = target.Snapshot() });
                if (slot.Layer != null) continue;
                // A confirmation can reject an old frame, never replace it.
                // Reopening requires a new poll and a complete identity check.
                if (confirming || milliseconds() < slot.RetryAt)
                { Status = Detection.Retrying; return false; }
                try { slot.Layer = windows.Open(target); }
                catch (Exception error) { Fault(slot, CannotRetry(error)); return false; }
                if (slot.Layer == null) { Fault(slot, false); return false; }
                slot.OpenedAt = milliseconds();
            }
            return true;
        }

        private OverlayCandidate Select(bool confirming, out Rectangle area)
        {
            Status = Detection.Waiting;
            Rejection = null;
            area = Rectangle.Empty;
            var group = Canvases();
            if (group == null)
            {
                if (Status == Detection.LayoutUnknown) layoutLost = true;
                ReleaseSlots();
                return null;
            }
            // A transient valid sample during a layout change must not churn
            // capture sessions. Require the same fully qualified canvas set
            // on two fresh polls. No frame or prior tool position is reused.
            if (layoutLost && !group.Exists(Denied))
            {
                if (proposedCanvases == null || proposedCanvases.Count != group.Count ||
                    !proposedCanvases.TrueForAll(old => group.Exists(old.Same)))
                {
                    proposedCanvases = group.ConvertAll(c => c.Snapshot());
                    Status = Detection.CheckingLayout;
                    return null;
                }
                layoutLost = false;
                proposedCanvases = null;
            }
            if (!Sync(group, confirming)) return null;

            OverlayCandidate chosen = null;
            bool pending = false, unclear = false, multiple = false;
            foreach (var candidate in group)
            {
                var slot = slots[candidate.Handle];
                Rectangle crop = Rectangle.Empty;
                LayerState state;
                try { state = slot.Layer.Refresh(out crop); }
                catch (Exception error) { Fault(slot, CannotRetry(error)); return null; }
                if (state == LayerState.Unavailable || state == LayerState.Denied)
                { Fault(slot, state == LayerState.Denied); return null; }
                if (state == LayerState.Pending)
                {
                    // Only Pending needs a deadline. A static caption or a
                    // transparent sibling may legitimately emit just one frame.
                    if (milliseconds() - slot.OpenedAt >= 4000) { Fault(slot, false); return null; }
                    pending = true;
                    continue;
                }
                if (state == LayerState.Empty) { slot.Healthy(milliseconds()); continue; }
                if (state != LayerState.Caption || crop.Width <= 0 || crop.Height <= 0 ||
                    !new Rectangle(Point.Empty, candidate.Bounds.Size).Contains(crop))
                { unclear = true; continue; }
                if (chosen != null) { multiple = true; continue; }
                chosen = candidate;
                area = crop;
                area.Offset(candidate.Bounds.Location);
            }
            if (multiple) Status = Detection.Ambiguous;
            else if (unclear) Status = Detection.Unclear;
            else if (pending) Status = Detection.Pending;
            else if (chosen == null) Status = Detection.LayerReady;
            else
            {
                Rejection = Obstruction(chosen, area);
                if (Rejection == null) { Status = Detection.Found; return chosen; }
                Status = Detection.Obstructed;
            }
            return null;
        }

        private string Obstruction(OverlayCandidate target, Rectangle area)
        {
            if (!windows.OnScreen(area)) return "无法确认标注在显示器内";
            if (tools.Exists(r => r.IntersectsWith(area))) return "同类小方窗与标注相交";
            if (target.Above.Exists(r => r.IntersectsWith(area))) return "上层窗口边界与标注相交";
            return null;
        }

        // Check all siblings again after OCR and before/during playback.
        // A second card can appear without changing any HWND or window style.
        public bool Confirm() { return Confirm(false); }

        private bool Confirm(bool beforeCopy)
        {
            if (verified == null) return false;
            Rectangle area;
            var current = Select(true, out area);
            if (verified != null && verified.Same(current))
            {
                var slot = slots[current.Handle];
                if (area == visibleArea)
                {
                    if (!beforeCopy) slot.Healthy(milliseconds());
                    return true;
                }
                // Never accept even a one-pixel mismatch. Repeated disagreement
                // on the same HWND can mean a stale or oscillating capture.
                Status = Detection.RegionChanged;
                if (++slot.Changes >= 3) Fault(slot, false);
            }
            else if (Status == Detection.Found || Status == Detection.Waiting) Status = Detection.SetChanged;
            verified = null;
            return false;
        }

        public Bitmap Next()
        {
            Identity = 0;
            verified = null;
            var target = Select(false, out visibleArea);
            if (target == null) return null;
            verified = target.Snapshot();
            if (!Confirm(true)) return null;
            var slot = slots[target.Handle];
            Bitmap caption;
            try { caption = slot.Layer.CopyCaption(); }
            catch (Exception error) { verified = null; Fault(slot, CannotRetry(error)); return null; }
            if (caption == null) { verified = null; Fault(slot, false); return null; }
            if (last == null || last.Handle != target.Handle || last.Process != target.Process ||
                last.Package != target.Package) generation++;
            last = verified;
            Identity = generation;
            return caption;
        }

        public void EndWatch()
        {
            layoutLost = false;
            denied.Clear();
            ReleaseSlots();
        }

        private void ReleaseSlots()
        {
            verified = null;
            proposedCanvases = null;
            tools.Clear();
            foreach (var slot in slots.Values) slot.Close();
            slots.Clear();
        }
    }

    // Public, documented Win32 window APIs only. No desktop DC, clipboard,
    // chat controls, process memory, injected code or private endpoints.
    internal sealed class NativeOverlayWindows : IOverlayWindows
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public Rect Screen, Work; public uint Flags; }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder data, uint size, out uint needed);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int length);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, int command);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int length);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int GetFrameBounds(IntPtr h, int attr, out Rect bounds, int length);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackageFamilyName(IntPtr process, ref uint n, StringBuilder result);

        private static string Family(uint pid)
        {
            var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (process == IntPtr.Zero) return null;
            try
            {
                uint count = 128;
                var name = new StringBuilder((int)count);
                return GetPackageFamilyName(process, ref count, name) == 0 ? name.ToString() : null;
            }
            finally { CloseHandle(process); }
        }

        public IEnumerable<OverlayCandidate> Candidates()
        {
            var found = new List<OverlayCandidate>();
            var desktop = OpenInputDesktop(0, false, 1);
            if (desktop == IntPtr.Zero) return found;
            try
            {
                uint needed;
                var name = new StringBuilder(64);
                if (!GetUserObjectInformation(desktop, 2, name, 128, out needed) ||
                    !String.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase)) return found;
            }
            finally { CloseDesktop(desktop); }
            var above = new List<Rectangle>();
            bool complete = EnumWindows((h, unused) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                Rect r;
                int cloaked;
                if (!GetWindowRect(h, out r)) return false;
                if (r.R <= r.L || r.B <= r.T) return true;
                int hr = DwmGetWindowAttribute(h, 14, out cloaked, 4);
                if (hr == 0 && cloaked != 0) return true;
                var bounds = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
                int style = GetWindowLong(h, -16), extra = GetWindowLong(h, -20);
                if (OverlayCandidate.StyleMatches(style, extra) && IsOverlayClass(h))
                {
                    uint pid, affinity;
                    GetWindowThreadProcessId(h, out pid);
                    string package = Family(pid);
                    var item = new OverlayCandidate { Handle = h, Process = pid, Style = style, Extended = extra,
                        Package = package, ClassName = OverlayCandidate.OverlayClass, Bounds = bounds,
                        HasTitle = GetWindowTextLength(h) != 0, Owned = GetWindow(h, 4) != IntPtr.Zero,
                        Visible = hr == 0 && GetWindowDisplayAffinity(h, out affinity) && affinity == 0 };
                    item.Above.AddRange(above);
                    found.Add(item);
                }
                // GetWindowRect can include invisible resize margins. For
                // framed windows use only a valid, contained DWM frame, with
                // the original rectangle as the conservative fallback.
                Rect frame;
                if ((style & 0x00c40000) == 0x00c40000 && GetFrameBounds(h, 9, out frame, 16) == 0)
                {
                    var visible = Rectangle.FromLTRB(frame.L, frame.T, frame.R, frame.B);
                    if (visible.Width > 0 && visible.Height > 0 && bounds.Contains(visible)) bounds = visible;
                }
                above.Add(bounds);
                return true;
            }, IntPtr.Zero);
            if (!complete) found.Clear();
            return found;
        }

        // Query current physical bounds on each check. Do not retain an old
        // WinForms monitor list after a layout change. No nearest fallback.
        private static Rectangle DisplayBounds(Rectangle area)
        {
            var rect = new Rect { L = area.Left, T = area.Top, R = area.Right, B = area.Bottom };
            var handle = MonitorFromRect(ref rect, 0);
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (handle == IntPtr.Zero || !GetMonitorInfo(handle, ref info)) return Rectangle.Empty;
            Rect r = info.Screen;
            return Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        }

        public bool OnScreen(Rectangle area) { return DisplayBounds(area).Contains(area); }

        private static bool IsOverlayClass(IntPtr hwnd)
        {
            var name = new StringBuilder(128);
            return GetClassName(hwnd, name, name.Capacity) > 0 && name.ToString() == OverlayCandidate.OverlayClass;
        }

        public bool IsDisplay(Rectangle bounds)
        {
            return DisplayBounds(bounds) == bounds;
        }

        public IOverlayLayer Open(OverlayCandidate item)
        {
            if (!item.Eligible() || !IsDisplay(item.Bounds)) return null;
            uint pid, affinity;
            int cloaked;
            Rect r;
            GetWindowThreadProcessId(item.Handle, out pid);
            if (pid != item.Process || !IsOverlayClass(item.Handle) || Family(pid) != item.Package ||
                !IsWindowVisible(item.Handle) || IsIconic(item.Handle) ||
                GetWindowTextLength(item.Handle) != 0 || GetWindow(item.Handle, 4) != IntPtr.Zero ||
                !GetWindowDisplayAffinity(item.Handle, out affinity) || affinity != 0 ||
                DwmGetWindowAttribute(item.Handle, 14, out cloaked, 4) != 0 || cloaked != 0 ||
                GetWindowLong(item.Handle, -16) != item.Style || GetWindowLong(item.Handle, -20) != item.Extended ||
                !GetWindowRect(item.Handle, out r) || Rectangle.FromLTRB(r.L, r.T, r.R, r.B) != item.Bounds)
                return null;
            return new WindowCapture(item);
        }
    }
}

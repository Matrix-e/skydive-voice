using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace SkydiveVoice
{
    // Windows.Graphics.Capture, HWND only. A session is bound to one verified
    // overlay. There is no monitor acquisition path or border suppression.
    internal sealed class WindowCapture : IOverlayLayer
    {
        private readonly object gate = new object();
        private IDirect3DDevice device;
        private GraphicsCaptureItem item;
        private Direct3D11CaptureFramePool pool;
        private GraphicsCaptureSession session;
        private Direct3D11CaptureFrame latest;
        private Bitmap cached;
        private Rectangle region;
        private volatile bool closed;
        private volatile bool stoppedBySystem;
        private LayerState state = LayerState.Pending;
        public readonly OverlayCandidate Target;

        public WindowCapture(OverlayCandidate target) : this(target, null) { }

#if TEST_CAPTURE
        internal
#else
        private
#endif
        WindowCapture(OverlayCandidate target, GraphicsCaptureItem testVisual)
        {
            Target = target;
            try
            {
                if (!target.Eligible() || !GraphicsCaptureSession.IsSupported())
                    throw new NotSupportedException();
                item = testVisual ?? ForWindow(target.Handle);
                if (item.Size.Width != target.Bounds.Width || item.Size.Height != target.Bounds.Height)
                    throw new InvalidOperationException("标注图层尺寸不一致。");
                item.Closed += Closed;
                device = CreateDevice();
                pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, item.Size);
                pool.FrameArrived += FrameArrived;
                session = pool.CreateCaptureSession(item);
                session.IsCursorCaptureEnabled = false;
                session.StartCapture();
            }
            catch { Dispose(); throw; }
        }

        private void Closed(GraphicsCaptureItem sender, object args) { stoppedBySystem = true; closed = true; }
        private LayerState ClosedState { get { return stoppedBySystem ? LayerState.Denied : LayerState.Unavailable; } }
        public bool IsClosed { get { return closed; } }

        private void FrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            lock (gate)
            {
                if (closed) return;
                try
                {
                    var next = sender.TryGetNextFrame();
                    if (next == null) return;
                    if (latest != null) latest.Dispose();
                    latest = next;
                }
                catch (Exception error)
                {
                    if (OverlaySource.CannotRetry(error)) stoppedBySystem = true;
                    closed = true;
                }
            }
        }

        // Never wait for the first display before subscribing to its siblings.
        // No frame yet means Pending, never Empty.
        public LayerState Refresh(out Rectangle crop)
        {
            crop = Rectangle.Empty;
            Direct3D11CaptureFrame frame;
            lock (gate)
            {
                if (closed) return ClosedState;
                frame = latest;
                latest = null;
            }

            // Static windows may deliver only one frame. Reuse just its isolated
            // crop while the same session is open and metadata remains valid.
            // Any new frame, even a fully transparent one, invalidates the crop.
            if (frame != null)
            {
                ClearCrop();
                using (frame)
                {
                    if (frame.ContentSize.Width != Target.Bounds.Width ||
                        frame.ContentSize.Height != Target.Bounds.Height) { closed = true; return LayerState.Unavailable; }
                    bool transparent;
                    cached = CropSurface(frame.Surface, out region, out transparent);
                    state = cached != null ? LayerState.Caption :
                        transparent ? LayerState.Empty : LayerState.Unclear;
                }
            }
            if (closed) return ClosedState;
            crop = region;
            return state;
        }

        public Bitmap CopyCaption()
        {
            if (stoppedBySystem) throw new OperationCanceledException();
            return closed || cached == null ? null : (Bitmap)cached.Clone();
        }

        private Bitmap CropSurface(IDirect3DSurface surface, out Rectangle crop, out bool transparent)
        {
            crop = Rectangle.Empty;
            transparent = false;
            var op = SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Premultiplied);
            bool abandoned = false;
            try
            {
                var done = new TaskCompletionSource<bool>();
                op.Completed = (s, status) => done.TrySetResult(true);
                if (!done.Task.Wait(2500))
                {
                    // A wedged GPU transfer must not freeze the monitor. Close
                    // the WinRT operation only after its terminal callback.
                    abandoned = true;
                    try { op.Cancel(); }
                    finally
                    {
                        done.Task.ContinueWith(t =>
                        {
                            try { using (var unused = op.GetResults()) { } }
                            catch (Exception) { }
                            finally { op.Close(); }
                        }, TaskScheduler.Default);
                    }
                    throw new TimeoutException();
                }
                using (var bitmap = op.GetResults())
                using (var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read))
                using (var reference = buffer.CreateReference())
                {
                    if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8) return null;
                    var plane = buffer.GetPlaneDescription(0);
                    IntPtr pixels;
                    uint capacity;
                    ((IMemoryBufferByteAccess)reference).GetBuffer(out pixels, out capacity);
                    int w = Target.Bounds.Width, h = Target.Bounds.Height;
                    if (pixels == IntPtr.Zero || plane.StartIndex < 0 || plane.Stride < 4 * w ||
                        plane.Width != w || plane.Height != h ||
                        plane.StartIndex + (long)plane.Stride * (h - 1) + 4L * w > capacity) return null;
                    return CaptionPixels.Crop(IntPtr.Add(pixels, plane.StartIndex), plane.Stride, w, h, out crop,
                        out transparent);
                }
            }
            finally { if (!abandoned) op.Close(); }
        }

        private void ClearCrop()
        {
            if (cached != null) cached.Dispose();
            cached = null;
            region = Rectangle.Empty;
        }

        public void Dispose()
        {
            lock (gate)
            {
                closed = true;
                if (latest != null) latest.Dispose();
                latest = null;
            }
            ClearCrop();
            if (item != null) item.Closed -= Closed;
            if (pool != null) pool.FrameArrived -= FrameArrived;
            if (session != null) session.Dispose();
            if (pool != null) pool.Dispose();
            if (device != null) device.Dispose();
            item = null;
            session = null;
            pool = null;
            device = null;
        }

        // Public Windows SDK interfaces. Use only the HWND method on the
        // GraphicsCaptureItem activation factory and the locked bitmap buffer.
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        }

        [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMemoryBufferByteAccess
        {
            void GetBuffer(out IntPtr pointer, out uint capacity);
        }

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string data, int length, out IntPtr value);
        [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
        [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr type, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IGraphicsCaptureItemInterop factory);
        [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software,
            uint flags, IntPtr levels, int count, int sdk, out IntPtr device, out int feature, out IntPtr context);
        [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr device, out IntPtr result);

        private static GraphicsCaptureItem ForWindow(IntPtr handle)
        {
            Guid iid = typeof(IGraphicsCaptureItemInterop).GUID;
            Guid capture = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            string name = typeof(GraphicsCaptureItem).FullName;
            IntPtr type;
            Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out type));
            try
            {
                IGraphicsCaptureItemInterop factory;
                Marshal.ThrowExceptionForHR(RoGetActivationFactory(type, ref iid, out factory));
                IntPtr result = factory.CreateForWindow(handle, ref capture);
                try { return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(result); }
                finally { Marshal.Release(result); }
            }
            finally { WindowsDeleteString(type); }
        }

        private static IDirect3DDevice CreateDevice()
        {
            IntPtr device, context, dxgi, result;
            int feature;
            // D3D_DRIVER_TYPE_HARDWARE, D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_SDK_VERSION.
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20,
                IntPtr.Zero, 0, 7, out device, out feature, out context));
            try
            {
                Guid iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, ref iid, out dxgi));
                try
                {
                    Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out result));
                    try { return (IDirect3DDevice)Marshal.GetObjectForIUnknown(result); }
                    finally { Marshal.Release(result); }
                }
                finally { Marshal.Release(dxgi); }
            }
            finally { Marshal.Release(context); Marshal.Release(device); }
        }
    }
}

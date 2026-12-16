using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace Groundfly.Capture.Probe;

// Use the WinRT projection for frame ownership and GPU readback. The only
// native interop needed is choosing the fixture HWND and creating D3D11.
sealed class WindowsCapture : IDisposable
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint hwnd, in Guid iid);
    }

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(nint adapter, uint driver, nint software, uint flags, nint levels,
        uint count, uint version, out nint device, nint level, nint context);
    [DllImport("d3d11.dll")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);

    static GraphicsCaptureItem ForWindow(nint hwnd)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        var item = interop.CreateForWindow(hwnd, in iid);
        try { return GraphicsCaptureItem.FromAbi(item); }
        finally { Marshal.Release(item); }
    }

    static IDirect3DDevice Device(out string driver)
    {
        const uint Hardware = 1, Warp = 5, Bgra = 0x20, Sdk = 7;
        driver = "hardware";
        if (D3D11CreateDevice(0, Hardware, 0, Bgra, 0, 0, Sdk, out var raw, 0, 0) < 0)
        {
            driver = "WARP";
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, Warp, 0, Bgra, 0, 0, Sdk, out raw, 0, 0));
        }
        nint dxgi = 0, device = 0;
        try
        {
            var iid = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(raw, in iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out device));
            return MarshalInterface<IDirect3DDevice>.FromAbi(device);
        }
        finally
        {
            if (device != 0) Marshal.Release(device);
            if (dxgi != 0) Marshal.Release(dxgi);
            Marshal.Release(raw);
        }
    }

    readonly IDirect3DDevice device;
    readonly GraphicsCaptureItem item;
    readonly Direct3D11CaptureFramePool pool;
    readonly GraphicsCaptureSession session;
    readonly object sync = new();
    TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Direct3D11CaptureFrame? latest;
    bool closed;
    public string Driver { get; }
    public int Replaced { get; private set; }

    public WindowsCapture(Fixture fixture)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new PlatformNotSupportedException("WGC unavailable");
        item = ForWindow(fixture.Handle);
        device = Device(out string driver);
        Driver = driver;
        try
        {
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, item.Size);
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            pool.FrameArrived += Arrived;
            session.StartCapture();
        }
        catch
        {
            session?.Dispose();
            pool?.Dispose();
            device.Dispose();
            throw;
        }
    }

    void Arrived(Direct3D11CaptureFramePool sender, object args)
    {
        lock (sync)
        {
            if (closed) return;
            try
            {
                while (sender.TryGetNextFrame() is { } frame)
                {
                    if (latest != null) { latest.Dispose(); Replaced++; }
                    latest = frame;
                    ready.TrySetResult();
                }
            }
            catch (Exception error) { ready.TrySetException(error); }
        }
    }

    public async Task<(byte[] Pixels, int Width, int Height, double Timestamp)> Next(CancellationToken ct)
    {
        await ready.Task.WaitAsync(ct);
        Direct3D11CaptureFrame frame;
        lock (sync)
        {
            frame = latest!;
            latest = null;
            ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        using (frame)
        {
            var stamp = frame.SystemRelativeTime.TotalMilliseconds;
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask(ct);
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8 ||
                bitmap.PixelWidth != frame.ContentSize.Width || bitmap.PixelHeight != frame.ContentSize.Height)
                throw new InvalidOperationException("Unexpected capture texture");
            byte[] pixels = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
            bitmap.CopyToBuffer(pixels.AsBuffer());
            return (pixels, bitmap.PixelWidth, bitmap.PixelHeight, stamp);
        }
    }

    public void Dispose()
    {
        lock (sync) { closed = true; latest?.Dispose(); latest = null; }
        pool.FrameArrived -= Arrived;
        session.Dispose();
        pool.Dispose();
        device.Dispose();
    }
}

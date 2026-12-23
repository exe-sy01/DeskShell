using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskShell.Services;
using DeskShell.WindowManagement;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace DeskShell.Desktop;

// Only the selected window is captured. Its original HWND, input and window styles stay with its app.
internal sealed class WindowPreview : Grid, IDisposable
{
    readonly DesktopWindow _source;
    readonly Image _image = new() { Stretch = Stretch.Uniform };
    readonly TextBlock _status = new() { Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    Capture? _capture;
    nint _window;
    bool _busy, _disposed;
    int _generation;
    long _retryAt;

    public WindowPreview(DesktopWindow source)
    {
        _source = source;
        Children.Add(_image);
        Children.Add(_status);
        _status.SetResourceReference(TextBlock.BackgroundProperty, "CardBrush");
        _status.Text = "Waiting for window";
        ToolTip = "Double-click to open the source window";
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            var handle = Resolve();
            if (handle != 0) WmNative.Activate(handle);
        };
    }

    // A newly chosen source often covers its widget. Take one frame before the user
    // shows the desktop and Windows minimises the source, then resume visibility checks.
    internal async void Prime()
    {
        try
        {
            for (int i = 0; i < 10 && !_disposed && _image.Source == null; i++)
            {
                Observe(true);
                await Task.Delay(150);
            }
        }
        finally { if (!_disposed) Stop(); }
    }

    nint Resolve()
    {
        if (_window != 0 && WmNative.IsWindow(_window))
        {
            WmNative.GetWindowThreadProcessId(_window, out var pid);
            if (pid == _currentPid && WmNative.ClassName(_window) == _currentClass) return _window;
        }
        var match = Match(_source);
        _currentPid = match?.Pid ?? 0;
        _window = match?.Hwnd ?? 0;
        _currentClass = _window == 0 ? "" : WmNative.ClassName(_window);
        return _window;
    }
    internal static DesktopWindow? Match(DesktopWindow source)
    {
        var candidates = NamedWorkspaces.Windows().Concat(EmbeddedWindow.Windows)
            .Where(w => string.Equals(w.Exe, source.Exe, StringComparison.OrdinalIgnoreCase)).ToList();
        var exact = candidates.FirstOrDefault(w => w.Hwnd == source.Hwnd && w.Pid == source.Pid && w.Started == source.Started);
        var titles = candidates.Where(w => w.Title == source.Title).ToList();
        return exact ?? (titles.Count == 1 ? titles[0] : null);
    }
    int _currentPid;
    string _currentClass = "";

    public async void Observe(bool exposed)
    {
        if (_disposed) return;
        if (!exposed) { Stop(); return; }
        if (_busy || Environment.TickCount64 < _retryAt) return;
        var handle = Resolve();
        if (handle == 0 || WmNative.IsIconic(handle))
        {
            Stop();
            if (handle == 0) _image.Source = null;
            _status.VerticalAlignment = _image.Source == null ? VerticalAlignment.Center : VerticalAlignment.Bottom;
            _status.Text = handle == 0 ? "Waiting for the selected window" : "Window minimised · double-click to restore";
            return;
        }
        _busy = true;
        int generation = _generation;
        try
        {
            if (_capture != null && _capture.Window != handle) { Stop(); generation = _generation; }
            var capture = _capture ??= new Capture(handle);
            using var frame = capture.NextFrame();
            if (frame == null) { if (_image.Source == null) _status.Text = "Waiting for a preview"; return; }
            using var pixels = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
            if (_disposed || generation != _generation) return;
            int w = pixels.PixelWidth, h = pixels.PixelHeight;
            if (_image.Source is not WriteableBitmap bitmap || bitmap.PixelWidth != w || bitmap.PixelHeight != h)
                _image.Source = bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            var bytes = capture.Buffer(w, h);
            pixels.CopyToBuffer(bytes.AsBuffer());
            bitmap.WritePixels(new Int32Rect(0, 0, w, h), bytes, w * 4, 0);
            _status.Text = "";
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _generation) return;
            Stop();
            _image.Source = null;
            _status.Text = "Preview unavailable · double-click to open";
            _retryAt = Environment.TickCount64 + 15000;
            Log.Error("Window preview unavailable", ex);
        }
        finally { _busy = false; }
    }

    void Stop()
    {
        if (_capture == null) return;
        _generation++;
        _capture.Dispose();
        _capture = null;
    }

    public void Dispose() { _disposed = true; Stop(); _image.Source = null; }

    sealed class Capture : IDisposable
    {
        [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IGraphicsCaptureItemInterop
        {
            nint CreateForWindow(nint hwnd, in Guid iid);
        }
        [DllImport("d3d11.dll", PreserveSig = false)]
        static extern void D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, nint levels, int count, uint sdk,
            out nint device, out uint level, nint context);
        [DllImport("d3d11.dll", PreserveSig = false)] static extern void CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
        public nint Window { get; }
        IDirect3DDevice? _device;
        Direct3D11CaptureFramePool? _pool;
        GraphicsCaptureSession? _session;
        Windows.Graphics.SizeInt32 _size;
        byte[] _bytes = [];
        const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;

        public Capture(nint hwnd)
        {
            Window = hwnd;
            if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Windows capture is unavailable.");
            var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            var raw = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>().CreateForWindow(hwnd, in iid);
            GraphicsCaptureItem item;
            try { item = GraphicsCaptureItem.FromAbi(raw); }
            finally { Marshal.Release(raw); }
            try
            {
                _device = CreateDevice();
                _size = item.Size;
                _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, Format, 1, _size);
                _session = _pool.CreateCaptureSession(item);
                _session.IsCursorCaptureEnabled = false;
                _session.StartCapture();
            }
            catch { Dispose(); throw; }
        }

        static IDirect3DDevice CreateDevice()
        {
            D3D11CreateDevice(0, 1, 0, 0x20, 0, 0, 7, out var d3d, out _, 0);
            try
            {
                var dxgiId = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, in dxgiId, out var dxgi));
                try
                {
                    CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var device);
                    try { return MarshalInterface<IDirect3DDevice>.FromAbi(device); }
                    finally { Marshal.Release(device); }
                }
                finally { Marshal.Release(dxgi); }
            }
            finally { Marshal.Release(d3d); }
        }

        public Direct3D11CaptureFrame? NextFrame()
        {
            var frame = _pool!.TryGetNextFrame();
            if (frame == null || frame.ContentSize.Width == _size.Width && frame.ContentSize.Height == _size.Height) return frame;
            var size = frame.ContentSize;
            frame.Dispose();
            if (size.Width > 0 && size.Height > 0) _pool.Recreate(_device!, Format, 1, _size = size);
            return null;
        }
        public byte[] Buffer(int w, int h)
        {
            int length = checked(w * h * 4);
            if (_bytes.Length != length) _bytes = new byte[length];
            return _bytes;
        }
        public void Dispose() { _session?.Dispose(); _pool?.Dispose(); _device?.Dispose(); }
    }
}

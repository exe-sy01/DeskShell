using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DeskShell.Services;

public sealed class ClipboardHistory : IDisposable
{
    const int WM_CLIPBOARDUPDATE = 0x031D;
    readonly HwndSource? _source;
    uint _last;
    bool _disposed;
    internal ClipStore Store { get; }

    internal ClipboardHistory(ClipStore store) => Store = store;

    public ClipboardHistory() : this(new ClipStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeskShell", "ClipboardPins")))
    {
        try { Store.LoadPins(); }
        catch (Exception ex) { Log.Error("Could not read clipboard pins", ex); }
        _source = new HwndSource(new HwndSourceParameters("DeskShellClipboard") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(WndProc);
        AddClipboardFormatListener(_source.Handle);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE && !App.Private && (App.Settings.ClipboardEnabled || App.Instance.AwaitingSnip))
            Dispatcher.CurrentDispatcher.BeginInvoke(Capture, DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    async void Capture()
    {
        var sequence = GetClipboardSequenceNumber();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (_disposed || App.Private || sequence == _last || sequence != GetClipboardSequenceNumber()) return;
            bool snip = App.Instance.AwaitingSnip && SnipPreview.FromSnippingTool();
            if (!snip && !App.Settings.ClipboardEnabled) return;
            try
            {
                if (Clipboard.GetDataObject() is { } data && ClipStore.Read(data, App.Settings.ClipboardMedia, snip) is { } clip)
                {
                    if (App.Private || sequence != GetClipboardSequenceNumber()) return;
                    if (snip && clip.Picture != null) App.Instance.PreviewSnip(clip);
                    if (App.Settings.ClipboardEnabled && (clip.Kind == ClipKind.Text || App.Settings.ClipboardMedia))
                        Store.Add(clip);
                }
                _last = sequence;
                return;
            }
            catch (COMException) { await Task.Delay(40); }
            catch (Exception ex) { Log.Error("Could not read the clipboard", ex); return; }
        }
    }

    internal bool Restore(Clip clip)
    {
        try
        {
            Clipboard.SetDataObject(clip.Data(), true);
            _last = GetClipboardSequenceNumber();
            Store.Add(clip);
            return true;
        }
        catch (Exception ex) { Log.Error("Could not set the clipboard", ex); return false; }
    }

    public void Clear() => Store.Clear();

    public void Dispose()
    {
        _disposed = true;
        if (_source == null) return;
        RemoveClipboardFormatListener(_source.Handle);
        _source.Dispose();
    }

    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}

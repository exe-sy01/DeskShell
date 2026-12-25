using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DeskShell.WindowManagement;
using Microsoft.Win32;
using QRCoder;

namespace DeskShell;

internal sealed class FileShareSession : IDisposable
{
    readonly TcpListener _listener;
    readonly CancellationTokenSource _stop = new(TimeSpan.FromMinutes(5));
    readonly string _path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    internal string Url { get; }
    internal Task Completion { get; }

    internal static bool Local(IPAddress address) => address.GetAddressBytes() switch
    {
        [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _] => true,
        _ => IPAddress.IsLoopback(address)
    };

    internal FileShareSession(IPAddress address, string file)
    {
        if (!Local(address)) throw new ArgumentException("Choose a private IPv4 address.");
        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        try
        {
            _listener = new TcpListener(address, 0);
            _listener.Start(4);
            Url = $"http://{_listener.LocalEndpoint}{_path}";
            Completion = Send(stream, Path.GetFileName(file), _stop.Token);
        }
        catch { stream.Dispose(); _stop.Dispose(); throw; }
    }

    async Task Send(FileStream file, string name, CancellationToken token)
    {
        using (file)
        using (_listener)
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is not IPEndPoint remote || !Local(remote.Address)) continue;
                using var net = client.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(4000);
                byte[] header = new byte[8192];
                int length = 0;
                try
                {
                    while (length < header.Length && header.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
                    {
                        var n = await net.ReadAsync(header.AsMemory(length), timeout.Token).ConfigureAwait(false);
                        if (n == 0) break;
                        length += n;
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }
                catch (IOException) { continue; }
                var request = Encoding.ASCII.GetString(header, 0, length);
                if (!request.StartsWith($"GET {_path} HTTP/1.", StringComparison.Ordinal) || !request.Contains("\r\n\r\n")) continue;
                _listener.Stop();
                var response = "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nCache-Control: no-store\r\n" +
                    $"Content-Disposition: attachment; filename*=UTF-8''{Uri.EscapeDataString(name)}\r\n" +
                    $"Content-Length: {file.Length}\r\nConnection: close\r\n\r\n";
                await net.WriteAsync(Encoding.ASCII.GetBytes(response), token).ConfigureAwait(false);
                await file.CopyToAsync(net, token).ConfigureAwait(false);
                return;
            }
        }
    }

    bool _disposed;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _stop.Dispose();
    }
}

public partial class App
{
    internal static string TranslationUrl(string text, string target = "en")
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Select or paste some text first.");
        var url = $"https://translate.google.com/?sl=auto&tl={Uri.EscapeDataString(target)}&op=translate&text={Uri.EscapeDataString(text)}";
        if (url.Length > 7900) throw new ArgumentException("Shorten the selection so it fits in a browser link.");
        return url;
    }

    internal static void Browser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    bool _translating;
    async void TranslateSelection()
    {
        if (_translating || Private) return;
        _translating = true;
        var source = WmNative.GetForegroundWindow();
        string? text = null;
        try
        {
            text = await Task.Run(() =>
            {
                if (AutomationElement.FocusedElement is not { } el || el.Current.IsPassword ||
                    !el.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
                return ((TextPattern)pattern).GetSelection().FirstOrDefault()?.GetText(7901);
            }).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch { /* Many apps do not expose text selections. Offer manual input. */ }
        finally { _translating = false; }
        if (Private || Dispatcher.HasShutdownStarted || source != WmNative.GetForegroundWindow()) return;
        if (!string.IsNullOrWhiteSpace(text))
            try { Browser(TranslationUrl(text)); return; }
            catch (Exception) { /* Leave the text available for editing. */ }
        OpenCentre(Tool.Translate, text);
    }
}

internal sealed partial class ControlCentre
{
    void Translate(string? selection)
    {
        string[] codes = ["en", "fr", "de", "es", "it", "pt", "pl", "nl", "ja", "ko", "zh-CN", "ar", "uk"];
        var language = Choose(["English", "French", "German", "Spanish", "Italian", "Portuguese", "Polish", "Dutch", "Japanese", "Korean", "Chinese", "Arabic", "Ukrainian"]);
        var text = Field(selection ?? "", lines: 5);
        Add(Label($"Select text in an app and press {App.Settings.TranslateKey} to open Google Translate in your default browser with English as the target. If selection isn't supported, paste here."),
            Card(Label("Detect source language", 16, true), text, Row(Label("Translate into"), language,
                Run("Open in browser", _ => { App.Browser(App.TranslationUrl(text.Text, codes[language.SelectedIndex])); return Task.CompletedTask; }, true))),
            Label("Text is sent to Google in the URL and may appear in browser history. Avoid private information."));
    }

    internal static BitmapImage Qr(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || Encoding.UTF8.GetByteCount(value) > 2000)
            throw new ArgumentException("Enter between 1 and 2,000 bytes of text.");
        using var data = QRCodeGenerator.GenerateQrCode(value, QRCodeGenerator.ECCLevel.M);
        using var code = new PngByteQRCode(data);
        using var png = new MemoryStream(code.GetGraphic(6));
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = png; image.EndInit();
        image.Freeze();
        return image;
    }

    void Share()
    {
        var input = Field(lines: 2);
        var image = new Image { Width = 262, Height = 262, Visibility = Visibility.Collapsed };
        var link = Field();
        link.IsReadOnly = true;
        link.Visibility = Visibility.Collapsed;
        var addresses = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && FileShareSession.Local(a)).Distinct().ToArray();
        var address = Choose(addresses);
        FileShareSession? share = null;
        void Stop()
        {
            share?.Dispose(); share = null;
            image.Source = null;
            image.Visibility = link.Visibility = Visibility.Collapsed;
            link.Clear();
        }
        _leave += Stop;
        var file = Run("Choose file & share", async token =>
        {
            if (address.SelectedItem is not IPAddress ip) { Status("Connect to a private IPv4 network first."); return; }
            var dialog = new OpenFileDialog();
            if (dialog.ShowDialog(this) != true || token.IsCancellationRequested) return;
            Stop();
            using var session = new FileShareSession(ip, dialog.FileName);
            share = session;
            try
            {
                image.Source = Qr(session.Url);
                link.Text = session.Url;
                image.Visibility = link.Visibility = Visibility.Visible;
                Status($"Sharing {Path.GetFileName(dialog.FileName)}   ·   expires at {DateTime.Now.AddMinutes(5):HH:mm:ss}");
                await session.Completion;
                Status("File sent.");
            }
            catch (OperationCanceledException) { if (share == session) Status("Link expired."); }
            finally
            {
                if (share == session) { share = null; Stop(); }
            }
        });
        Add(Card(Label("Text or link", 16, true), input, Row(Run("Create QR code", _ =>
        {
            Stop();
            image.Source = Qr(input.Text);
            image.Visibility = Visibility.Visible;
            return Task.CompletedTask;
        }, true), Btn("Clear / stop sharing", () => { Stop(); input.Clear(); Status(""); }))),
            Card(Label("One file over local Wi-Fi", 16, true),
                Label("Use a trusted network. Anyone with the link can download once over unencrypted HTTP. The link stops after five minutes or when you leave this page. Windows Firewall may block incoming connections."),
                Row(address, file)), image, link);
    }
}

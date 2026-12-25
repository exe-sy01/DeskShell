using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DeskShell.Services;

internal static class LocalWebSocket
{
    const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    /// <summary>The WebSocket opening handshake (RFC 6455), limited to the caller's allowed origins.</summary>
    internal static async Task<string?> HandshakeAsync(NetworkStream stream, string[] allowedOrigins, CancellationToken stop)
    {
        var buffer = new byte[8192];
        var length = 0;
        while (true)
        {
            if (length == buffer.Length) return null;
            var read = await stream.ReadAsync(buffer.AsMemory(length), stop);
            if (read == 0) return null;
            length += read;
            if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n")) break;
        }
        var lines = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
        string? Header(string name) => lines.Skip(1)
            .Select(l => l.Split(':', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(p => p[1].Trim())
            .FirstOrDefault();

        var origin = Header("Origin");
        var key = Header("Sec-WebSocket-Key");
        if (key == null || origin == null || !allowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n"), stop);
            return null;
        }
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), stop);
        return origin;
    }
}

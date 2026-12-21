using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MarkdownViewer.Core;

public static class WebImage
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        MaxConnectionsPerServer = 4,
        ConnectCallback = async (context, token) =>
        {
            // Connect to the exact address checked, including after every redirect.
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
            var allowed = addresses.Where(IsPublic).ToArray();
            if (allowed.Length == 0) throw new InvalidDataException("웹 이미지 로딩 차단");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    });

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (b.Length == 16)
            return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && (b[1] == 2 ||
                b[1] == 1 && (b[2] < 2 || b[2] == 13 && b[3] == 184)));
        return b[0] is not (0 or 10 or 127 or >= 224)
            && !(b[0] == 100 && b[1] is >= 64 and <= 127)
            && !(b[0] == 169 && b[1] == 254)
            && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && b[1] is 0 or 168 or 88)
            && !(b[0] == 198 && b[1] is 18 or 19 or 51)
            && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    public static async Task<ImageData> DownloadAsync(Uri url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (!url.IsAbsoluteUri || url.Scheme != "https" || url.UserInfo != "" || url.IsLoopback ||
                url.HostNameType == UriHostNameType.Unknown || url.OriginalString.Length > 4096 ||
                IPAddress.TryParse(url.IdnHost, out var ip) && !IsPublic(ip))
                throw new InvalidDataException("웹 이미지 로딩 차단");
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                response.Headers.Location is { } next)
            {
                url = new Uri(url, next);
                continue;
            }
            if (!response.IsSuccessStatusCode) throw new InvalidDataException($"서버 응답 실패 ({(int)response.StatusCode})");
            if (response.Content.Headers.ContentLength > Limit) throw new InvalidDataException("이미지 용량 초과 (16 MB)");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[65536];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > Limit) throw new InvalidDataException("이미지 용량 초과 (16 MB)");
                buffer.Write(chunk, 0, read);
            }
            return Decode(buffer.ToArray(), response.Content.Headers.ContentType?.MediaType);
        }
        throw new InvalidDataException("서버 응답 실패 (리다이렉트 초과)");
    }

    internal const int Limit = 16 * 1024 * 1024;

    internal static ImageData Decode(byte[] bytes, string? expected)
    {
        ReadOnlySpan<byte> data = bytes;
        var mime = data is [137, 80, 78, 71, 13, 10, 26, 10, ..] ? "image/png" :
            data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8) ? "image/gif" :
            data is [255, 216, 255, ..] ? "image/jpeg" :
            data.StartsWith("BM"u8) ? "image/bmp" :
            data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8) ? "image/webp" : null;
        if (mime != null) return new(mime, Convert.ToBase64String(bytes));
        if (expected is null or "image/svg+xml" or "application/octet-stream" or "text/plain" or "application/xml")
        {
            var svg = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').TrimStart();
            if (svg.StartsWith("<svg") || svg.StartsWith("<?xml") || svg.StartsWith("<!--"))
                return new("image/svg+xml", svg);
        }
        throw new InvalidDataException(expected?.StartsWith("image/") == true ? "이미지 데이터 손상" : "지원하지 않는 이미지 형식");
    }
}

#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    internal sealed class HttpHead
    {
        public string Method, Target;
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    internal static class HttpWire
    {
        public static async Task<HttpHead> ReadHead(Stream stream, int maxHeaderBytes, CancellationToken token)
        {
            var bytes = new List<byte>(); var single = new byte[1]; int matched = 0;
            byte[] marker = { 13, 10, 13, 10 };
            while (matched != 4)
            {
                if (bytes.Count >= maxHeaderBytes) throw new InvalidDataException("HTTP 请求头超过上限。");
                if (await stream.ReadAsync(single, 0, 1, token).ConfigureAwait(false) == 0) throw new EndOfStreamException();
                bytes.Add(single[0]); matched = single[0] == marker[matched] ? matched + 1 : (single[0] == 13 ? 1 : 0);
            }
            string[] lines = Encoding.ASCII.GetString(bytes.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length != 3 || (first[2] != "HTTP/1.1" && first[2] != "HTTP/1.0") || !IsToken(first[0]) || first[1].Length == 0 || first[1].Any(c => c <= 32 || c == 127)) throw new InvalidDataException("HTTP 请求行无效。");
            var result = new HttpHead { Method = first[0], Target = first[1] };
            for (int i = 1; i < lines.Length && lines[i].Length > 0; i++)
            {
                if (i > 128) throw new InvalidDataException("HTTP 请求头数量过多。");
                int colon = lines[i].IndexOf(':');
                if (colon < 1) throw new InvalidDataException("HTTP 请求头无效。");
                string name = lines[i].Substring(0, colon), value = lines[i].Substring(colon + 1).Trim(' ', '\t');
                ValidateHeader(name, value);
                if (result.Headers.TryGetValue(name, out var existing))
                {
                    if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) || name.Equals("Host", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("HTTP 长度或 Host 请求头重复。");
                    result.Headers[name] = existing + ", " + value;
                }
                else result.Headers.Add(name, value);
            }
            if (first[2] == "HTTP/1.1" && (!result.Headers.TryGetValue("Host", out var host) || string.IsNullOrEmpty(host))) throw new InvalidDataException("HTTP/1.1 缺少 Host。");
            if (result.Headers.ContainsKey("Transfer-Encoding") && result.Headers.ContainsKey("Content-Length")) throw new InvalidDataException("HTTP 不允许同时指定两种消息长度。");
            return result;
        }

        public static async Task<byte[]> ReadBody(Stream stream, HttpHead head, int maximum, int maxHeaderBytes, CancellationToken token)
        {
            if (head.Headers.TryGetValue("Transfer-Encoding", out var coding))
            {
                if (!coding.Equals("chunked", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("仅支持 chunked 传输编码。");
                using (var body = new MemoryStream())
                {
                    int chunks = 0;
                    while (true)
                    {
                        if (++chunks > 65536) throw new InvalidDataException("HTTP 分块数量过多。");
                        string line = await ReadLine(stream, 1024, token).ConfigureAwait(false);
                        string sizeText = line.Split(';')[0];
                        if (!int.TryParse(sizeText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int count) || count < 0 || count > maximum - body.Length) throw new InvalidDataException("HTTP 请求体超过上限或分块长度无效。");
                        if (count == 0)
                        {
                            int trailerSize = 0;
                            while (true)
                            {
                                string trailer = await ReadLine(stream, maxHeaderBytes, token).ConfigureAwait(false);
                                trailerSize += trailer.Length + 2;
                                if (trailerSize > maxHeaderBytes) throw new InvalidDataException("HTTP 尾部超过上限。");
                                if (trailer.Length == 0) return body.ToArray();
                            }
                        }
                        var chunk = new byte[count]; await FrameCodec.ReadExactlyAsync(stream, chunk, 0, count, false, token).ConfigureAwait(false);
                        body.Write(chunk, 0, count);
                        if ((await ReadLine(stream, 2, token).ConfigureAwait(false)).Length != 0) throw new InvalidDataException("HTTP 分块结尾无效。");
                    }
                }
            }
            if (!head.Headers.TryGetValue("Content-Length", out var text)) return Array.Empty<byte>();
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int length) || length > maximum) throw new InvalidDataException("HTTP 请求体超过上限或长度无效。");
            var data = new byte[length]; await FrameCodec.ReadExactlyAsync(stream, data, 0, length, false, token).ConfigureAwait(false); return data;
        }

        private static async Task<string> ReadLine(Stream stream, int maximum, CancellationToken token)
        {
            var bytes = new List<byte>(); var one = new byte[1];
            while (bytes.Count <= maximum)
            {
                await FrameCodec.ReadExactlyAsync(stream, one, 0, 1, false, token).ConfigureAwait(false); bytes.Add(one[0]);
                if (bytes.Count >= 2 && bytes[bytes.Count - 2] == 13 && bytes[bytes.Count - 1] == 10) return Encoding.ASCII.GetString(bytes.ToArray(), 0, bytes.Count - 2);
            }
            throw new InvalidDataException("HTTP 行超过上限。");
        }
        public static bool IsToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value) if (!(c >= '0' && c <= '9' || c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0)) return false;
            return true;
        }
        public static void ValidateHeader(string name, string value)
        {
            if (!IsToken(name) || value == null || value.Any(c => c < 32 && c != '\t' || c >= 127)) throw new InvalidDataException("HTTP 请求头包含非法字符。");
        }
        public static byte[] ReplyHead(HttpReply reply, int contentLength, string corsOrigin = "")
        {
            var text = new StringBuilder("HTTP/1.1 ").Append(reply.StatusCode).Append(" ").Append(Reason(reply.StatusCode)).Append("\r\nConnection: close\r\nContent-Length: ").Append(contentLength).Append("\r\n");
            if (!string.IsNullOrEmpty(reply.ContentType)) { ValidateHeader("Content-Type", reply.ContentType); text.Append("Content-Type: ").Append(reply.ContentType).Append("\r\n"); }
            if (!string.IsNullOrEmpty(corsOrigin)) { ValidateHeader("Access-Control-Allow-Origin", corsOrigin); text.Append("Access-Control-Allow-Origin: ").Append(corsOrigin).Append("\r\nAccess-Control-Allow-Methods: GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS\r\nAccess-Control-Allow-Headers: Content-Type, Authorization\r\n"); }
            foreach (var pair in reply.Headers)
            {
                ValidateHeader(pair.Key, pair.Value);
                if (pair.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                text.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
            }
            return Encoding.ASCII.GetBytes(text.Append("\r\n").ToString());
        }
        private static string Reason(int status)
        {
            switch (status) { case 200: return "OK"; case 201: return "Created"; case 204: return "No Content"; case 400: return "Bad Request"; case 401: return "Unauthorized"; case 403: return "Forbidden"; case 404: return "Not Found"; case 413: return "Content Too Large"; case 500: return "Internal Server Error"; case 503: return "Service Unavailable"; case 504: return "Gateway Timeout"; default: return "Response"; }
        }
    }
}
#endif

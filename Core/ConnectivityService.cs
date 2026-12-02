using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PceCeProMax.Core
{
    /// <summary> Minecraft 服务端状态探测结果。 </summary>
    public sealed record ServerPing(bool Ok, string Version, int Online, int Max, string Motd, string Error)
    {
        public static ServerPing Failed(string error) => new(false, "", 0, 0, "", error);
    }

    /// <summary>
    /// 真实连通性检测：用 Minecraft Server List Ping 协议询问服务端，
    /// 能拿到版本号/在线人数就说明 TCP 链路是通的（不只是端口在监听）。
    /// 同时提供公网 IP 探测与「是否运营商大内网」判断。
    /// </summary>
    public static class ConnectivityService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

        public static ServerPing Ping(string host, int port, int timeoutMs = 6000)
        {
            if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
                return ServerPing.Failed("地址或端口无效。");

            try
            {
                using var client = new TcpClient();
                var task = client.ConnectAsync(host, port);
                if (!task.Wait(timeoutMs)) return ServerPing.Failed("连接超时，对方可能没开服或被防火墙拦截。");
                if (task.Status != TaskStatus.RanToCompletion) return ServerPing.Failed("无法连接：" + task.Exception?.InnerException?.Message);

                using var stream = client.GetStream();
                stream.ReadTimeout = timeoutMs;
                stream.WriteTimeout = timeoutMs;

                // 1.7+ 握手：protocol 47（1.8，服务端普遍兼容），state=1（status）
                using var handshake = new MemoryStream();
                WriteVarInt(handshake, 0);                 // packet id
                WriteVarInt(handshake, 47);                // protocol version
                WriteString(handshake, host);
                var pBytes = BitConverter.GetBytes((ushort)port);
                handshake.Write(new[] { pBytes[1], pBytes[0] });
                WriteVarInt(handshake, 1);                 // status
                WritePacket(stream, handshake.ToArray());

                using var request = new MemoryStream();
                WriteVarInt(request, 0);                   // request
                WritePacket(stream, request.ToArray());

                var response = ReadPacket(stream);
                using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(response));
                var root = doc.RootElement;

                var version = root.TryGetProperty("version", out var v) && v.TryGetProperty("name", out var n)
                    ? n.GetString() ?? "" : "";
                var online = 0; var max = 0;
                if (root.TryGetProperty("players", out var pl))
                {
                    if (pl.TryGetProperty("online", out var on)) online = on.GetInt32();
                    if (pl.TryGetProperty("max", out var mx)) max = mx.GetInt32();
                }
                var motd = "服务器在线";
                if (root.TryGetProperty("description", out var d))
                {
                    if (d.ValueKind == JsonValueKind.String) motd = d.GetString() ?? motd;
                    else if (d.TryGetProperty("text", out var t)) motd = t.GetString() ?? motd;
                }
                return new ServerPing(true, version, online, max, CleanMotd(motd), "");
            }
            catch (Exception ex)
            {
                // 老版本（1.6 及更早）不支持上面的协议，回落到 0xFE 0x01
                try { return PingLegacy(host, port, timeoutMs); }
                catch { return ServerPing.Failed(ShortError(ex)); }
            }
        }

        private static ServerPing PingLegacy(string host, int port, int timeoutMs)
        {
            using var client = new TcpClient();
            var t = client.ConnectAsync(host, port);
            if (!t.Wait(timeoutMs)) return ServerPing.Failed("连接超时。");
            using var stream = client.GetStream();
            stream.ReadTimeout = timeoutMs;
            stream.Write(new byte[] { 0xFE, 0x01 }, 0, 2);
            var head = stream.ReadByte();
            if (head != 0xFF) return ServerPing.Failed("服务端返回了无法识别的数据。");
            var lenBytes = new byte[2];
            stream.ReadExactly(lenBytes, 0, 2);
            var chars = (lenBytes[0] << 8) | lenBytes[1];
            var data = new byte[chars * 2];
            stream.ReadExactly(data, 0, data.Length);
            var text = Encoding.BigEndianUnicode.GetString(data);
            var parts = text.Split('\0');
            var motd = parts.Length > 5 ? parts[5] : "服务器在线";
            return new ServerPing(true, "旧版本", 0, 0, CleanMotd(motd), "");
        }

        private static string CleanMotd(string s)
        {
            if (string.IsNullOrEmpty(s)) return "服务器在线";
            var sb = new StringBuilder();
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '§') { i++; continue; }
                sb.Append(s[i]);
            }
            var text = sb.ToString().Replace("\n", " ").Trim();
            return text.Length > 80 ? text[..80] + "…" : text;
        }

        private static string ShortError(Exception ex)
            => ex is SocketException se
                ? "连接失败：" + se.Message
                : "检测失败：" + ex.Message;

        // ---------------------------------------------------------- Minecraft 协议辅助

        private static void WritePacket(Stream s, byte[] payload)
        {
            using var frame = new MemoryStream();
            WriteVarInt(frame, payload.Length);
            frame.Write(payload, 0, payload.Length);
            var bytes = frame.ToArray();
            s.Write(bytes, 0, bytes.Length);
        }

        private static byte[] ReadPacket(Stream s)
        {
            var length = ReadVarInt(s);
            if (length <= 0 || length > 1024 * 1024) throw new InvalidDataException("服务端响应长度异常。");
            var buf = new byte[length];
            s.ReadExactly(buf, 0, buf.Length);
            using var ms = new MemoryStream(buf);
            var id = ReadVarInt(ms);
            if (id != 0) throw new InvalidDataException("服务端响应包类型异常。");
            // 响应体是一个 String 字段：varint 长度 + UTF-8 JSON，先把长度读掉
            var strLen = ReadVarInt(ms);
            if (strLen <= 0 || strLen > buf.Length - ms.Position)
                throw new InvalidDataException("服务端响应内容长度异常。");
            return buf[(int)ms.Position..];
        }

        private static void WriteVarInt(Stream s, int value)
        {
            var v = (uint)value;
            do
            {
                var b = (byte)(v & 0x7F);
                v >>= 7;
                if (v != 0) b |= 0x80;
                s.WriteByte(b);
            } while (v != 0);
        }

        private static int ReadVarInt(Stream s)
        {
            var result = 0; var shift = 0;
            for (var i = 0; i < 5; i++)
            {
                var b = s.ReadByte();
                if (b < 0) throw new EndOfStreamException();
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new InvalidDataException("VarInt 过长。");
        }

        private static void WriteString(Stream s, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text ?? "");
            WriteVarInt(s, bytes.Length);
            s.Write(bytes, 0, bytes.Length);
        }

        // ---------------------------------------------------------- 公网判断

        /// <summary>获取当前出口公网 IPv4；失败返回空串。</summary>
        public static async Task<string> PublicIPv4Async()
        {
            foreach (var url in new[] { "https://api.ipify.org", "https://ipv4.icanhazip.com", "https://ipinfo.io/ip" })
            {
                try
                {
                    var ip = (await Http.GetStringAsync(url)).Trim();
                    if (IPAddress.TryParse(ip, out var a) && a.AddressFamily == AddressFamily.InterNetwork)
                        return ip;
                }
                catch { }
            }
            return "";
        }

        /// <summary>是否为私有地址或运营商大内网地址（无法被公网直接访问）。</summary>
        public static bool IsPrivateOrCgnat(string ip)
        {
            if (!IPAddress.TryParse(ip, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return true;
            var b = ip.Split('.').Select(int.Parse).ToArray();
            if (b[0] == 10 || b[0] == 127 || b[0] == 0) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true; // CGNAT
            if (b[0] == 192 && b[1] == 0 && b[2] == 0) return true;    // 文档地址
            return false;
        }
    }
}

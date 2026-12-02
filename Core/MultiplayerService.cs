using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PceCeProMax.Core
{
    /// <summary>多人游戏服务器列表条目（对应 servers.dat 中的一个服务器）。</summary>
    public sealed class LanServer
    {
        public string Name { get; set; } = "";
        public string Ip { get; set; } = "";
        public string? Icon { get; set; }
        public byte AcceptTextures { get; set; }
        public int Order { get; set; } = -1;
    }

    public sealed class LanRoom
    {
        public string Ip { get; set; } = "";
        public int Port { get; set; } = 25565;
        public string Name { get; set; } = "";
        /// <summary>公网隧道房间（trycloudflare.com 主机名），客户端要经本地代理连接。</summary>
        public bool IsTunnel { get; set; }
    }

    /// <summary>
    /// 局域网联机辅助：生成/解析房间码，并直接读写 .minecraft/servers.dat，
    /// 让好友加入后无需手动输入 IP，在游戏多人游戏列表里即可看到房间。
    /// 不依赖任何外部服务器；跨公网联机仍需端口映射或内网穿透。
    /// </summary>
    public static class MultiplayerService
    {
        private const string RoomPrefix = "PCLCE1-";
        private const string TunnelPrefix = "PCEP2-";

        private sealed class RoomPayload
        {
            public string ip { get; set; } = "";
            public int port { get; set; }
            public string name { get; set; } = "";
        }

        private sealed class TunnelPayload
        {
            public string host { get; set; } = "";
            public int port { get; set; }
            public string name { get; set; } = "";
            public bool tunnel { get; set; } = true;
        }

        /// <summary>获取本机在局域网中的 IPv4 地址（UDP connect 不实际发包）。</summary>
        public static string LocalIPv4()
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect(new IPEndPoint(IPAddress.Parse("223.5.5.5"), 80));
                if (socket.LocalEndPoint is IPEndPoint ep && ep.Address.AddressFamily == AddressFamily.InterNetwork)
                    return ep.Address.ToString();
            }
            catch { }
            try
            {
                return Dns.GetHostAddresses(Dns.GetHostName())
                          .First(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                          .ToString();
            }
            catch { }
            return "127.0.0.1";
        }

        /// <summary>读取 server.properties 中的 server-port，默认 25565。</summary>
        public static int GetGamePort(string gameRoot)
        {
            try
            {
                var file = Path.Combine(gameRoot, "server.properties");
                if (File.Exists(file))
                    foreach (var line in File.ReadAllLines(file))
                    {
                        var s = line.Trim();
                        if (s.StartsWith("server-port=", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(s["server-port=".Length..].Trim(), out var p) && p is > 0 and < 65536)
                            return p;
                    }
            }
            catch { }
            return 25565;
        }

        /// <summary>把 IP/端口/房间名编码成可复制的房间码。</summary>
        public static string BuildRoomCode(string ip, int port, string name)
        {
            if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork)
                throw new ArgumentException("IP 地址无效。", nameof(ip));
            if (port is < 1 or > 65535) throw new ArgumentException("端口必须在 1-65535 之间。", nameof(port));

            var json = JsonSerializer.Serialize(new RoomPayload { ip = ip, port = port, name = name ?? "" });
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return RoomPrefix + b64;
        }

        /// <summary>公网房间码：带 trycloudflare 主机名，好友端会自动拉起本地代理。</summary>
        public static string BuildTunnelCode(string host, int port, string name)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(host, @"^[a-z0-9-]+\.trycloudflare\.com$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new ArgumentException("公网地址无效。", nameof(host));
            if (port is < 1 or > 65535) throw new ArgumentException("端口必须在 1-65535 之间。", nameof(port));
            var json = JsonSerializer.Serialize(new TunnelPayload
            {
                host = host.ToLowerInvariant(), port = port, name = name ?? "", tunnel = true
            });
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return TunnelPrefix + b64;
        }

        /// <summary>解析房间码；同时兼容旧码、"IP:端口" 与公网主机名:端口。</summary>
        public static LanRoom ParseRoomCode(string text)
        {
            var code = (text ?? "").Trim();

            if (code.StartsWith(TunnelPrefix, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var b64 = code[TunnelPrefix.Length..].Replace('-', '+').Replace('_', '/');
                    b64 += new string('=', (4 - b64.Length % 4) % 4);
                    var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                    var p = JsonSerializer.Deserialize<TunnelPayload>(json) ?? throw new FormatException();
                    if (System.Text.RegularExpressions.Regex.IsMatch(p.host, @"^[a-z0-9-]+\.trycloudflare\.com$",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase) && p.port is >= 1 and <= 65535)
                        return new LanRoom
                        {
                            Ip = p.host.ToLowerInvariant(), Port = p.port, Name = p.name, IsTunnel = true
                        };
                }
                catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
                {
                    throw new ArgumentException("公网房间码已损坏，请向房主重新获取。");
                }
            }

            if (code.StartsWith(RoomPrefix, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var b64 = code[RoomPrefix.Length..].Replace('-', '+').Replace('_', '/');
                    b64 += new string('=', (4 - b64.Length % 4) % 4);
                    var json = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                    var p = JsonSerializer.Deserialize<RoomPayload>(json)
                            ?? throw new FormatException();
                    if (IPAddress.TryParse(p.ip, out var addr) && addr.AddressFamily == AddressFamily.InterNetwork &&
                        p.port is >= 1 and <= 65535)
                        return new LanRoom { Ip = p.ip, Port = p.port, Name = p.name };
                }
                catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
                {
                    throw new ArgumentException("房间码已损坏，请向房主重新获取。");
                }
            }

            // 直接粘贴 IP:端口，或 trycloudflare 主机名:端口
            var parts = code.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[1], out var port2) && port2 is >= 1 and <= 65535)
            {
                if (IPAddress.TryParse(parts[0], out var ip2) && ip2.AddressFamily == AddressFamily.InterNetwork)
                    return new LanRoom { Ip = parts[0], Port = port2, Name = "联机房间" };
                if (System.Text.RegularExpressions.Regex.IsMatch(parts[0], @"^[a-z0-9-]+\.trycloudflare\.com$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    return new LanRoom
                    {
                        Ip = parts[0].ToLowerInvariant(), Port = port2, Name = "联机房间", IsTunnel = true
                    };
            }

            throw new ArgumentException("无法识别房间码，请粘贴 PCLCE1-/PCEP2- 开头的完整房间码，或 IP:端口。");
        }

        // ================= servers.dat（NBT）读写 =================

        /// <summary>读取 servers.dat 中的服务器列表；文件不存在或损坏时返回空列表。</summary>
        public static List<LanServer> ReadServers(string gameRoot)
        {
            var result = new List<LanServer>();
            var file = Path.Combine(gameRoot, "servers.dat");
            if (!File.Exists(file)) return result;
            try
            {
                using var fs = File.OpenRead(file);
                using var r = new NbtReader(fs);
                if (r.ReadTag() != 10) return result;   // TAG_Compound
                r.ReadName();
                while (true)
                {
                    var type = r.ReadTag();
                    if (type == 0) break;               // TAG_End
                    var name = r.ReadName();
                    if (type == 9 && name == "servers") // TAG_List
                    {
                        var elemType = r.ReadByteRaw();
                        var count = r.ReadInt32BE();
                        for (var i = 0; i < count && i < 1000; i++)
                        {
                            if (elemType == 10)
                                result.Add(ReadServerCompound(r));
                            else
                                r.Skip(elemType);
                        }
                    }
                    else r.Skip(type);
                }
            }
            catch { }
            return result.Where(s => !string.IsNullOrWhiteSpace(s.Ip)).ToList();
        }

        private static LanServer ReadServerCompound(NbtReader r)
        {
            var s = new LanServer();
            while (true)
            {
                var type = r.ReadTag();
                if (type == 0) break;
                var name = r.ReadName();
                if (type == 8)                          // TAG_String
                {
                    var value = r.ReadString();
                    switch (name)
                    {
                        case "name": s.Name = value; break;
                        case "ip": s.Ip = value; break;
                        case "icon": s.Icon = value; break;
                    }
                }
                else if (type == 1 && name == "acceptTextures") s.AcceptTextures = r.ReadByteRaw();
                else if (type == 3 && name == "order") s.Order = r.ReadInt32BE();
                else r.Skip(type);
            }
            return s;
        }

        /// <summary>添加或更新服务器（按 IP 去重），保留原有条目和图标。</summary>
        public static void AddOrUpdateServer(string gameRoot, LanServer server)
        {
            Directory.CreateDirectory(gameRoot);
            var list = ReadServers(gameRoot);
            var existing = list.FirstOrDefault(s => string.Equals(s.Ip, server.Ip, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(server.Name)) existing.Name = server.Name;
                if (!string.IsNullOrWhiteSpace(server.Icon)) existing.Icon = server.Icon;
            }
            else
            {
                list.Add(server);
            }
            WriteServers(gameRoot, list);
        }

        public static bool RemoveServer(string gameRoot, string ip)
        {
            var list = ReadServers(gameRoot);
            var removed = list.RemoveAll(s => string.Equals(s.Ip, ip, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) WriteServers(gameRoot, list);
            return removed;
        }

        private static void WriteServers(string gameRoot, List<LanServer> servers)
        {
            var file = Path.Combine(gameRoot, "servers.dat");
            var tmp = file + ".tmp";
            using (var fs = File.Create(tmp))
            using (var w = new NbtWriter(fs))
            {
                w.WriteTag(10);                         // root compound
                w.WriteName("");
                w.WriteTag(9);                          // servers list
                w.WriteName("servers");
                w.WriteByteRaw(10);                     // element: compound
                w.WriteInt32BE(servers.Count);
                foreach (var s in servers)
                {
                    // 列表元素是复合标签，按 NBT 规范不带标签类型与名称，直接写字段 + TAG_End。
                    w.WriteString("name", s.Name);
                    w.WriteString("ip", s.Ip);
                    if (!string.IsNullOrWhiteSpace(s.Icon)) w.WriteString("icon", s.Icon);
                    if (s.AcceptTextures != 0)
                    {
                        w.WriteTag(1);
                        w.WriteName("acceptTextures");
                        w.WriteByteRaw(s.AcceptTextures);
                    }
                    if (s.Order >= 0)
                    {
                        w.WriteTag(3);
                        w.WriteName("order");
                        w.WriteInt32BE(s.Order);
                    }
                    w.WriteTag(0);                      // end server compound
                }
                w.WriteTag(0);                          // end root
            }
            File.Copy(tmp, file, true);
            File.Delete(tmp);
        }

        // ================= 最小 NBT 二进制读写（大端） =================

        private sealed class NbtReader : IDisposable
        {
            private readonly BinaryReader _r;
            public NbtReader(Stream s) => _r = new BinaryReader(s, Encoding.UTF8, leaveOpen: true);
            public void Dispose() => _r.Dispose();

            public byte ReadTag() => _r.ReadByte();
            public byte ReadByteRaw() => _r.ReadByte();

            public int ReadInt32BE()
            {
                var b = _r.ReadBytes(4);
                if (b.Length != 4) throw new EndOfStreamException();
                return (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
            }

            private int ReadUInt16BE()
            {
                var b = _r.ReadBytes(2);
                if (b.Length != 2) throw new EndOfStreamException();
                return (b[0] << 8) | b[1];
            }

            public string ReadString()
            {
                var len = ReadUInt16BE();
                return Encoding.UTF8.GetString(_r.ReadBytes(len));
            }

            public string ReadName() => ReadString();

            public void Skip(byte type)
            {
                switch (type)
                {
                    case 0: break;
                    case 1: case 2: case 3: case 4: case 5: case 6:
                        _r.ReadBytes(type switch { 1 => 1, 2 or 5 => 2, 3 or 6 => 4, _ => 8 });
                        break;
                    case 7: { var n = ReadInt32BE(); _r.ReadBytes(n); break; }
                    case 8: { var n = ReadUInt16BE(); _r.ReadBytes(n); break; }
                    case 9:
                    {
                        var elem = _r.ReadByte();
                        var n = ReadInt32BE();
                        for (var i = 0; i < n && i < 100000; i++) Skip(elem);
                        break;
                    }
                    case 10:
                        while (true) { var t = _r.ReadByte(); if (t == 0) break; ReadName(); Skip(t); }
                        break;
                    case 11: { var n = ReadInt32BE(); _r.ReadBytes(n * 4); break; }
                    case 12: { var n = ReadInt32BE(); _r.ReadBytes(n * 8); break; }
                    default: throw new InvalidDataException("未知 NBT 标签类型: " + type);
                }
            }
        }

        private sealed class NbtWriter : IDisposable
        {
            private readonly BinaryWriter _w;
            public NbtWriter(Stream s) => _w = new BinaryWriter(s, Encoding.UTF8, leaveOpen: true);
            public void Dispose() => _w.Dispose();
            public void WriteTag(byte t) => _w.Write(t);
            public void WriteByteRaw(byte b) => _w.Write(b);

            public void WriteInt32BE(int v) => _w.Write(new byte[]
            {
                (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v
            });

            public void WriteName(string name)
            {
                var b = Encoding.UTF8.GetBytes(name ?? "");
                var len = (ushort)Math.Min(b.Length, ushort.MaxValue);
                _w.Write(new byte[] { (byte)(len >> 8), (byte)len });
                _w.Write(b, 0, len);
            }

            public void WriteString(string name, string value)
            {
                WriteTag(8);
                WriteName(name);
                var b = Encoding.UTF8.GetBytes(value ?? "");
                var len = (ushort)Math.Min(b.Length, ushort.MaxValue);
                _w.Write(new byte[] { (byte)(len >> 8), (byte)len });
                _w.Write(b, 0, len);
            }
        }
    }
}

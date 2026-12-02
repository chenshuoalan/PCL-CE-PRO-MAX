using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PceCeProMax.Core
{
    /// <summary>
    /// 免注册公网联机：用 Cloudflare 临时隧道（Quick Tunnel）把本机 MC 服务端暴露到公网。
    /// 房主：tunnel --url tcp://127.0.0.1:端口，得到 https://xxx.trycloudflare.com
    /// 好友：access tcp --hostname xxx.trycloudflare.com --url 127.0.0.1:本地端口
    /// 好友不需要注册、也不需要自己装任何软件——二进制由启动器自动下载。
    /// </summary>
    public static class TunnelService
    {
        private static Process? _host;
        private static Process? _client;
        private static readonly Regex UrlPattern = new(@"https://([a-z0-9-]+\.trycloudflare\.com)", RegexOptions.IgnoreCase);
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

        static TunnelService()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { StopHost(); StopClient(); };
        }

        public static string BinaryPath => Path.Combine(AppContext.BaseDirectory, "tools", "cloudflared.exe");
        public static bool IsHostRunning => _host is not null && !_host.HasExited;
        public static bool IsClientRunning => _client is not null && !_client.HasExited;
        public static string Hostname { get; private set; } = "";

        /// <summary>确保 cloudflared.exe 已下载；首次使用自动获取。</summary>
        public static async Task EnsureBinaryAsync(Action<string> log)
        {
            if (File.Exists(BinaryPath) && new FileInfo(BinaryPath).Length > 10_000_000) return;

            Directory.CreateDirectory(Path.GetDirectoryName(BinaryPath)!);
            log("正在下载公网联机组件 cloudflared（约 53 MB，仅首次）…");

            string url = "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";
            try
            {
                Http.DefaultRequestHeaders.Remove("Accept");
                var latest = await Http.GetStringAsync("https://api.github.com/repos/cloudflare/cloudflared/releases/latest");
                using var doc = JsonDocument.Parse(latest);
                var asset = doc.RootElement.GetProperty("assets").EnumerateArray()
                    .FirstOrDefault(a => a.GetProperty("name").GetString() == "cloudflared-windows-amd64.exe");
                if (asset.ValueKind == JsonValueKind.Object)
                    url = "https://api.github.com/repos/cloudflare/cloudflared/releases/assets/" + asset.GetProperty("id").GetInt64();
            }
            catch (Exception ex) { log("查询最新版本失败，使用直链：" + ex.Message); }

            var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (url.Contains("api.github.com")) req.Headers.TryAddWithoutValidation("Accept", "application/octet-stream");
            req.Headers.TryAddWithoutValidation("User-Agent", "PCL-CE-Pro-Max");

            var tmp = BinaryPath + ".tmp";
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? 0;
            await using (var src = await resp.Content.ReadAsStreamAsync())
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                var buf = new byte[1 << 16];
                long done = 0; var last = 0;
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n));
                    done += n;
                    var pct = total > 0 ? (int)(done * 100 / total) : 0;
                    if (pct >= last + 10) { last = pct; log($"下载中… {pct}%"); }
                }
            }
            File.Move(tmp, BinaryPath, true);
            log("公网联机组件就绪。");
        }

        /// <summary>房主：开临时公网隧道，返回可发给好友的主机名。</summary>
        public static async Task<string> StartHostAsync(int port, Action<string> log)
        {
            if (IsHostRunning && !string.IsNullOrEmpty(Hostname)) return Hostname;
            await EnsureBinaryAsync(log);

            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var psi = new ProcessStartInfo(BinaryPath,
                $"tunnel --no-autoupdate --loglevel info --url tcp://127.0.0.1:{port}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var p = Process.Start(psi) ?? throw new Exception("无法启动公网隧道进程。");
            _host = p;
            void OnLine(string? line)
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                log("[隧道] " + line);
                var m = UrlPattern.Match(line);
                if (m.Success)
                {
                    Hostname = m.Groups[1].Value.ToLowerInvariant();
                    tcs.TrySetResult(Hostname);
                }
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.Exited += (_, _) => { if (_host == p) { _host = null; Hostname = ""; tcs.TrySetResult(""); } };

            log("正在申请公网地址（首次约需 10-30 秒）…");
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(180)));
            if (done != tcs.Task) { StopHost(); throw new Exception("申请公网地址超时，请检查网络后重试。"); }
            var host = await tcs.Task;
            if (string.IsNullOrEmpty(host)) throw new Exception("隧道进程意外退出，请查看日志。");
            log("√ 公网地址已就绪：" + host);
            return host;
        }

        /// <summary>好友：把公网房间映射到本机端口，游戏里连 127.0.0.1:localPort 即可。</summary>
        public static async Task StartClientAsync(string hostname, int localPort, Action<string> log)
        {
            if (IsClientRunning) StopClient();
            if (!Regex.IsMatch(hostname, @"^[a-z0-9-]+\.trycloudflare\.com$", RegexOptions.IgnoreCase))
                throw new Exception("公网房间地址无效。");
            await EnsureBinaryAsync(log);

            var psi = new ProcessStartInfo(BinaryPath,
                $"access tcp --hostname {hostname} --url 127.0.0.1:{localPort}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            var p = Process.Start(psi) ?? throw new Exception("无法启动公网连接进程。");
            _client = p;
            p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log("[连接] " + e.Data); };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log("[连接] " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await Task.Delay(2500);
            if (p.HasExited) throw new Exception("公网连接进程启动失败，请查看日志。");
        }

        public static void StopHost()
        {
            var p = _host;
            _host = null; Hostname = "";
            if (p is null) return;
            try { if (!p.HasExited) p.Kill(true); } catch { }
        }

        public static void StopClient()
        {
            var p = _client;
            _client = null;
            if (p is null) return;
            try { if (!p.HasExited) p.Kill(true); } catch { }
        }
    }
}

using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PceCeProMax.Core
{
    /// <summary>服务器运行状态。</summary>
    public sealed class LanServerStatus
    {
        public bool Running { get; set; }
        public bool Ready { get; set; }
        public string Version { get; set; } = "";
        public int Port { get; set; } = 25565;
        public int Pid { get; set; }
        public string Address => $"{MultiplayerService.LocalIPv4()}:{Port}";
    }

    /// <summary>
    /// 一键开局域网服务器：下载官方 server.jar、生成 eula/server.properties、
    /// 启动独立 Java 进程并实时输出日志。进程与页面生命周期解耦，切换页面不会关服。
    /// </summary>
    public sealed class LanServerService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
        private static Process? _process;
        private static readonly StringBuilder _logBuffer = new();
        private static Action<string>? _logSink;
        private static int _port = 25565;
        private static string _version = "";
        private static bool _ready;
        private static bool _starting;
        private static readonly SemaphoreSlim StartGate = new(1, 1);

        public static bool IsRunning => _process is not null && !_process.HasExited;
        public static bool IsStarting => _starting;
        public static bool IsBusy => IsRunning || _starting;
        public static bool IsReady => IsRunning && _ready;
        public static string RunningVersion => _version;
        public static int RunningPort => _port;

        /// <summary>设置日志输出目标（UI 页面加载时调用）。</summary>
        public static void SetLogSink(Action<string>? sink)
        {
            _logSink = sink;
            if (sink is not null)
            {
                lock (_logBuffer)
                {
                    var text = _logBuffer.ToString();
                    if (text.Length > 0) sink(text);
                }
            }
        }

        private static void Log(string line)
        {
            var s = line.Replace('\r', ' ');
            lock (_logBuffer)
            {
                _logBuffer.AppendLine(s);
                if (_logBuffer.Length > 60000) _logBuffer.Remove(0, _logBuffer.Length - 60000);
            }
            AppData.Log("[开服] " + s);
            _logSink?.Invoke(s + "\n");
        }

        /// <summary>获取服务端目录。</summary>
        public static string ServerDir(string gameRoot, string version)
            => Path.Combine(gameRoot, "lan-servers", version);

        /// <summary>
        /// 启动服务器。若 jar 不存在会自动下载官方 server.jar（带 SHA1 校验）。
        /// </summary>
        public static async Task<LanServerStatus> StartAsync(
            string gameRoot, string version, int port, int memoryMb, bool allowOffline, Action<string> log)
        {
            // 同一进程内串行化：下载 jar / 启动 Java 期间重复点击不会再抢同一个临时文件
            await StartGate.WaitAsync();
            try
            {
                _starting = true;
                return await StartCoreAsync(gameRoot, version, port, memoryMb, allowOffline, log);
            }
            finally
            {
                _starting = false;
                StartGate.Release();
            }
        }

        private static async Task<LanServerStatus> StartCoreAsync(
            string gameRoot, string version, int port, int memoryMb, bool allowOffline, Action<string> log)
        {
            if (IsRunning)
                throw new Exception($"服务器已在运行（{_version}，PID {_process!.Id}）。请先停止。");
            if (string.IsNullOrWhiteSpace(version)) throw new Exception("请选择 Minecraft 版本。");
            if (port is < 1 or > 65535) throw new Exception("端口必须在 1-65535 之间。");

            SetLogSink(log);
            _ready = false;
            _port = port;
            _version = version.Trim();

            var dir = ServerDir(gameRoot, _version);
            Directory.CreateDirectory(dir);
            var jar = Path.Combine(dir, "server.jar");

            if (!File.Exists(jar))
            {
                Log("正在获取官方服务端 jar…");
                await DownloadServerJarAsync(jar, version: _version);
                Log("服务端 jar 下载完成。");
            }

            // eula 必须接受，否则服务端会立刻退出
            File.WriteAllText(Path.Combine(dir, "eula.txt"),
                "# 由 PCL2 Pro Max 自动生成\neula=true\n");

            // server.properties：保留用户已手动修改过的文件，只在首次生成时写入默认值
            var props = Path.Combine(dir, "server.properties");
            if (!File.Exists(props))
            {
                var lines = new[]
                {
                    $"server-port={port}",
                    "server-ip=0.0.0.0",
                    $"motd=PCL2 Pro Max - {_version}",
                    $"online-mode={(allowOffline ? "false" : "true")}",
                    "allow-flight=true",
                    "max-players=20",
                    "view-distance=10",
                    "difficulty=easy",
                    "gamemode=survival",
                    "level-type=minecraft:normal",
                    "level-name=world",
                    "spawn-protection=0",
                    "enable-command-block=true",
                    "sync-chunk-writes=true"
                };
                File.WriteAllLines(props, lines, new UTF8Encoding(false));
            }
            else
            {
                // 端口以用户在界面上填写的为准，覆盖已有配置
                var existing = File.ReadAllLines(props).ToList();
                var idx = existing.FindIndex(l => l.StartsWith("server-port=", StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) existing[idx] = $"server-port={port}";
                else existing.Insert(0, $"server-port={port}");
                File.WriteAllLines(props, existing, new UTF8Encoding(false));
            }

            // Java：优先使用设置页指定的路径；版本 JSON 里的 Java 主版本作为最低要求
            var major = await GetJavaMajorAsync(_version);
            var java = AppData.Core.FindJava(major, Log)
                       ?? AppData.Core.FindJava(8, Log)
                       ?? throw new Exception("未找到可用的 Java。请到「设置」页安装或指定 Java 路径。");

            var psi = new ProcessStartInfo(java, $"-Xmx{Math.Max(512, memoryMb)}M -jar \"{jar}\" nogui")
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            Log($"> \"{java}\" -Xmx{Math.Max(512, memoryMb)}M -jar server.jar nogui");
            var p = Process.Start(psi) ?? throw new Exception("服务端进程启动失败。");
            _process = p;
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) OnServerOutput(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) OnServerOutput("[ERR] " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.Exited += (_, _) =>
            {
                _process = null;
                _ready = false;
                Log("服务器进程已退出。");
            };

            return new LanServerStatus
            {
                Running = true, Ready = false, Version = _version, Port = port, Pid = p.Id
            };
        }

        private static void OnServerOutput(string line)
        {
            Log(line);
            if (line.Contains("Done (", StringComparison.OrdinalIgnoreCase))
            {
                _ready = true;
                Log($"√ 服务器已就绪！局域网地址：{MultiplayerService.LocalIPv4()}:{_port}");
            }
            else if (line.Contains("Address already in use", StringComparison.OrdinalIgnoreCase))
            {
                Log("× 端口已被占用，请更换端口后重试。");
            }
        }

        /// <summary>停止服务器：先发送 stop 指令，超时后强制结束进程。</summary>
        public static async Task StopAsync()
        {
            var p = _process;
            if (p is null) return;
            try
            {
                if (!p.HasExited)
                {
                    Log("正在关闭服务器…");
                    await p.StandardInput.WriteLineAsync("stop");
                    await p.StandardInput.FlushAsync();
                    if (!p.WaitForExit(15000))
                    {
                        Log("服务器未响应 stop 指令，强制结束。");
                        p.Kill(true);
                        p.WaitForExit(5000);
                    }
                }
            }
            catch (Exception ex) { Log("关闭服务器时出错：" + ex.Message); }
            finally
            {
                _process = null;
                _ready = false;
            }
        }

        // ================= 官方 jar 下载 =================

        private static async Task DownloadServerJarAsync(string dest, string version)
        {
            string? metaUrl = null;
            try
            {
                var versions = await AppData.Core.GetRemoteVersionsAsync();
                metaUrl = versions.FirstOrDefault(v => v.Id == version)?.Url;
            }
            catch (Exception ex) { Log("获取版本清单失败：" + ex.Message); }
            if (string.IsNullOrWhiteSpace(metaUrl))
                throw new Exception($"未在版本清单中找到 {version}，无法下载服务端。");

            string? serverUrl = null, sha1 = null;
            try
            {
                var json = await Http.GetStringAsync(metaUrl);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("downloads", out var dl) &&
                    dl.TryGetProperty("server", out var srv))
                {
                    serverUrl = srv.GetProperty("url").GetString();
                    if (srv.TryGetProperty("sha1", out var h)) sha1 = h.GetString();
                }
            }
            catch (Exception ex) { throw new Exception("解析版本 JSON 失败：" + ex.Message); }
            if (string.IsNullOrWhiteSpace(serverUrl))
                throw new Exception($"{version} 没有可用的官方服务端 jar（部分旧版本/特殊版本不支持）。");

            // 每次下载用独立临时文件：上次中断的残留、杀软扫描、另一实例都不会
            // 再让新下载因为「文件被另一个进程占用」而失败。
            var tmp = dest + ".pcep." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var dir = Path.GetDirectoryName(dest) ?? "";
                if (Directory.Exists(dir))
                {
                    foreach (var old in Directory.GetFiles(dir, Path.GetFileName(dest) + ".pcep*.tmp"))
                    {
                        try { File.Delete(old); } catch { /* 被占用就留给系统回收 */ }
                    }
                }

                using (var resp = await Http.GetAsync(serverUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 1 << 16, useAsync: true);
                    await src.CopyToAsync(fs);
                    await fs.FlushAsync();
                }
                if (!string.IsNullOrWhiteSpace(sha1))
                {
                    using var fs2 = File.OpenRead(tmp);
                    var actual = Convert.ToHexString(SHA1.HashData(fs2)).ToLowerInvariant();
                    if (!string.Equals(actual, sha1, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("server.jar SHA1 校验失败，请重试。");
                }
                File.Move(tmp, dest, true);
            }
            catch (IOException ex)
            {
                try { File.Delete(tmp); } catch { }
                throw new IOException("下载 server.jar 时文件被占用或读写失败：" + ex.Message, ex);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static async Task<int> GetJavaMajorAsync(string version)
        {
            try
            {
                var versions = await AppData.Core.GetRemoteVersionsAsync();
                var url = versions.FirstOrDefault(v => v.Id == version)?.Url;
                if (string.IsNullOrWhiteSpace(url)) return 17;
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                if (doc.RootElement.TryGetProperty("javaVersion", out var jv) &&
                    jv.TryGetProperty("majorVersion", out var mv))
                    return mv.GetInt32();
            }
            catch { }
            return 17;
        }
    }
}

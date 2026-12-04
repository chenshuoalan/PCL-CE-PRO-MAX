using System.Text.Json;

namespace PceCeProMax.Core
{
    /// <summary>
    /// 远程开关：启动时从 GitHub / 国内 CDN 拉取 remote-config.json，
    /// 由维护者通过「下载开关控制台」一键控制所有已分发客户端的下载功能。
    ///
    /// 设计原则：网络异常、配置损坏、超时一律「宽容放行」——
    /// 绝不因为拉不到远程配置就误伤用户的正常下载功能。
    /// </summary>
    public static class RemoteConfig
    {
        /// <summary>当前客户端版本，用于强制更新判断。</summary>
        public const string AppVersion = "1.5.0";

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

        // 按「实时性 + 国内可达性」排序；GitHub Contents API 对公开仓库可匿名实时读取。
        // 仓库已从 PCL-CE-PRO-MAX 更名为 PCL2-PRO-MAX，新旧地址都保留：
        // 改名完成后旧地址仍会被 GitHub 重定向，因此两套地址在任何阶段都能取到配置。
        private static readonly string[] Sources =
        {
            "https://api.github.com/repos/chenshuoalan/PCL2-PRO-MAX/contents/remote-config.json?ref=main",
            "https://api.github.com/repos/chenshuoalan/PCL-CE-PRO-MAX/contents/remote-config.json?ref=main",
            "https://gcore.jsdelivr.net/gh/chenshuoalan/PCL2-PRO-MAX@main/remote-config.json",
            "https://fastly.jsdelivr.net/gh/chenshuoalan/PCL2-PRO-MAX@main/remote-config.json",
            "https://cdn.jsdelivr.net/gh/chenshuoalan/PCL2-PRO-MAX@main/remote-config.json",
            "https://raw.githubusercontent.com/chenshuoalan/PCL2-PRO-MAX/main/remote-config.json",
            "https://raw.githubusercontent.com/chenshuoalan/PCL-CE-PRO-MAX/main/remote-config.json",
        };

        private static readonly object _lock = new();
        private static State _state = State.Default();
        private static bool _fetchStarted;
        private static DateTime _lastFetchUtc = DateTime.MinValue;

        public sealed class State
        {
            public bool Loaded { get; set; }
            public bool DownloadEnabled { get; set; } = true;
            public bool ForceUpdate { get; set; }
            public string MinVersion { get; set; } = "";
            public string Notice { get; set; } = "";
            public string ForcedMessage { get; set; } = "";
            public string UpdateUrl { get; set; } = "https://github.com/chenshuoalan/PCL2-PRO-MAX/releases/latest";
            public int Rev { get; set; }
            public string Source { get; set; } = "";

            public static State Default() => new();
        }

        public static State Current
        {
            get { lock (_lock) return _state; }
        }

        /// <summary>是否允许下载（未拉取完成或拉取失败时一律为 true）。</summary>
        public static bool DownloadEnabled => Current.DownloadEnabled;

        /// <summary>是否需要强制更新：forceUpdate 开启且当前版本低于 minVersion（minVersion 为空则始终需要）。</summary>
        public static bool NeedsForceUpdate
        {
            get
            {
                var s = Current;
                if (!s.Loaded || !s.ForceUpdate) return false;
                if (string.IsNullOrWhiteSpace(s.MinVersion)) return true;
                return CompareVersion(AppVersion, s.MinVersion) < 0;
            }
        }

        /// <summary>数字段版本比较：1.21.4 &gt; 1.9，非数字段忽略。</summary>
        public static int CompareVersion(string a, string b)
        {
            static int[] Seg(string v) => v.Split(new[] { '.', '-', '_', 'v' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
            var x = Seg(a); var y = Seg(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
                if (p != q) return p.CompareTo(q);
            }
            return 0;
        }

        /// <summary>启动一次异步拉取（幂等，整个进程只拉一次）。完成时触发 onDone（已在 UI 线程调用方自行调度）。</summary>
        public static void EnsureFetched(Action<State>? onDone = null)
        {
            lock (_lock)
            {
                if (_fetchStarted) { onDone?.Invoke(_state); return; }
                _fetchStarted = true;
                _lastFetchUtc = DateTime.UtcNow;
            }
            _ = Task.Run(async () =>
            {
                var s = await FetchAsync();
                Apply(s);
                AppData.Log($"[远程开关] {(s.Loaded ? $"已加载 rev {s.Rev}，下载={(s.DownloadEnabled ? "开" : "关")}，来源 {s.Source}" : "拉取失败，保持默认放行")}");
                try { onDone?.Invoke(s); } catch (Exception ex) { AppData.Log("[远程开关] 回调异常：" + ex.Message); }
            });
        }

        /// <summary>
        /// 进下载页时调用：距上次拉取超过 minInterval 才重新拉一次。
        /// 维护者改完开关后用户不用重启启动器，也不会每次切页面都发请求。
        /// </summary>
        public static void RefreshIfStale(TimeSpan minInterval, Action<State>? onDone = null)
        {
            lock (_lock)
            {
                if (_lastFetchUtc != DateTime.MinValue && DateTime.UtcNow - _lastFetchUtc < minInterval)
                {
                    var cached = _state;
                    onDone?.Invoke(cached);
                    return;
                }
                _lastFetchUtc = DateTime.UtcNow;
            }
            _ = Task.Run(async () =>
            {
                var s = await FetchAsync();
                Apply(s);
                AppData.Log($"[远程开关] 自动刷新 rev {s.Rev}，下载={(s.DownloadEnabled ? "开" : "关")}，来源 {s.Source}");
                try { onDone?.Invoke(s); } catch { }
            });
        }

        /// <summary>
        /// 应用新状态。rev 只增不减：CDN 缓存可能返回很旧的副本，
        /// 如果直接覆盖就会把「已开启」退回「已关闭」，这里挡掉。
        /// </summary>
        private static void Apply(State s)
        {
            lock (_lock)
            {
                if (_state.Loaded && s.Loaded && s.Rev > 0 && s.Rev < _state.Rev)
                {
                    AppData.Log($"[远程开关] 忽略过期配置 rev {s.Rev}（当前 rev {_state.Rev}，来源 {s.Source}）");
                    return;
                }
                _state = s;
            }
        }

        /// <summary>强制重新拉取一次（供用户点「检查状态」时用）。</summary>
        public static async Task<State> RefreshAsync()
        {
            var s = await FetchAsync();
            Apply(s);
            AppData.Log($"[远程开关] 刷新完成 rev {s.Rev}，下载={(s.DownloadEnabled ? "开" : "关")}，来源 {s.Source}");
            return s;
        }

        /// <summary>
        /// 拉取配置：**并行**请求所有源，取 rev 最大的那份。
        /// 不能按顺序取第一个成功的——jsDelivr 对 jsDelivr/GitHub 内容有长缓存，
        /// 常常返回几天前的旧副本（rev 很小、downloadEnabled 还是 false），
        /// 一旦 GitHub API 恰好不通就会把「已开启」误判成「已关闭」，
        /// 用户会觉得"明明开了允许下载却还是下不了"。
        /// </summary>
        private static async Task<State> FetchAsync()
        {
            var tasks = Sources.Select(TryFetchAsync).ToArray();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);

            State? best = null;
            foreach (var s in results)
            {
                if (s is null) continue;
                if (best is null || s.Rev > best.Rev) best = s;
            }
            return best ?? State.Default();   // 全部失败：宽容放行，不禁用任何功能
        }

        private static async Task<State?> TryFetchAsync(string url)
        {
            try
            {
                var sep = url.Contains('?') ? "&" : "?";
                using var req = new HttpRequestMessage(HttpMethod.Get, url + sep + "t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                req.Headers.UserAgent.ParseAdd("PcepLauncher/1.0");
                req.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue
                {
                    NoCache = true,
                    NoStore = true
                };
                if (url.StartsWith("https://api.github.com/"))
                    req.Headers.Accept.ParseAdd("application/vnd.github.raw");
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;

                // 兜底：若 API 返回了 base64 包装格式
                if (root.TryGetProperty("content", out var contentEl) && !root.TryGetProperty("downloadEnabled", out _))
                {
                    var raw = Convert.FromBase64String(contentEl.GetString() ?? "");
                    using var doc2 = JsonDocument.Parse(raw);
                    return Parse(doc2.RootElement, new Uri(url).Host);
                }
                return Parse(root, new Uri(url).Host);
            }
            catch (Exception ex)
            {
                try { AppData.Log($"[远程开关] {new Uri(url).Host} 读取失败：{ex.Message}"); } catch { }
                return null;
            }
        }

        private static State Parse(JsonElement r, string host)
        {
            bool Bool(string n, bool d) => r.TryGetProperty(n, out var v)
                ? (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.False ? false : d)) : d;
            string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            int Int(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

            return new State
            {
                Loaded = true,
                DownloadEnabled = Bool("downloadEnabled", true),
                ForceUpdate = Bool("forceUpdate", false),
                MinVersion = Str("minVersion"),
                Notice = Str("notice"),
                ForcedMessage = Str("forcedMessage"),
                UpdateUrl = string.IsNullOrWhiteSpace(Str("updateUrl"))
                    ? "https://github.com/chenshuoalan/PCL2-PRO-MAX/releases/latest" : Str("updateUrl"),
                Rev = Int("rev"),
                Source = host,
            };
        }
    }
}

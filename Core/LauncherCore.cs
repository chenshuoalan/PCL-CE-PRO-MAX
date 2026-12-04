using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PceCeProMax.Core
{
    /// <summary>
    /// PCL2 Pro Max 启动器核心：
    /// 版本列表获取 / 游戏本体与依赖与资源补全 / Java 探测 / 离线启动。
    /// </summary>
    public sealed class LauncherCore
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

        static LauncherCore()
        {
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("PCE-CE-Pro-Max/1.0 (Windows)");
        }

        private readonly AppSettings _settings;
        private readonly Action<string> _log;
        private readonly JsonSerializerOptions _jsonOpts = new() { PropertyNameCaseInsensitive = true };

        public Action<double?>? Progress { get; set; }

        public string Root =>
            string.IsNullOrWhiteSpace(_settings.GameRoot)
                ? Path.Combine(AppSettings.AppDir, ".minecraft")
                : _settings.GameRoot;

        public string VersionsDir => Path.Combine(Root, "versions");

        public LauncherCore(AppSettings settings, Action<string> log)
        {
            _settings = settings;
            _log = log;
        }

        /// <summary>远程开关统一守卫：维护者关闭下载时，所有主动下载/安装入口都会被拦截。
        /// 启动游戏时的 EnsureFilesAsync 不在此列，已安装的版本仍可正常游玩。</summary>
        private void GuardDownload()
        {
            var s = RemoteConfig.Current;
            if (s.Loaded && !s.DownloadEnabled)
                throw new Exception("下载功能已由维护者临时关闭：" +
                    (string.IsNullOrWhiteSpace(s.Notice) ? "请稍后再试。" : s.Notice));
        }

        private void Report(double? pct)
        {
            try { Progress?.Invoke(pct); } catch { }
        }

        // ================= 镜像映射（BMCLAPI） =================

        private string MapUrl(string url)
        {
            if (!_settings.UseMirror) return url;
            if (url.Contains("libraries.minecraft.net", StringComparison.OrdinalIgnoreCase))
                return url.Replace("https://libraries.minecraft.net/", "https://bmclapi2.bangbang93.com/maven/");
            return url
                .Replace("https://piston-meta.mojang.com/", "https://bmclapi2.bangbang93.com/")
                .Replace("https://launchermeta.mojang.com/", "https://bmclapi2.bangbang93.com/")
                .Replace("https://piston-data.mojang.com/", "https://bmclapi2.bangbang93.com/")
                .Replace("https://launcher.mojang.com/", "https://bmclapi2.bangbang93.com/")
                .Replace("https://resources.download.minecraft.net/", "https://bmclapi2.bangbang93.com/assets/");
        }

        private IEnumerable<string> UrlCandidates(string url)
        {
            var mapped = MapUrl(url);
            if (!string.Equals(mapped, url, StringComparison.OrdinalIgnoreCase))
            {
                yield return mapped;
                yield return url;
            }
            else
            {
                yield return url;
            }
        }

        // ================= 下载 =================

        private static bool CheckSha1(string file, string sha1)
        {
            try
            {
                using var fs = File.OpenRead(file);
                var hash = Convert.ToHexString(SHA1.HashData(fs)).ToLowerInvariant();
                return hash == sha1.ToLowerInvariant();
            }
            catch { return false; }
        }

        private async Task DownloadToFileAsync(string url, string dest, string? sha1 = null,
            long? totalSize = null, Action<double>? onPercent = null)
        {
            var full = Path.GetFullPath(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (File.Exists(full) && (sha1 is null || CheckSha1(full, sha1))) return;

            var tmp = full + ".pcep.tmp";
            Exception? last = null;
            foreach (var u in UrlCandidates(url))
            {
                try
                {
                    using var resp = await Http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead);
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                    long? len = resp.Content.Headers.ContentLength ?? totalSize;
                    if (onPercent is not null && len > 0)
                    {
                        long copied = 0;
                        var buf = new byte[1 << 16];
                        int n;
                        while ((n = await src.ReadAsync(buf)) > 0)
                        {
                            await fs.WriteAsync(buf.AsMemory(0, n));
                            copied += n;
                            onPercent(copied * 100.0 / len.Value);
                        }
                    }
                    else
                    {
                        await src.CopyToAsync(fs);
                    }
                    await fs.FlushAsync();
                    fs.Close();
                    if (sha1 is not null && !CheckSha1(tmp, sha1))
                        throw new Exception("SHA1 校验失败: " + dest);
                    File.Move(tmp, full, true);
                    return;
                }
                catch (Exception ex) { last = ex; }
            }
            throw new Exception($"下载失败 {url}：{last?.Message}");
        }

        // ================= 版本列表 / 已装版本 =================

        public async Task<List<McVersionInfo>> GetRemoteVersionsAsync(CancellationToken ct = default)
        {
            var urls = _settings.UseMirror
                ? new[]
                {
                    "https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json",
                    "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json"
                }
                : new[] { "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json" };

            foreach (var u in urls)
            {
                try
                {
                    var json = await Http.GetStringAsync(u, ct);
                    using var doc = JsonDocument.Parse(json);
                    var list = new List<McVersionInfo>();
                    foreach (var v in doc.RootElement.GetProperty("versions").EnumerateArray())
                    {
                        list.Add(new McVersionInfo(
                            v.GetProperty("id").GetString() ?? "",
                            v.GetProperty("type").GetString() ?? "",
                            v.GetProperty("releaseTime").GetString() ?? "",
                            v.GetProperty("url").GetString() ?? ""));
                    }
                    _log($"获取版本列表成功：共 {list.Count} 个版本（{(u.Contains("bmclapi") ? "BMCLAPI 镜像" : "官方源")}）");
                    return list;
                }
                catch (Exception ex)
                {
                    _log($"获取版本列表失败（{u}）：{ex.Message}");
                }
            }
            throw new Exception("无法获取版本列表，请检查网络后重试。");
        }

        public List<string> GetInstalledVersions()
        {
            var result = new List<string>();
            try
            {
                if (!Directory.Exists(VersionsDir)) return result;
                foreach (var dir in Directory.GetDirectories(VersionsDir))
                {
                    var name = Path.GetFileName(dir);
                    if (File.Exists(Path.Combine(dir, name + ".json")))
                        result.Add(name);
                }
            }
            catch { }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>确保某个原版版本（或任意版本）的 JSON 已存在，缺失时从版本清单下载。</summary>
        private Dictionary<string, string>? _manifestUrls;

        public async Task EnsureVersionJsonAsync(string id)
        {
            var p = Path.Combine(VersionsDir, id, id + ".json");
            if (File.Exists(p)) return;
            if (_manifestUrls is null)
            {
                var dict = new Dictionary<string, string>();
                foreach (var v in await GetRemoteVersionsAsync())
                    dict[v.Id] = v.Url;
                _manifestUrls = dict;
            }
            if (!_manifestUrls.TryGetValue(id, out var url))
                throw new Exception($"版本清单中找不到 {id}。");
            Directory.CreateDirectory(Path.Combine(VersionsDir, id));
            await DownloadToFileAsync(url, p);
        }

        /// <summary>解析 inheritsFrom 继承链（Fabric / Forge 等基于原版的版本），返回可直接启动的合并版本。</summary>
        public async Task<VersionJson> ResolveVersionAsync(string id, HashSet<string>? seen = null)
        {
            seen ??= new HashSet<string>();
            if (!seen.Add(id)) throw new Exception($"版本继承链存在循环引用：{id}");
            var vj = LoadVersion(id);
            if (string.IsNullOrEmpty(vj.InheritsFrom)) return vj;

            var parentId = vj.InheritsFrom!;
            await EnsureVersionJsonAsync(parentId);
            var parent = await ResolveVersionAsync(parentId, seen);

            var merged = new VersionJson
            {
                Id = vj.Id,
                Type = vj.Type ?? parent.Type,
                MainClass = string.IsNullOrEmpty(vj.MainClass) ? parent.MainClass : vj.MainClass,
                AssetIndex = parent.AssetIndex,
                Downloads = parent.Downloads,
                JavaVersion = parent.JavaVersion ?? vj.JavaVersion,
                MinecraftArguments = string.IsNullOrEmpty(parent.MinecraftArguments) ? vj.MinecraftArguments : parent.MinecraftArguments,
                Arguments = new ArgumentsInfo
                {
                    Game = MergeArgs(parent.Arguments?.Game, vj.Arguments?.Game),
                    Jvm = MergeArgs(vj.Arguments?.Jvm, parent.Arguments?.Jvm)
                },
                Libraries = new List<LibraryInfo>()
            };
            if (parent.Libraries is not null) merged.Libraries.AddRange(parent.Libraries);
            if (vj.Libraries is not null) merged.Libraries.AddRange(vj.Libraries);
            return merged;
        }

        private static List<JsonElement>? MergeArgs(List<JsonElement>? a, List<JsonElement>? b)
        {
            if (a is null && b is null) return null;
            var list = new List<JsonElement>();
            if (a is not null) list.AddRange(a);
            if (b is not null) list.AddRange(b);
            return list;
        }

        public VersionJson LoadVersion(string id)
        {
            var jsonPath = Path.Combine(VersionsDir, id, id + ".json");
            return JsonSerializer.Deserialize<VersionJson>(File.ReadAllText(jsonPath), _jsonOpts)
                   ?? throw new Exception($"版本 {id} 的 JSON 解析失败。");
        }

        // ================= 安装 / 补全 =================

        public async Task InstallAsync(McVersionInfo v)
        {
            GuardDownload();
            Directory.CreateDirectory(VersionsDir);
            var dir = Path.Combine(VersionsDir, v.Id);
            Directory.CreateDirectory(dir);
            _log($"开始下载 {v.Id}（{v.Type}，发布于 {v.ReleaseTime}）...");
            var jsonPath = Path.Combine(dir, v.Id + ".json");
            await DownloadToFileAsync(v.Url, jsonPath);
            var vj = JsonSerializer.Deserialize<VersionJson>(File.ReadAllText(jsonPath), _jsonOpts)
                     ?? throw new Exception("版本 JSON 解析失败。");
            await EnsureFilesAsync(vj, dir);
            _log($"√ {v.Id} 安装完成，可在「版本与启动」页启动游戏。");
        }

        /// <summary>补全客户端 jar、依赖库、Natives、资源文件（存在且校验通过则跳过）。</summary>
        public async Task EnsureFilesAsync(VersionJson vj, string versionDir)
        {
            Directory.CreateDirectory(versionDir);

            // 1. 客户端 jar
            if (vj.Downloads is not null && vj.Downloads.TryGetValue("client", out var client) && client is not null)
            {
                _log("下载/校验客户端 jar ...");
                Report(null);
                await DownloadToFileAsync(client.Url, Path.Combine(versionDir, vj.Id + ".jar"),
                    client.Sha1, client.Size, p => Report(p));
            }

            // 2. 依赖库
            var libsDir = Path.Combine(Root, "libraries");
            var nativesDir = Path.Combine(versionDir, "natives");
            Directory.CreateDirectory(libsDir);
            Directory.CreateDirectory(nativesDir);
            if (vj.Libraries is not null)
            {
                foreach (var lib in vj.Libraries)
                {
                    if (!RulesAllow(lib.Rules)) continue;

                    if (lib.Downloads is not null)
                    {
                        var art = lib.Artifact;
                        if (art is not null && !string.IsNullOrEmpty(art.Url))
                        {
                            var artPath = Path.Combine(libsDir, art.Path ?? NameToPath(lib.Name));
                            await DownloadToFileAsync(art.Url, artPath, art.Sha1);
                        }

                        // 旧版 natives：在 downloads.classifiers 里（如 LWJGL 2.9.0 的 natives-windows），
                        // 必须下载并解压到 natives 目录，否则报 no lwjgl in java.library.path
                        if (lib.Natives?.Windows is not null)
                        {
                            var nat = lib.GetClassifier(lib.Natives.Windows);
                            if (nat is not null && !string.IsNullOrEmpty(nat.Url))
                            {
                                var natPath = Path.Combine(libsDir, nat.Path ?? NameToPath(lib.Name, lib.Natives.Windows));
                                await DownloadToFileAsync(nat.Url, natPath, nat.Sha1);
                                ExtractNatives(natPath, nativesDir);
                            }
                        }
                    }
                    else if (!string.IsNullOrEmpty(lib.Url) && !string.IsNullOrEmpty(lib.Name))
                    {
                        // 旧版本格式：从 maven 坐标拼 URL
                        var rel = NameToPath(lib.Name);
                        var base_ = lib.Url.TrimEnd('/');
                        await DownloadToFileAsync(base_ + "/" + rel, Path.Combine(libsDir, rel));
                        if (lib.Natives?.Windows is not null)
                        {
                            var natRel = NameToPath(lib.Name, lib.Natives.Windows);
                            try
                            {
                                await DownloadToFileAsync(base_ + "/" + natRel, Path.Combine(libsDir, natRel));
                                ExtractNatives(Path.Combine(libsDir, natRel), nativesDir);
                            }
                            catch { /* 个别老版本无 natives，忽略 */ }
                        }
                    }
                }
                _log("依赖库检查完成。");
            }

            // 3. 资源文件
            if (vj.AssetIndex is not null && !string.IsNullOrEmpty(vj.AssetIndex.Url))
            {
                var indexesDir = Path.Combine(Root, "assets", "indexes");
                Directory.CreateDirectory(indexesDir);
                var indexPath = Path.Combine(indexesDir, vj.AssetIndex.Id + ".json");
                Report(null);
                _log("下载资源索引 ...");
                await DownloadToFileAsync(vj.AssetIndex.Url, indexPath);
                _log("下载资源文件（首次较慢，共数千个小文件，请耐心等待）...");
                await DownloadAssetsAsync(indexPath);
            }

            Report(0);
        }

        private async Task DownloadAssetsAsync(string indexPath)
        {
            var assetsRoot = Path.Combine(Root, "assets");
            using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
            var objects = doc.RootElement.GetProperty("objects");
            var items = new List<string>();
            foreach (var prop in objects.EnumerateObject())
            {
                var hash = prop.Value.GetProperty("hash").GetString();
                if (!string.IsNullOrEmpty(hash))
                    items.Add(hash);
            }
            int done = 0;
            var locker = new object();
            await Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (hash, ct) =>
            {
                var dest = Path.Combine(assetsRoot, "objects", hash[..2], hash);
                if (!File.Exists(dest))
                {
                    var url = _settings.UseMirror
                        ? $"https://bmclapi2.bangbang93.com/assets/{hash[..2]}/{hash}"
                        : $"https://resources.download.minecraft.net/{hash[..2]}/{hash}";
                    try { await DownloadToFileAsync(url, dest); }
                    catch
                    {
                        var fallback = _settings.UseMirror
                            ? $"https://resources.download.minecraft.net/{hash[..2]}/{hash}"
                            : $"https://bmclapi2.bangbang93.com/assets/{hash[..2]}/{hash}";
                        await DownloadToFileAsync(fallback, dest);
                    }
                }
                lock (locker)
                {
                    done++;
                    if (done % 100 == 0 || done == items.Count)
                    {
                        Report(done * 100.0 / items.Count);
                        _log($"资源文件进度：{done}/{items.Count}");
                    }
                }
            });
            _log($"资源文件检查完成（{items.Count} 个）。");
        }

        private static void ExtractNatives(string jarPath, string destDir)
        {
            Directory.CreateDirectory(destDir);
            using var zip = ZipFile.OpenRead(jarPath);
            foreach (var e in zip.Entries)
            {
                if (!e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                var dest = Path.Combine(destDir, Path.GetFileName(e.FullName));
                if (!File.Exists(dest))
                    e.ExtractToFile(dest, true);
            }
        }

        private static string NameToPath(string? coord, string? classifier = null)
        {
            if (string.IsNullOrEmpty(coord)) return "unknown/unknown/unknown/unknown-unknown.jar";
            var parts = coord.Split(':');
            var group = parts.Length > 0 ? parts[0].Replace('.', '/') : "unknown";
            var artifact = parts.Length > 1 ? parts[1] : "unknown";
            var version = parts.Length > 2 ? parts[2] : "unknown";
            var file = parts.Length > 3 ? parts[3] : $"{artifact}-{version}";
            if (classifier is not null && parts.Length > 3)
                file += $"-{classifier}";
            else if (classifier is not null)
                file += $"-{classifier}";
            return $"{group}/{artifact}/{version}/{file}.jar";
        }

        // ================= 规则评估 =================

        private static bool RulesAllow(List<RuleInfo>? rules, Dictionary<string, bool>? features = null)
        {
            if (rules is null || rules.Count == 0) return true;
            bool allowed = false;
            foreach (var r in rules)
            {
                bool applies = true;
                if (!string.IsNullOrEmpty(r.Os?.Name))
                    applies &= r.Os!.Name == "windows";
                if (r.Features is not null && r.Features.Count > 0)
                {
                    foreach (var kv in r.Features)
                    {
                        bool want = kv.Value.ValueKind == JsonValueKind.True;
                        bool have = features is not null && features.TryGetValue(kv.Key, out var h) && h;
                        applies &= want == have;
                    }
                }
                if (applies) allowed = r.Action == "allow";
            }
            return allowed;
        }

        private static readonly Dictionary<string, bool> DefaultFeatures = new()
        {
            ["has_custom_resolution"] = false,
            ["is_demo_user"] = false,
            ["has_quick_plays_support"] = false,
            ["is_quick_play_singleplayer"] = false,
            ["is_quick_play_multiplayer"] = false,
            ["is_quick_play_realms"] = false
        };

        // ================= 参数构建与启动 =================

        private static string OfflineUuid(string name)
        {
            var md5 = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
            md5[6] = (byte)((md5[6] & 0x0F) | 0x30);
            md5[8] = (byte)((md5[8] & 0x3F) | 0x80);
            return new Guid(md5.Take(16).ToArray()).ToString();
        }

        private (List<string> gameArgs, List<string> jvmArgs) BuildArgs(VersionJson vj, string versionId, string versionDir, int memMb, AccountItem acc)
        {
            var nativesDir = Path.Combine(versionDir, "natives");
            var libsDir = Path.Combine(Root, "libraries");
            var assetsRoot = Path.Combine(Root, "assets");

            var cp = new List<string>();
            if (vj.Libraries is not null)
                foreach (var lib in vj.Libraries)
                {
                    if (!RulesAllow(lib.Rules)) continue;
                    var cpArt = lib.Artifact;
                    if (cpArt is not null && !string.IsNullOrEmpty(cpArt.Path))
                        cp.Add(Path.Combine(libsDir, cpArt.Path));
                }
            cp.Add(Path.Combine(versionDir, versionId + ".jar"));
            var classpath = string.Join(";", cp);

            var accToken = string.IsNullOrEmpty(acc.AccessToken) ? "0" : acc.AccessToken;
            var vars = new Dictionary<string, string>
            {
                ["auth_player_name"] = string.IsNullOrEmpty(acc.Name) ? "Steve" : acc.Name,
                ["auth_uuid"] = string.IsNullOrEmpty(acc.Uuid) ? OfflineUuid(acc.Name) : acc.Uuid,
                ["auth_access_token"] = accToken,
                ["auth_session"] = accToken,
                ["auth_xuid"] = "0",
                ["clientid"] = "0",
                // 第三方 Yggdrasil 账号在游戏内按 mojang 类型处理；微软正版为 msa；离线为 legacy
                ["user_type"] = acc.Type == "offline" ? "legacy" : (acc.Type == "thirdparty" ? "mojang" : "msa"),
                ["user_properties"] = "{}",
                ["version_name"] = versionId,
                ["version_type"] = vj.Type ?? "release",
                ["game_directory"] = Root,
                ["assets_root"] = assetsRoot,
                ["assets_index_name"] = vj.AssetIndex?.Id ?? "legacy",
                ["natives_directory"] = nativesDir,
                ["library_directory"] = libsDir,
                ["classpath"] = classpath,          // 供新版 version.json 的 ${classpath} 使用
                ["classpath_separator"] = ";",
                ["launcher_name"] = "PCL2 Pro Max",
                ["launcher_version"] = "1.0.0"
            };

            string Sub(string t) => Regex.Replace(t, @"\$\{(\w+)\}",
                m => vars.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

            var gameArgs = new List<string>();
            if (vj.Arguments?.Game is not null)
            {
                foreach (var el in vj.Arguments.Game)
                    CollectArg(el, gameArgs);
            }
            else if (!string.IsNullOrEmpty(vj.MinecraftArguments))
            {
                gameArgs.AddRange(vj.MinecraftArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            }

            var jvmArgs = new List<string>
            {
                "-XX:+UseG1GC",
                $"-Xmx{memMb}M",
                "-Xms512M",
                $"-Djava.library.path={nativesDir}"
            };
            if (vj.Arguments?.Jvm is not null)
            {
                foreach (var el in vj.Arguments.Jvm)
                    CollectArg(el, jvmArgs);
            }

            var finalGameArgs = gameArgs.Select(Sub).ToList();
            var finalJvmArgs = jvmArgs.Select(Sub).ToList();

            // 老版本 version.json 只有 minecraftArguments、没有 arguments.jvm，因此不会自带 -cp。
            // 不补 classpath 的话 java 会报 ClassNotFoundException（如 rd-132211 的 RubyDung）。
            bool hasClasspath = finalJvmArgs.Any(a =>
                a == "-cp" || a == "-classpath" ||
                a.StartsWith("-Djava.class.path=", StringComparison.OrdinalIgnoreCase));
            if (!hasClasspath)
            {
                finalJvmArgs.Add("-cp");
                finalJvmArgs.Add(classpath);
            }

            return (finalGameArgs, finalJvmArgs);
        }

        private void CollectArg(JsonElement el, List<string> into)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                into.Add(el.GetString() ?? "");
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                List<RuleInfo>? rules = null;
                if (el.TryGetProperty("rules", out var rel))
                    rules = JsonSerializer.Deserialize<List<RuleInfo>>(rel.GetRawText(), _jsonOpts);
                if (!RulesAllow(rules, DefaultFeatures)) return;
                if (el.TryGetProperty("value", out var val))
                {
                    if (val.ValueKind == JsonValueKind.String) into.Add(val.GetString() ?? "");
                    else if (val.ValueKind == JsonValueKind.Array)
                        foreach (var s in val.EnumerateArray())
                            if (s.ValueKind == JsonValueKind.String) into.Add(s.GetString() ?? "");
                }
            }
        }

        private static string QuoteIfNeeded(string s)
        {
            if (s.Length == 0) return "\"\"";
            if (s.Contains(' ')) return "\"" + s.Replace("\"", "\\\"") + "\"";
            return s;
        }

        public string? FindJava(int minMajor, Action<string> log)
        {
            void Trace(string s)
            {
                try
                {
                    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "launch-trace.log"),
                        $"{DateTime.Now:HH:mm:ss.fff} [java] {s}{Environment.NewLine}");
                }
                catch { }
            }

            var candidates = new List<string>();
            void AddIfExists(string? p)
            {
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) candidates.Add(p);
            }

            AddIfExists(_settings.JavaPath);
            var jh = Environment.GetEnvironmentVariable("JAVA_HOME");
            if (!string.IsNullOrEmpty(jh)) AddIfExists(Path.Combine(jh, "bin", "java.exe"));

            foreach (var baseDir in new[]
            {
                @"C:\Program Files\Java",
                @"C:\Program Files\Eclipse Adoptium",
                @"C:\Program Files\Microsoft",
                @"C:\Program Files\Zulu",
                @"C:\Program Files\BellSoft",
                @"C:\Program Files\Amazon Corretto",
                @"C:\Program Files\Java\jdk-17",
                @"C:\Program Files (x86)\Java"
            })
            {
                if (Directory.Exists(baseDir))
                    foreach (var d in Directory.GetDirectories(baseDir))
                        AddIfExists(Path.Combine(d, "bin", "java.exe"));
            }

            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (pathEnv is not null)
                foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    AddIfExists(Path.Combine(dir.Trim(), "java.exe"));

            string? best = null;
            int bestMajor = int.MinValue;
            string? okJava = null; int okMajor = int.MaxValue;   // 满足要求里版本最低的（最保险）
            string? lowJava = null; int lowMajor = int.MinValue; // 都不满足时，退回最高的
            foreach (var c in candidates.Distinct())
            {
                Trace("trying " + c);
                var major = GetJavaMajor(c);
                Trace("  major=" + major);
                log($"发现 Java：{c}（major {major}）");
                if (major < 0) continue;
                if (major >= minMajor)
                {
                    if (major < okMajor) { okMajor = major; okJava = c; }
                }
                else if (major > lowMajor) { lowMajor = major; lowJava = c; }
            }

            best = okJava ?? lowJava;
            bestMajor = okJava is not null ? okMajor : lowMajor;

            if (best is null) return null;
            if (okJava is null)
                log($"警告：找到的最高 Java 版本为 {bestMajor}，低于此版本需要的 Java {minMajor}，游戏可能无法启动。请在「设置」中指定 Java 17/21 路径。");
            return best;
        }

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hAfter, int x, int y, int cx, int cy, uint flags);

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new(-2);
        private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;

        private static int GetJavaMajor(string exe)
        {
            // 1) 首选读 JDK 自带的 release 文件（JAVA_VERSION="21.0.10"），
            //    不依赖子进程输出，避免 -version 解析失败被误判为 -1。
            try
            {
                var home = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(exe) ?? "", ".."));
                var release = Path.Combine(home, "release");
                if (File.Exists(release))
                {
                    foreach (var line in File.ReadLines(release))
                    {
                        var m = Regex.Match(line, "^JAVA_VERSION=\"?(\\d+)(?:\\.(\\d+))?");
                        if (!m.Success) continue;
                        int v1 = int.Parse(m.Groups[1].Value);
                        if (v1 == 1 && m.Groups[2].Success) return int.Parse(m.Groups[2].Value); // 1.8 -> 8
                        return v1;
                    }
                }
            }
            catch { }

            // 2) 回退：执行 java -version 解析输出
            try
            {
                var psi = new ProcessStartInfo(exe, "-version")
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p is null) return -1;
                var errTask = p.StandardError.ReadToEndAsync();
                var outTask = p.StandardOutput.ReadToEndAsync();
                // 某些 Oracle javapath stub / 损坏的 java.exe 会一直不退出，
                // 这里必须限时并强杀，否则会把启动流程卡死。
                if (!p.WaitForExit(4000))
                {
                    try { p.Kill(true); } catch { }
                    return -1;
                }
                string text;
                try
                {
                    text = errTask.Wait(1000) ? errTask.Result : "";
                    if (outTask.Wait(1000)) text += outTask.Result;
                }
                catch { return -1; }
                var m = Regex.Match(text, @"version ""(\d+)(?:\.(\d+))?""");
                if (!m.Success) return -1;
                int v1 = int.Parse(m.Groups[1].Value);
                if (v1 == 1 && m.Groups[2].Success) return int.Parse(m.Groups[2].Value); // 1.8 -> 8
                return v1;
            }
            catch { return -1; }
        }

        /// <summary>补全文件后启动游戏。进程对象已开始输出重定向。</summary>
        public async Task<Process> LaunchAsync(string versionId, Action<string> output)
        {
            void Trace(string s)
            {
                try
                {
                    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "launch-trace.log"),
                        $"{DateTime.Now:HH:mm:ss.fff} [core] {s}{Environment.NewLine}");
                }
                catch { }
            }

            Trace("LaunchAsync enter " + versionId);
            var versionDir = Path.Combine(VersionsDir, versionId);
            if (!File.Exists(Path.Combine(versionDir, versionId + ".json")))
                throw new Exception($"版本 {versionId} 不存在，请先在「游戏下载」页下载。");

            var vj = await ResolveVersionAsync(versionId);
            Trace("resolved " + (vj.MainClass ?? "?"));
            await EnsureFilesAsync(vj, versionDir);
            Trace("files ensured");

            // 账号（离线 / 微软正版 / 第三方），微软 token 过期自动刷新
            var acc = _settings.GetCurrentAccount();
            try
            {
                await AuthService.EnsureFreshAsync(acc);
                _settings.Save();
            }
            catch (Exception ex)
            {
                throw new Exception("当前账号登录已失效：" + ex.Message + "（可到「账号设置」重新登录）");
            }

            // 实例独立设置优先，否则使用全局
            var inst = LoadInstanceSettings(versionId);
            int memMb = inst.MaxMemoryMB > 0 ? inst.MaxMemoryMB : _settings.MaxMemoryMB;
            string jvmCustom = !string.IsNullOrWhiteSpace(inst.CustomJvmArgs) ? inst.CustomJvmArgs : _settings.CustomJvmArgs;
            int width = inst.GameWidth > 0 ? inst.GameWidth : _settings.GameWidth;
            int height = inst.GameHeight > 0 ? inst.GameHeight : _settings.GameHeight;

            Trace("finding java (min " + (vj.JavaVersion?.MajorVersion ?? 8) + ")");
            // Java 探测要挨个启动 java.exe 试版本（有的 stub 会卡好几秒），放在 UI 线程会
            // 把启动动画冻住，极端情况下还会让 WinUI 抛 0xC000027B 直接闪退，必须丢后台。
            var minJava = vj.JavaVersion?.MajorVersion ?? 8;
            var java = await Task.Run(() => FindJava(minJava, output))
                       ?? throw new Exception("未找到可用的 Java，请在「设置」页手动填写 Java 路径（需要 Java 8/17/21，视游戏版本而定）。");
            Trace("java picked " + java);

            var (gameArgs, jvmArgs) = BuildArgs(vj, versionId, versionDir, memMb, acc);
            Trace($"args built game={gameArgs.Count} jvm={jvmArgs.Count}");

            // 第三方账号：注入 authlib-injector（自动下载）
            if (acc.Type == "thirdparty" && !string.IsNullOrEmpty(acc.AuthServer))
            {
                var agentJar = await EnsureAuthlibInjectorAsync(output);
                jvmArgs.Insert(0, $"-javaagent:{agentJar}={acc.AuthServer}");
                output("已注入第三方登录：" + acc.AuthServer);
            }

            // 自定义 JVM 参数
            if (!string.IsNullOrWhiteSpace(jvmCustom))
                jvmArgs.InsertRange(0, jvmCustom.Split(' ', StringSplitOptions.RemoveEmptyEntries));

            // 游戏窗口分辨率
            if (width > 100 && height > 100)
            {
                gameArgs.Add("--width");
                gameArgs.Add(width.ToString());
                gameArgs.Add("--height");
                gameArgs.Add(height.ToString());
            }

            // 启动前命令
            if (!string.IsNullOrWhiteSpace(_settings.PreLaunchCommand))
            {
                output("执行启动前命令：" + _settings.PreLaunchCommand);
                try
                {
                    var pre = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + _settings.PreLaunchCommand)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    pre?.WaitForExit(60000);
                }
                catch (Exception ex) { output("× 启动前命令执行失败：" + ex.Message); }
            }

            var allArgs = new List<string>(jvmArgs) { vj.MainClass ?? "net.minecraft.client.main.Main" };
            allArgs.AddRange(gameArgs);
            var argLine = string.Join(' ', allArgs.Select(QuoteIfNeeded));

            output($"> \"{java}\" {argLine}");
            Trace("cmdline logged, len=" + argLine.Length);

            var psi = new ProcessStartInfo(java, argLine)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Root,
                CreateNoWindow = true
            };
            var p = Process.Start(psi) ?? throw new Exception("游戏进程启动失败。");
            Trace("process started pid=" + p.Id);
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) output(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) output("[stderr] " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            Trace("redirect hooked");
            _settings.LaunchCount++;
            _settings.Save();
            _log($"游戏已启动（PID {p.Id}），账号：{acc.Name}（{acc.TypeLabel}）");
            Trace("returning process");

            // 游戏窗口通常晚于进程创建几秒出现，且可能被启动器压在后面。
            // 后台轮询主窗口句柄，出现后自动还原并置前，避免用户以为“没弹出窗口”。
            _ = Task.Run(async () =>
            {
                try
                {
                    for (int i = 0; i < 120; i++)
                    {
                        await Task.Delay(500);
                        if (p.HasExited) return;
                        p.Refresh();
                        var h = p.MainWindowHandle;
                        if (h == IntPtr.Zero) continue;
                        ShowWindow(h, 9);            // SW_RESTORE：还原被最小化的窗口
                        // 先临时置顶抢焦点，再取消置顶，避免被启动器或其他窗口压住
                        SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                        SetForegroundWindow(h);
                        SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                        _log("已将游戏窗口置于前台。");
                        return;
                    }
                }
                catch { /* 置前失败不影响游戏本身 */ }
            });

            // 启动后命令
            if (!string.IsNullOrWhiteSpace(_settings.PostLaunchCommand))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c " + _settings.PostLaunchCommand)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                catch (Exception ex) { output("× 启动后命令执行失败：" + ex.Message); }
            }
            return p;
        }

        // ================= Loader 安装（Fabric / Forge / OptiFine / NeoForge） =================

        /// <summary>获取 Fabric（或 Legacy Fabric）在某 MC 版本下的 Loader 版本列表。</summary>
        public async Task<List<RowItem>> GetFabricLoadersAsync(string mcVersion, bool legacy = false)
        {
            var baseMeta = legacy ? "https://meta.legacyfabric.net/v2" : "https://meta.fabricmc.net/v2";
            var json = await Http.GetStringAsync($"{baseMeta}/versions/loader/{mcVersion}");
            using var doc = JsonDocument.Parse(json);
            var result = new List<RowItem>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var ldr = el.GetProperty("loader");
                var ver = ldr.GetProperty("version").GetString() ?? "";
                bool stable = !ldr.TryGetProperty("stable", out var st) || st.ValueKind == JsonValueKind.True;
                result.Add(new RowItem
                {
                    Title = (legacy ? "Legacy Fabric " : "Fabric ") + ver,
                    Sub = "MC " + mcVersion,
                    Tag = stable ? (result.Count == 0 ? "推荐" : "stable") : "beta",
                    Payload = ver
                });
            }
            return result;
        }

        /// <summary>安装 Fabric（或 Legacy Fabric），loaderVersion 传 "latest" 取最新。</summary>
        public async Task InstallFabricAsync(string mcVersion, string loaderVersion, bool legacy = false)
        {
            GuardDownload();
            await EnsureVersionJsonAsync(mcVersion);

            string baseMeta = legacy ? "https://meta.legacyfabric.net/v2" : "https://meta.fabricmc.net/v2";
            string loader = loaderVersion;
            if (loader == "latest")
            {
                var listJson = await Http.GetStringAsync($"{baseMeta}/versions/loader/{mcVersion}");
                using var doc = JsonDocument.Parse(listJson);
                loader = doc.RootElement.EnumerateArray().FirstOrDefault()
                             .GetProperty("loader").GetProperty("version").GetString()
                         ?? throw new Exception("未获取到可用 Loader 版本。");
            }

            var profileJson = await Http.GetStringAsync($"{baseMeta}/versions/loader/{mcVersion}/{loader}/profile/json");
            var id = (legacy ? "legacyfabric-" : "fabric-loader-") + $"{loader}-{mcVersion}";
            var dir = Path.Combine(VersionsDir, id);
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, id + ".json"), profileJson);
            _log($"√ Fabric {loader}（MC {mcVersion}）版本数据已生成：{id}");

            _log("正在补全依赖库与游戏文件 ...");
            var vj = await ResolveVersionAsync(id);
            await EnsureFilesAsync(vj, dir);
            _log($"√ {id} 安装完成，可前往「启动」页启动游戏。");
        }

        /// <summary>获取某 MC 版本的 Forge 构建列表（版本号 → installer SHA1）。</summary>
        public async Task<List<RowItem>> GetForgeVersionsAsync(string mcVersion)
        {
            var json = await Http.GetStringAsync($"https://bmclapi2.bangbang93.com/forge/minecraft/{mcVersion}");
            using var doc = JsonDocument.Parse(json);
            var result = new List<RowItem>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var ver = el.GetProperty("version").GetString() ?? "";
                string? sha1 = null;
                if (el.TryGetProperty("files", out var files))
                    foreach (var f in files.EnumerateArray())
                        if (f.GetProperty("category").GetString() == "installer" &&
                            f.GetProperty("format").GetString() == "jar")
                            sha1 = f.GetProperty("hash").GetString();
                result.Add(new RowItem
                {
                    Title = $"Forge {ver}",
                    Sub = $"MC {mcVersion} · 构建 {el.GetProperty("build").GetInt64()}",
                    Tag = result.Count == 0 ? "推荐" : "installer",
                    Payload = sha1 ?? ""
                });
            }
            return result;
        }

        /// <summary>下载 Forge 安装器并执行静默安装（--installClient）。</summary>
        public async Task InstallForgeAsync(string mcVersion, string forgeVersion, string? sha1)
        {
            GuardDownload();
            var name = $"{mcVersion}-{forgeVersion}";
            var installer = Path.Combine(Root, "forge-installer", name, $"forge-{name}-installer.jar");
            var url = $"https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/{name}/forge-{name}-installer.jar";
            _log("下载 Forge 安装器 ...");
            Report(null);
            await DownloadToFileAsync(url, installer, sha1);

            var java = FindJava(8, _log) ?? throw new Exception("安装 Forge 需要本机已安装 Java，请先在「设置」页安装/指定 Java。");
            _log("执行 Forge 静默安装（可能需要几分钟，请耐心等待）...");
            var psi = new ProcessStartInfo(java, $"-jar \"{installer}\" --installClient \"{Root}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Root
            };
            var p = Process.Start(psi) ?? throw new Exception("无法启动 Forge 安装器。");
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) _log("[forge] " + e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) _log("[forge] " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync();

            if (p.ExitCode != 0)
                throw new Exception($"Forge 安装器退出码 {p.ExitCode}，详情见日志（老版本 Forge 可能不支持静默安装）。");

            // 安装器生成的版本目录名
            var candidates = new[] { $"forge-{name}", $"{mcVersion}-forge-{forgeVersion}" };
            string? installed = candidates.FirstOrDefault(c => Directory.Exists(Path.Combine(VersionsDir, c)));
            if (installed is null)
            {
                var all = GetInstalledVersions().Where(v => v.Contains(forgeVersion, StringComparison.OrdinalIgnoreCase)).ToList();
                installed = all.FirstOrDefault();
            }
            if (installed is not null)
                _log($"√ Forge 安装完成：{installed}，可前往「启动」页启动游戏。");
            else
                _log("Forge 安装完成，但未检测到新版本目录，请点击「重新扫描」。");
        }

        /// <summary>获取某 MC 版本的 OptiFine 版本列表。</summary>
        public async Task<List<RowItem>> GetOptiFineVersionsAsync(string mcVersion)
        {
            var json = await Http.GetStringAsync($"https://bmclapi2.bangbang93.com/optifine/{mcVersion}");
            using var doc = JsonDocument.Parse(json);
            var result = new List<RowItem>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var type = el.TryGetProperty("type", out var t) ? t.GetString() : "";
                var patch = el.TryGetProperty("patch", out var pch) ? pch.GetString() : "";
                var fname = el.TryGetProperty("filename", out var fn) ? fn.GetString() : "";
                result.Add(new RowItem
                {
                    Title = $"OptiFine {type} {patch}",
                    Sub = $"MC {mcVersion}" + (el.TryGetProperty("forge", out var fg) ? " · 兼容 " + fg.GetString() : ""),
                    Tag = "OptiFine",
                    Payload = fname ?? ""
                });
            }
            return result;
        }

        /// <summary>下载 OptiFine 安装器并用 Java 打开图形安装界面（用户点 Install 即完成）。</summary>
        public async Task InstallOptiFineAsync(string mcVersion, string type, string patch, string fileName)
        {
            GuardDownload();
            var dir = Path.Combine(Root, "optifine");
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, string.IsNullOrEmpty(fileName) ? $"OptiFine_{mcVersion}_{type}_{patch}.jar" : fileName);
            var url = $"https://bmclapi2.bangbang93.com/optifine/{mcVersion}/{type}/{patch}";
            _log("下载 OptiFine 安装器 ...");
            Report(null);
            await DownloadToFileAsync(url, dest);

            var java = FindJava(8, _log) ?? throw new Exception("运行 OptiFine 安装器需要 Java，请先在「设置」页安装 Java。");
            _log("已打开 OptiFine 安装器窗口：选择 .minecraft 目录后点击 Install 即可。");
            Process.Start(new ProcessStartInfo(java, $"-jar \"{dest}\"") { UseShellExecute = false, CreateNoWindow = false });
            await Task.CompletedTask;
        }

        /// <summary>获取 NeoForge 版本列表（按 MC 版本前缀过滤）。</summary>
        public async Task<List<RowItem>> GetNeoForgeVersionsAsync(string? mcPrefix)
        {
            var json = await Http.GetStringAsync("https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge");
            using var doc = JsonDocument.Parse(json);
            var result = new List<RowItem>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var ver = el.GetString() ?? "";
                var stable = !ver.Contains('-');
                if (mcPrefix is not null)
                {
                    var parts = ver.Split('-')[0].Split('.');
                    if (parts.Length >= 2)
                    {
                        var guess = int.TryParse(parts[0], out var mj) && mj >= 20 ? $"1.{parts[0]}.{parts[1]}" : $"1.{parts[0]}";
                        if (!guess.StartsWith(mcPrefix)) continue;
                    }
                }
                if (result.Count > 120) break;
                result.Add(new RowItem
                {
                    Title = $"NeoForge {ver}",
                    Sub = stable ? "正式版" : "测试版",
                    Tag = stable ? "推荐" : "beta",
                    Payload = ver
                });
            }
            return result;
        }

        /// <summary>下载 NeoForge 安装器并执行静默安装。</summary>
        public async Task InstallNeoForgeAsync(string ver)
        {
            GuardDownload();
            var installer = Path.Combine(Root, "forge-installer", "neoforge-" + ver, $"neoforge-{ver}-installer.jar");
            var url = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{ver}/neoforge-{ver}-installer.jar";
            _log("下载 NeoForge 安装器 ...");
            Report(null);
            await DownloadToFileAsync(url, installer);

            var java = FindJava(8, _log) ?? throw new Exception("安装 NeoForge 需要本机已安装 Java。");
            _log("执行 NeoForge 静默安装 ...");
            var psi = new ProcessStartInfo(java, $"-jar \"{installer}\" --installClient \"{Root}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Root
            };
            var p = Process.Start(psi) ?? throw new Exception("无法启动 NeoForge 安装器。");
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) _log("[neoforge] " + e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) _log("[neoforge] " + e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync();
            if (p.ExitCode != 0)
                throw new Exception($"NeoForge 安装器退出码 {p.ExitCode}，详情见日志。");
            _log($"√ NeoForge {ver} 安装完成，请点击「重新扫描」查看新实例。");
        }

        // ================= Modrinth 资源（Mod / 整合包 / 资源包 / 光影包 / 数据包） =================

        /// <summary>type: mod / modpack / resourcepack / shader / datapack。</summary>
        public async Task<List<ModrinthHit>> SearchModrinthAsync(string query, string type, string? gameVersion = null, string? loader = null)
        {
            var facets = $"[[\"project_type:{type}\"]]";
            if (!string.IsNullOrEmpty(gameVersion) && gameVersion != "任意")
                facets = facets[..^1] + $",[\"versions:{gameVersion}\"]]";   // 追加内层数组 → AND 语义
            if (!string.IsNullOrEmpty(loader) && loader != "任意")
                facets = facets[..^1] + $",[\"categories:{loader}\"]]";
            var url = $"https://api.modrinth.com/v2/search?query={Uri.EscapeDataString(query)}&facets={Uri.EscapeDataString(facets)}&limit=60";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var result = new List<ModrinthHit>();
            foreach (var h in doc.RootElement.GetProperty("hits").EnumerateArray())
            {
                result.Add(new ModrinthHit
                {
                    ProjectId = h.GetProperty("project_id").GetString() ?? "",
                    Slug = h.GetProperty("slug").GetString() ?? "",
                    Title = h.GetProperty("title").GetString() ?? "",
                    Description = h.GetProperty("description").GetString() ?? "",
                    Downloads = h.TryGetProperty("downloads", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0,
                    ProjectType = h.TryGetProperty("project_type", out var pt) ? pt.GetString() ?? "" : "",
                    IconUrl = h.TryGetProperty("icon_url", out var ic) && ic.ValueKind == JsonValueKind.String ? ic.GetString() ?? "" : ""
                });
            }
            return result;
        }

        /// <summary>获取 Modrinth 项目详情（标题 / 完整介绍 / 图标 / 支持版本）。</summary>
        public async Task<ModrinthProject> GetModrinthProjectAsync(string projectIdOrSlug)
        {
            var id = Uri.EscapeDataString(projectIdOrSlug);
            var json = await Http.GetStringAsync($"https://api.modrinth.com/v2/project/{id}");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
            var p = new ModrinthProject
            {
                ProjectId = Str("id"),
                Slug = Str("slug"),
                Title = Str("title"),
                Description = Str("description"),
                Body = Str("body"),
                IconUrl = Str("icon_url"),
                ProjectType = Str("project_type"),
                Downloads = root.TryGetProperty("downloads", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0
            };
            if (root.TryGetProperty("game_versions", out var gvs))
                foreach (var g in gvs.EnumerateArray())
                    if (g.ValueKind == JsonValueKind.String) p.GameVersions.Add(g.GetString() ?? "");

            // 作者信息在 /project/{id}/members 中，失败不影响预览。
            try
            {
                var members = await Http.GetStringAsync($"https://api.modrinth.com/v2/project/{id}/members");
                using var md = JsonDocument.Parse(members);
                var owner = md.RootElement.EnumerateArray().FirstOrDefault(m =>
                    m.TryGetProperty("role", out var r) && r.GetString() == "Owner");
                if (owner.ValueKind == JsonValueKind.Object &&
                    owner.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object &&
                    u.TryGetProperty("username", out var un)) p.Author = un.GetString() ?? "";
            }
            catch { }
            return p;
        }

        /// <summary>
        /// 获取某 Modrinth 项目的版本文件列表（gameVersion 为 null 时返回全部版本）。
        /// 每个版本只取主文件，并携带支持的 MC 版本与加载器，供安装弹窗筛选。
        /// </summary>
        public async Task<List<ModrinthFile>> GetModrinthProjectVersionsAsync(string projectIdOrSlug, string? gameVersion, string? loader = null)
        {
            var url = $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectIdOrSlug)}/version";
            if (!string.IsNullOrEmpty(gameVersion) && gameVersion != "任意")
                url += "?game_versions=" + Uri.EscapeDataString($"[\"{gameVersion}\"]");
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var result = new List<ModrinthFile>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var f = ParseModrinthVersion(el);
                if (f is null) continue;
                if (!string.IsNullOrEmpty(loader) && loader != "任意" && f.Loaders.Count > 0 &&
                    !f.Loaders.Any(l => l.Equals(loader, StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(f);
            }
            return result;
        }

        /// <summary>按 version id 取单个 Modrinth 版本（自动补全前置时用）。</summary>
        public async Task<ModrinthFile?> GetModrinthVersionByIdAsync(string versionId)
        {
            if (string.IsNullOrWhiteSpace(versionId)) return null;
            var json = await Http.GetStringAsync(
                $"https://api.modrinth.com/v2/version/{Uri.EscapeDataString(versionId)}");
            using var doc = JsonDocument.Parse(json);
            return ParseModrinthVersion(doc.RootElement);
        }

        /// <summary>把 Modrinth version JSON 解析成启动器内部结构（含依赖与加载器）。</summary>
        private static ModrinthFile? ParseModrinthVersion(JsonElement el)
        {
            var f = new ModrinthFile
            {
                VersionId = el.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                VersionName = el.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                VersionNumber = el.TryGetProperty("version_number", out var vn) ? vn.GetString() ?? "" : ""
            };
            if (el.TryGetProperty("game_versions", out var gvs))
                foreach (var g in gvs.EnumerateArray())
                    if (g.ValueKind == JsonValueKind.String) f.GameVersions.Add(g.GetString() ?? "");
            if (el.TryGetProperty("loaders", out var lds))
                foreach (var l in lds.EnumerateArray())
                    if (l.ValueKind == JsonValueKind.String) f.Loaders.Add(l.GetString() ?? "");

            // 依赖：Modrinth 用 dependency_type 标记 required / optional / incompatible / embedded。
            if (el.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in deps.EnumerateArray())
                {
                    var dep = new ModrinthDependency
                    {
                        VersionId = d.TryGetProperty("version_id", out var vid) && vid.ValueKind == JsonValueKind.String
                            ? vid.GetString() ?? "" : "",
                        ProjectId = d.TryGetProperty("project_id", out var pid) && pid.ValueKind == JsonValueKind.String
                            ? pid.GetString() ?? "" : "",
                        FileName = d.TryGetProperty("file_name", out var fn) && fn.ValueKind == JsonValueKind.String
                            ? fn.GetString() ?? "" : "",
                        DependencyType = d.TryGetProperty("dependency_type", out var dt) && dt.ValueKind == JsonValueKind.String
                            ? dt.GetString() ?? "" : ""
                    };
                    if (dep.VersionId.Length > 0 || dep.ProjectId.Length > 0)
                        f.Dependencies.Add(dep);
                }
            }

            if (el.TryGetProperty("files", out var files))
            {
                JsonElement? chosen = null;
                foreach (var file in files.EnumerateArray())
                {
                    var primary = file.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True;
                    if (chosen is null || primary) chosen = file;
                    if (primary) break;
                }
                if (chosen is JsonElement file2 &&
                    file2.TryGetProperty("filename", out var fn2) && file2.TryGetProperty("url", out var u))
                {
                    f.FileName = fn2.GetString() ?? "";
                    f.Url = u.GetString() ?? "";
                    if (file2.TryGetProperty("hashes", out var hs) && hs.TryGetProperty("sha1", out var s1))
                        f.Sha1 = s1.GetString();
                    if (!string.IsNullOrWhiteSpace(f.FileName) && !string.IsNullOrWhiteSpace(f.Url))
                        return f;
                }
            }
            return null;
        }

        /// <summary>下载 Modrinth 文件到游戏目录的某个子目录（mods / resourcepacks / shaderpacks / datapacks）。</summary>
        public async Task DownloadModrinthFileAsync(ModrinthFile f, string subDir)
        {
            GuardDownload();
            var dest = Path.Combine(Root, subDir, f.FileName);
            _log($"下载 {f.FileName} ...");
            Report(null);
            await DownloadToFileAsync(f.Url, dest, f.Sha1);
            _log($"√ 已保存到 {dest}");
        }

        /// <summary>安装 Modrinth 整合包（.mrpack）：解压 overrides、按索引下载 mod、自动装 Fabric。</summary>
        public async Task InstallModpackAsync(string mrpackPath)
        {
            GuardDownload();
            _log($"开始导入整合包：{Path.GetFileName(mrpackPath)}");
            var tempDir = Path.Combine(Path.GetTempPath(), "pcep-modpack-" + Guid.NewGuid().ToString("N")[..8]);
            ZipFile.ExtractToDirectory(mrpackPath, tempDir, true);

            try
            {
                // 1. overrides 覆盖到游戏根目录
                var overrides = Path.Combine(tempDir, "overrides");
                if (Directory.Exists(overrides))
                {
                    foreach (var src in Directory.EnumerateFiles(overrides, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(overrides, src);
                        var dst = Path.Combine(Root, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Copy(src, dst, true);
                    }
                    _log("overrides 文件已合并到游戏目录。");
                }

                var indexPath = Path.Combine(tempDir, "modrinth.index.json");
                if (!File.Exists(indexPath))
                {
                    _log("√ 整合包文件已解压（未找到 modrinth.index.json，跳过 mod 下载）。");
                    return;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(indexPath));
                var root = doc.RootElement;

                // 2. 依赖：确保原版 JSON 存在，Fabric 依赖则自动安装
                string mc = "";
                string? fabric = null;
                if (root.TryGetProperty("dependencies", out var deps))
                {
                    foreach (var d in deps.EnumerateObject())
                    {
                        if (d.Name == "minecraft") mc = d.Value.GetString() ?? "";
                        else if (d.Name.Contains("fabric")) fabric = d.Value.GetString();
                    }
                }
                if (mc.Length > 0)
                {
                    _log($"整合包依赖 MC {mc}，检查/补全版本 ...");
                    await EnsureVersionJsonAsync(mc);
                    if (fabric is not null)
                    {
                        _log($"检测到 Fabric 依赖（{fabric}），自动安装 ...");
                        await InstallFabricAsync(mc, fabric);
                    }
                }

                // 3. 按 index 下载文件（通常是 mods）
                if (root.TryGetProperty("files", out var files))
                {
                    int i = 0, total = files.GetArrayLength();
                    foreach (var f in files.EnumerateArray())
                    {
                        i++;
                        var relPath = f.GetProperty("path").GetString() ?? "";
                        var url = f.GetProperty("downloads").EnumerateArray().FirstOrDefault().GetString();
                        string? sha1 = null;
                        if (f.TryGetProperty("hashes", out var hs) && hs.TryGetProperty("sha1", out var s1))
                            sha1 = s1.GetString();
                        if (string.IsNullOrEmpty(url)) continue;
                        var dest = Path.Combine(Root, relPath);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        try
                        {
                            await DownloadToFileAsync(url, dest, sha1);
                        }
                        catch (Exception ex)
                        {
                            _log($"× 下载失败 {relPath}：{ex.Message}");
                        }
                        Report(i * 100.0 / Math.Max(total, 1));
                        if (i % 5 == 0 || i == total) _log($"整合包文件进度：{i}/{total}");
                    }
                }
                _log($"√ 整合包导入完成！请在「启动」页选择对应版本（{(fabric is not null ? $"fabric-loader-*-{mc}" : mc)}）启动。");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        // ================= 版本管理 / Java / 服务器状态 =================

        public void DeleteVersion(string id)
        {
            var dir = Path.Combine(VersionsDir, id);
            if (!Directory.Exists(dir)) throw new Exception("版本目录不存在。");
            Directory.Delete(dir, true);
            _log($"已删除版本：{id}");
        }

        public void RenameVersion(string oldId, string newId)
        {
            if (string.IsNullOrWhiteSpace(newId) || newId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new Exception("新名称不合法。");
            var oldDir = Path.Combine(VersionsDir, oldId);
            var newDir = Path.Combine(VersionsDir, newId);
            if (!File.Exists(Path.Combine(oldDir, oldId + ".json")))
                throw new Exception("原版本不存在。");
            if (Directory.Exists(newDir)) throw new Exception("目标名称已存在。");
            File.Move(Path.Combine(oldDir, oldId + ".json"), Path.Combine(oldDir, newId + ".json"));
            var jar = Path.Combine(oldDir, oldId + ".jar");
            if (File.Exists(jar)) File.Move(jar, Path.Combine(oldDir, newId + ".jar"));
            // 修正 JSON 内的 id
            var jsonPath = Path.Combine(oldDir, newId + ".json");
            var text = File.ReadAllText(jsonPath);
            File.WriteAllText(jsonPath, text.Replace("\"id\": \"" + oldId + "\"", "\"id\": \"" + newId + "\""));
            Directory.Move(oldDir, newDir);
            _log($"已重命名 {oldId} → {newId}");
        }

        public string BackupVersion(string id)
        {
            var dir = Path.Combine(VersionsDir, id);
            if (!Directory.Exists(dir)) throw new Exception("版本目录不存在。");
            var backups = Path.Combine(Root, "pcep_backups");
            Directory.CreateDirectory(backups);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var zipPath = Path.Combine(backups, $"{id}-{stamp}.zip");
            ZipFile.CreateFromDirectory(dir, zipPath);
            _log($"√ 已备份 {id} → {zipPath}");
            return zipPath;
        }

        /// <summary>从 Adoptium 下载指定大版本的 JRE 并返回 java.exe 路径。</summary>
        public async Task<string> DownloadJavaAsync(int major)
        {
            var url = $"https://api.adoptium.net/v3/binary/latest/{major}/ga/windows/x64/jre/hotspot/normal/eclipse";
            var zipDir = Path.Combine(Root, "pcep_java");
            Directory.CreateDirectory(zipDir);
            var zipPath = Path.Combine(zipDir, $"jre-{major}.zip");
            _log($"下载 Java {major}（Adoptium Temurin，约 40-50MB）...");
            Report(null);
            await DownloadToFileAsync(url, zipPath);

            var dest = Path.Combine(zipDir, $"jre-{major}");
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            ZipFile.ExtractToDirectory(zipPath, dest);
            var javaExe = Directory.EnumerateFiles(dest, "java.exe", SearchOption.AllDirectories).FirstOrDefault()
                          ?? throw new Exception("解压后未找到 java.exe。");
            _settings.JavaPath = javaExe;
            _settings.Save();
            _log($"√ Java {major} 安装完成：{javaExe}（已自动填入设置）");
            return javaExe;
        }

        /// <summary>确保 authlib-injector.jar 存在（BMCLAPI 优先，GitHub 回退），返回路径。</summary>
        public async Task<string> EnsureAuthlibInjectorAsync(Action<string>? output = null)
        {
            var dest = Path.Combine(Root, "authlib-injector.jar");
            if (File.Exists(dest)) return dest;
            output?.Invoke("下载 authlib-injector …");
            try
            {
                await DownloadToFileAsync(
                    "https://bmclapi2.bangbang93.com/mirrors/authlib-injector/artifact/56/authlib-injector-1.2.8.jar", dest);
            }
            catch
            {
                await DownloadToFileAsync(
                    "https://github.com/yushijinhun/authlib-injector/releases/download/v1.2.8/authlib-injector-1.2.8.jar", dest);
            }
            output?.Invoke("√ authlib-injector 下载完成");
            return dest;
        }

        /// <summary>查询 MC 服务器状态（mcsrvstat.us）。</summary>
        public async Task<(bool online, string detail)> QueryServerAsync(string address)
        {
            var json = await Http.GetStringAsync("https://api.mcsrvstat.us/3/" + Uri.EscapeDataString(address));
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("online", out var on) || on.ValueKind != JsonValueKind.True)
                return (false, "服务器离线或地址无效。");
            var detail = "";
            if (doc.RootElement.TryGetProperty("players", out var pl))
            {
                var online_ = pl.TryGetProperty("online", out var o) ? o.GetInt64() : 0;
                var max = pl.TryGetProperty("max", out var m) ? m.GetInt64() : 0;
                detail += $"在线玩家 {online_}/{max}";
            }
            if (doc.RootElement.TryGetProperty("version", out var v))
            {
                var ver = v.TryGetProperty("clean", out var c) ? c.GetString() : v.GetString();
                if (!string.IsNullOrEmpty(ver)) detail += " · " + ver;
            }
            if (doc.RootElement.TryGetProperty("motd", out var motd) && motd.TryGetProperty("clean", out var mc2))
                detail += "\nMOTD: " + string.Join(" ", mc2.EnumerateArray().Select(x => x.GetString()));
            return (true, detail);
        }

        // ================= 实例独立设置 =================

        public sealed class InstanceOverrides
        {
            public int MaxMemoryMB { get; set; } = 0;   // 0 = 跟随全局
            public string CustomJvmArgs { get; set; } = "";
            public int GameWidth { get; set; } = 0;
            public int GameHeight { get; set; } = 0;
        }

        private string InstanceSettingsPath(string id)
            => Path.Combine(VersionsDir, id, "pcep_instance.json");

        public InstanceOverrides LoadInstanceSettings(string id)
        {
            try
            {
                var p = InstanceSettingsPath(id);
                if (File.Exists(p))
                    return JsonSerializer.Deserialize<InstanceOverrides>(File.ReadAllText(p), _jsonOpts) ?? new InstanceOverrides();
            }
            catch { }
            return new InstanceOverrides();
        }

        public void SaveInstanceSettings(string id, InstanceOverrides ov)
        {
            try
            {
                var p = InstanceSettingsPath(id);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, JsonSerializer.Serialize(ov, new JsonSerializerOptions { WriteIndented = true }));
                _log($"已保存实例独立设置：{id}");
            }
            catch (Exception ex) { _log("× 保存实例设置失败：" + ex.Message); }
        }

        // ================= 百宝箱功能 =================

        /// <summary>清理游戏垃圾（日志、崩溃报告、旧版缓存），返回 (文件数, 释放 MB)。</summary>
        public (int files, double mb) CleanGameGarbage()
        {
            int files = 0; long bytes = 0;
            void CleanDir(string? dir)
            {
                if (dir is null || !Directory.Exists(dir)) return;
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        bytes += fi.Length;
                        fi.Delete();
                        files++;
                    }
                    catch { }
                }
            }
            CleanDir(Path.Combine(Root, "logs"));
            CleanDir(Path.Combine(Root, "crash-reports"));
            CleanDir(Path.Combine(Root, "debug"));
            try
            {
                var latest = Path.Combine(Root, "latest.log");
                if (File.Exists(latest)) { bytes += new FileInfo(latest).Length; File.Delete(latest); files++; }
                var dbg = Path.Combine(Root, "debug.log");
                if (File.Exists(dbg)) { bytes += new FileInfo(dbg).Length; File.Delete(dbg); files++; }
            }
            catch { }
            _log($"√ 已清理 {files} 个垃圾文件，释放 {bytes / 1048576.0:F1} MB");
            return (files, bytes / 1048576.0);
        }

        /// <summary>下载正版玩家的皮肤（Mojang API + Crafatar）。</summary>
        public async Task<string> DownloadSkinAsync(string playerName)
        {
            var profJson = await Http.GetStringAsync("https://api.mojang.com/users/profiles/minecraft/" + Uri.EscapeDataString(playerName));
            using var doc = JsonDocument.Parse(profJson);
            var uuid = doc.RootElement.GetProperty("id").GetString()
                       ?? throw new Exception("未找到该正版玩家，请检查名字是否正确。");
            var dir = Path.Combine(Root, "pcep_skins");
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, playerName + ".png");
            await DownloadToFileAsync("https://crafatar.com/skins/" + uuid, dest);
            _log($"√ 已下载 {playerName} 的皮肤到 {dest}");
            return dest;
        }

        /// <summary>用高速下载引擎下载任意文件。</summary>
        public async Task<string> DownloadCustomFileAsync(string url, string destDir, string fileName)
        {
            if (!url.StartsWith("http://") && !url.StartsWith("https://"))
                throw new Exception("下载地址必须以 http:// 或 https:// 开头。");
            Directory.CreateDirectory(destDir);
            var dest = Path.Combine(destDir, string.IsNullOrWhiteSpace(fileName)
                ? Uri.UnescapeDataString(new Uri(url).Segments[^1]) : fileName);
            _log("开始下载：" + url);
            Report(null);
            await DownloadToFileAsync(url, dest);
            _log($"√ 已保存到 {dest}");
            return dest;
        }

        /// <summary>扫描本机全部 Java（路径 + 大版本号）。</summary>
        public List<(string path, int major)> ListJavas()
        {
            var found = new List<(string, int)>();
            var seen = new HashSet<string>();
            void AddIfExists(string? p)
            {
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p) && seen.Add(p))
                    found.Add((p, GetJavaMajor(p)));
            }
            AddIfExists(_settings.JavaPath);
            var jh = Environment.GetEnvironmentVariable("JAVA_HOME");
            if (!string.IsNullOrEmpty(jh)) AddIfExists(Path.Combine(jh, "bin", "java.exe"));
            foreach (var baseDir in new[]
            {
                @"C:\Program Files\Java", @"C:\Program Files\Eclipse Adoptium",
                @"C:\Program Files\Microsoft", @"C:\Program Files\Zulu",
                @"C:\Program Files\BellSoft", @"C:\Program Files\Amazon Corretto",
                @"C:\Program Files (x86)\Java"
            })
            {
                if (Directory.Exists(baseDir))
                    foreach (var d in Directory.GetDirectories(baseDir))
                        AddIfExists(Path.Combine(d, "bin", "java.exe"));
            }
            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (pathEnv is not null)
                foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    AddIfExists(Path.Combine(dir.Trim(), "java.exe"));
            return found;
        }
    }
}

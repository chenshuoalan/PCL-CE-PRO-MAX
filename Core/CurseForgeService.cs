using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PceCeProMax.Core
{
    public sealed class CfMod
    {
        public int Id { get; set; }
        public string Slug { get; set; } = "";
        public string Name { get; set; } = "";
        public string Summary { get; set; } = "";
        public string LogoUrl { get; set; } = "";
        public string WebsiteUrl { get; set; } = "";
        public string Type { get; set; } = "mod";
        public long Downloads { get; set; }
    }

    public sealed class CfFile
    {
        public int Id { get; set; }
        public string DisplayName { get; set; } = "";
        public string FileName { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public long FileLength { get; set; }
        public string Sha1 { get; set; } = "";
        public List<string> GameVersions { get; set; } = new();
        public List<string> Loaders { get; set; } = new();
        /// <summary>官方 API 返回的 required 前置 modId（免费通道可能为空）。</summary>
        public List<int> RequiredDependencyModIds { get; set; } = new();
    }

    /// <summary>未填写 CurseForge API Key 时，仅支持热门项目与项目链接/ID。</summary>
    public sealed class CurseForgeKeyRequiredException : Exception
    {
        public CurseForgeKeyRequiredException(string message) : base(message) { }
    }

    /// <summary>
    /// CurseForge 双通道：
    /// - 填了 API Key：官方 API 全量搜索 + 文件列表 + 前置依赖。
    /// - 没填 Key：cfwidget 提供热门项目与指定项目信息，CDN 直链下载（不内置任何人的 Key）。
    /// </summary>
    public static class CurseForgeService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
        private const string ApiBase = "https://api.curseforge.com/v1";
        private const string WidgetBase = "https://api.cfwidget.com";

        private static string Key => AppData.Settings.CurseForgeApiKey.Trim();
        public static bool HasKey => Key.Length > 0;
        public static string ApiKey => Key;

        public static int ClassId(string mode) => mode switch
        {
            "mod" => 6,
            "modpack" => 4471,
            "resourcepack" => 12,
            "shader" => 6552,
            "datapack" => 6945,
            _ => 6
        };

        private static string WidgetPath(string mode) => mode switch
        {
            "modpack" => "modpacks",
            "resourcepack" => "texture-packs",
            "shader" => "shaders",
            "datapack" => "data-packs",
            _ => "mc-mods"
        };

        private static int LoaderType(string? loader) => (loader ?? "").ToLowerInvariant() switch
        {
            "forge" => 1,
            "fabric" => 4,
            "quilt" => 5,
            "neoforge" => 6,
            _ => 0
        };

        private static string WidgetLoader(string? loader) => (loader ?? "").ToLowerInvariant() switch
        {
            "forge" => "forge",
            "fabric" => "fabric",
            "quilt" => "quilt",
            "neoforge" => "neoforge",
            _ => ""
        };

        // ================= 搜索 =================

        public static async Task<List<CfMod>> SearchAsync(string query, string mode, string? gameVersion, string? loader)
        {
            return HasKey
                ? await SearchOfficialAsync(query, mode, gameVersion, loader)
                : await SearchKeylessAsync(query, mode);
        }

        private static async Task<List<CfMod>> SearchOfficialAsync(string query, string mode, string? gameVersion, string? loader)
        {
            var args = new List<string>
            {
                "gameId=432",
                "classId=" + ClassId(mode),
                "pageSize=40",
                "sortField=2",
                "sortOrder=desc"
            };
            if (!string.IsNullOrWhiteSpace(query)) args.Add("searchFilter=" + Uri.EscapeDataString(query));
            if (!string.IsNullOrWhiteSpace(gameVersion) && gameVersion != "任意")
                args.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));
            if (mode == "mod" && LoaderType(loader) > 0)
                args.Add("modLoaderType=" + LoaderType(loader));

            var json = await GetOfficialJsonAsync($"{ApiBase}/mods/search?{string.Join("&", args)}");
            using var doc = JsonDocument.Parse(json);
            var result = new List<CfMod>();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var el in data.EnumerateArray())
                {
                    var m = ParseOfficialMod(el, mode);
                    if (m.Id > 0) result.Add(m);
                }
            return result;
        }

        private static async Task<List<CfMod>> SearchKeylessAsync(string query, string mode)
        {
            var q = (query ?? "").Trim();
            var result = new List<CfMod>();

            // 1) 直接是 CurseForge 链接 / 项目 ID / slug
            if (TryParseCurseForgeRef(q, mode, out var idOrSlug))
            {
                var m = await GetProjectAsync(idOrSlug, mode);
                if (m.Id > 0) result.Add(m);
                return result;
            }

            // 2) 没填 Key 时给出常用模组，支持按名称/简介过滤
            if (mode == "mod")
            {
                foreach (var p in PopularMods)
                {
                    if (q.Length > 0 &&
                        !p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                        !p.Slug.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                        !p.Desc.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                    result.Add(new CfMod
                    {
                        Id = 0,
                        Slug = p.Slug,
                        Name = p.Name,
                        Summary = p.Desc,
                        Type = "mod",
                        WebsiteUrl = "https://www.curseforge.com/minecraft/mc-mods/" + p.Slug
                    });
                }
            }

            if (result.Count > 0) return result;
            throw new CurseForgeKeyRequiredException(
                "未填写 CurseForge API Key 时只能浏览热门模组，或粘贴 CurseForge 项目链接 / 项目 ID / slug。\n\n" +
                "要搜索全量 CurseForge 模组，请到「设置 → 下载」填写 API Key（免费申请：console.curseforge.com）。");
        }

        private static bool TryParseCurseForgeRef(string q, string mode, out string idOrSlug)
        {
            idOrSlug = "";
            if (string.IsNullOrWhiteSpace(q)) return false;

            if (q.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(q, UriKind.Absolute, out var uri))
            {
                var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var type = WidgetPath(mode);
                var idx = Array.FindIndex(segs, s => s.Equals(type, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0 && idx + 1 < segs.Length)
                {
                    idOrSlug = segs[idx + 1];
                    return idOrSlug.Length > 0;
                }
                // 链接里只有 files/{id} 时，取项目 id 不可靠，交给 slug 规则
            }

            if (q.All(char.IsDigit) && q.Length is > 0 and < 12)
            {
                idOrSlug = q;
                return true;
            }

            if (Regex.IsMatch(q, "^[a-z0-9][a-z0-9-]{1,80}$", RegexOptions.IgnoreCase) &&
                !q.Contains(' '))
            {
                idOrSlug = q;
                return true;
            }
            return false;
        }

        // ================= 项目 / 文件 =================

        public static async Task<CfMod> GetProjectAsync(string idOrSlug, string mode)
        {
            var path = $"{WidgetBase}/minecraft/{WidgetPath(mode)}/{Uri.EscapeDataString(idOrSlug)}";
            var json = await GetWidgetJsonAsync(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var m = new CfMod
            {
                Id = (int)Num(root, "id"),
                Slug = Str(root, "slug"),
                Name = Str(root, "title"),
                Summary = Str(root, "summary"),
                LogoUrl = Str(root, "thumbnail"),
                Type = mode
            };
            if (root.TryGetProperty("urls", out var urls))
                m.WebsiteUrl = Str(urls, "curseforge");
            if (m.WebsiteUrl.Length == 0 && m.Slug.Length > 0)
                m.WebsiteUrl = $"https://www.curseforge.com/minecraft/{WidgetPath(mode)}/{m.Slug}";
            if (root.TryGetProperty("downloads", out var d))
            {
                if (d.ValueKind == JsonValueKind.Number) m.Downloads = d.GetInt64();
                else if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number)
                    m.Downloads = t.GetInt64();
            }
            return m;
        }

        /// <summary>拿当前游戏版本/加载器匹配的推荐文件（免费通道）。</summary>
        public static async Task<CfFile> GetRecommendedFileAsync(CfMod mod, string mode, string? gameVersion, string? loader)
        {
            var args = new List<string>();
            if (!string.IsNullOrWhiteSpace(gameVersion) && gameVersion != "任意")
                args.Add("version=" + Uri.EscapeDataString(gameVersion));
            var l = WidgetLoader(loader);
            if (mode == "mod" && l.Length > 0) args.Add("loader=" + l);
            var url = $"{WidgetBase}/minecraft/{WidgetPath(mode)}/{mod.Id}";
            if (mod.Id <= 0) url = $"{WidgetBase}/minecraft/{WidgetPath(mode)}/{Uri.EscapeDataString(mod.Slug)}";
            if (args.Count > 0) url += "?" + string.Join("&", args);

            var json = await GetWidgetJsonAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("download", out var dl) || dl.ValueKind != JsonValueKind.Object)
                throw new Exception("CurseForge 项目没有可下载文件（作者可能关闭了第三方下载）。");
            return ParseWidgetFile(dl);
        }

        /// <summary>官方 API：某项目的文件列表（含依赖）。</summary>
        public static async Task<List<CfFile>> GetOfficialFilesAsync(int modId, string? gameVersion, string? loader)
        {
            var args = new List<string> { "pageSize=50" };
            if (!string.IsNullOrWhiteSpace(gameVersion) && gameVersion != "任意")
                args.Add("gameVersion=" + Uri.EscapeDataString(gameVersion));
            if (LoaderType(loader) > 0) args.Add("modLoaderType=" + LoaderType(loader));
            var json = await GetOfficialJsonAsync($"{ApiBase}/mods/{modId}/files?{string.Join("&", args)}");
            using var doc = JsonDocument.Parse(json);
            var result = new List<CfFile>();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var el in data.EnumerateArray())
                {
                    var f = ParseOfficialFile(el);
                    if (f.Id > 0 && f.DownloadUrl.Length > 0) result.Add(f);
                }
            return result;
        }

        private static CfMod ParseOfficialMod(JsonElement el, string mode)
        {
            var m = new CfMod
            {
                Id = (int)Num(el, "id"),
                Slug = Str(el, "slug"),
                Name = Str(el, "name"),
                Summary = Str(el, "summary"),
                Type = mode,
                Downloads = Num(el, "downloadCount")
            };
            if (el.TryGetProperty("logo", out var logo)) m.LogoUrl = Str(logo, "url");
            if (el.TryGetProperty("links", out var links)) m.WebsiteUrl = Str(links, "websiteUrl");
            return m;
        }

        private static CfFile ParseOfficialFile(JsonElement el)
        {
            var f = new CfFile
            {
                Id = (int)Num(el, "id"),
                DisplayName = Str(el, "displayName"),
                FileName = Str(el, "fileName"),
                FileLength = Num(el, "fileLength"),
                DownloadUrl = Str(el, "downloadUrl")
            };
            if (f.DownloadUrl.Length == 0 && f.FileName.Length > 0 && f.Id > 0)
                f.DownloadUrl = BuildCdnUrl(f.Id, f.FileName);
            if (el.TryGetProperty("hashes", out var hs)) f.Sha1 = Str(hs, "sha1");
            if (el.TryGetProperty("gameVersions", out var gvs) && gvs.ValueKind == JsonValueKind.Array)
                foreach (var g in gvs.EnumerateArray())
                {
                    var s = g.GetString();
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    if (s is "Forge" or "Fabric" or "NeoForge" or "Quilt") f.Loaders.Add(s);
                    else f.GameVersions.Add(s);
                }
            if (el.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array)
                foreach (var d in deps.EnumerateArray())
                {
                    var rel = (int)Num(d, "relationType");
                    var id = (int)Num(d, "modId");
                    if (rel == 3 && id > 0) f.RequiredDependencyModIds.Add(id); // 3 = RequiredDependency
                }
            return f;
        }

        private static CfFile ParseWidgetFile(JsonElement dl)
        {
            var f = new CfFile
            {
                Id = (int)Num(dl, "id"),
                DisplayName = Str(dl, "display"),
                FileName = Str(dl, "name"),
                FileLength = Num(dl, "filesize")
            };
            if (dl.TryGetProperty("versions", out var vs) && vs.ValueKind == JsonValueKind.Array)
                foreach (var v in vs.EnumerateArray())
                {
                    var s = v.GetString();
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    if (s is "Forge" or "Fabric" or "NeoForge" or "Quilt") f.Loaders.Add(s);
                    else if (s is not "Client" and not "Server") f.GameVersions.Add(s);
                }
            if (f.Id > 0 && f.FileName.Length > 0) f.DownloadUrl = BuildCdnUrl(f.Id, f.FileName);
            return f;
        }

        private static string BuildCdnUrl(int fileId, string fileName)
            => $"https://mediafilez.forgecdn.net/files/{fileId / 1000}/{fileId % 1000}/{Uri.EscapeDataString(fileName)}";

        // ================= 下载 =================

        public static async Task DownloadAsync(CfFile file, string subDir)
        {
            var rc = RemoteConfig.Current;
            if (rc.Loaded && !rc.DownloadEnabled)
                throw new Exception("下载功能已由维护者临时关闭：" +
                    (string.IsNullOrWhiteSpace(rc.Notice) ? "请稍后再试。" : rc.Notice));

            if (string.IsNullOrWhiteSpace(file.DownloadUrl))
                throw new Exception("该文件没有可用的下载地址（作者可能关闭了第三方下载）。");

            var dest = Path.Combine(AppData.Core.Root, subDir, file.FileName);
            if (File.Exists(dest) && (file.FileLength <= 0 || new FileInfo(dest).Length == file.FileLength))
            {
                AppData.Log($"文件已存在，跳过：{file.FileName}");
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var tmp = dest + ".pcep.cf." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            AppData.Log($"下载 CurseForge 文件：{file.FileName}（{file.FileLength / 1048576.0:F1} MB）");
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, file.DownloadUrl);
                req.Headers.UserAgent.ParseAdd("PCE-CE-Pro-Max/1.0 (Windows)");
                // 2026 年起 CurseForge CDN 对部分文件要求 API Key；填了就带上，没填也先尝试
                if (HasKey) req.Headers.TryAddWithoutValidation("x-api-key", Key);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                await using (var src = await resp.Content.ReadAsStreamAsync())
                await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    await src.CopyToAsync(fs);
                }

                if (!string.IsNullOrWhiteSpace(file.Sha1))
                {
                    using var fs = File.OpenRead(tmp);
                    var sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(fs)).ToLowerInvariant();
                    if (!sha1.Equals(file.Sha1, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("文件校验失败（SHA1 不一致），请重试。");
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
                AppData.Log($"√ 已保存到 {dest}");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw new Exception("下载失败：" + ex.Message);
            }
        }

        // ================= 前置依赖 =================

        /// <summary>官方 API 通道：递归安装 required 前置。</summary>
        public static async Task<int> InstallDependenciesAsync(CfFile parent, string gameVersion, string loader, HashSet<int> visited)
        {
            int count = 0;
            foreach (var depId in parent.RequiredDependencyModIds)
            {
                if (!visited.Add(depId)) continue;
                List<CfFile> files;
                try { files = await GetOfficialFilesAsync(depId, gameVersion, loader); }
                catch (Exception ex) { AppData.Log($"× 读取 CurseForge 前置 {depId} 失败：{ex.Message}"); continue; }
                var dep = files.FirstOrDefault();
                if (dep is null)
                {
                    AppData.Log($"× 前置 {depId} 没有匹配当前游戏/加载器的文件，已跳过。");
                    continue;
                }
                var existing = Path.Combine(AppData.Core.Root, "mods", dep.FileName);
                if (File.Exists(existing))
                {
                    AppData.Log($"前置已存在，跳过：{dep.FileName}");
                }
                else
                {
                    AppData.Log($"自动安装 CurseForge 前置：{dep.FileName}");
                    await DownloadAsync(dep, "mods");
                    count++;
                }
                count += await InstallDependenciesAsync(dep, gameVersion, loader, visited);
            }
            return count;
        }

        /// <summary>
        /// 免费通道：从 jar 内 fabric.mod.json / mods.toml 读取前置 modId，
        /// 用常见 modId → CurseForge slug 映射尽力补全。识别不了的会写日志提示手动安装。
        /// </summary>
        public static async Task<int> TryInstallJarDependenciesAsync(string jarPath, string gameVersion, string loader, HashSet<string> visited)
        {
            var ids = ReadRequiredModIds(jarPath);
            int count = 0;
            foreach (var id in ids)
            {
                if (!visited.Add(id)) continue;
                if (!ModIdToSlug.TryGetValue(id, out var slug))
                {
                    AppData.Log($"未自动识别前置「{id}」，如启动报缺前置请手动安装。");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(slug)) continue;
                try
                {
                    var depMod = await GetProjectAsync(slug, "mod");
                    var depFile = await GetRecommendedFileAsync(depMod, "mod", gameVersion, loader);
                    var dest = Path.Combine(AppData.Core.Root, "mods", depFile.FileName);
                    if (File.Exists(dest))
                    {
                        AppData.Log($"前置已存在，跳过：{depFile.FileName}");
                    }
                    else
                    {
                        AppData.Log($"自动安装 CurseForge 前置：{depFile.FileName}");
                        await DownloadAsync(depFile, "mods");
                        count++;
                    }
                    count += await TryInstallJarDependenciesAsync(dest, gameVersion, loader, visited);
                }
                catch (Exception ex)
                {
                    AppData.Log($"× 自动安装前置 {slug} 失败：{ex.Message}");
                }
            }
            return count;
        }

        private static readonly Dictionary<string, string> ModIdToSlug = new(StringComparer.OrdinalIgnoreCase)
        {
            ["fabric-api"] = "fabric-api",
            ["fabric_api"] = "fabric-api",
            ["cloth-config"] = "cloth-config",
            ["cloth_config"] = "cloth-config",
            ["architectury"] = "architectury-api",
            ["architectury-api"] = "architectury-api",
            ["geckolib"] = "geckolib",
            ["curios"] = "curios",
            ["patchouli"] = "patchouli",
            ["jade"] = "jade",
            ["rei"] = "rei",
            ["roughly-enough-items"] = "rei",
            ["sodium"] = "sodium",
            ["iris"] = "iris",
            ["kotlinforforge"] = "kotlin-for-forge",
            ["kotlin-for-forge"] = "kotlin-for-forge",
            ["bookshelf"] = "bookshelf-lib",
            ["balm"] = "balm",
            ["puzzleslib"] = "puzzles-lib",
            ["puzzles-lib"] = "puzzles-lib",
            ["citadel"] = "citadel",
            ["terrablender"] = "terrablender",
            ["flywheel"] = "flywheel",
            ["registrate"] = "registrate",
            ["create"] = "create",
            ["ae2"] = "ae2",
            ["ftb-library-forge"] = "ftb-library-forge",
            ["ftblibrary"] = "ftb-library-forge",
            ["forge"] = "",
            ["minecraft"] = "",
            ["java"] = "",
            ["neoforge"] = "",
            ["quilt_loader"] = ""
        };

        private static List<string> ReadRequiredModIds(string jarPath)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var zip = ZipFile.OpenRead(jarPath);

                var fabric = zip.GetEntry("fabric.mod.json");
                if (fabric is not null)
                {
                    using var sr = new StreamReader(fabric.Open(), Encoding.UTF8);
                    using var doc = JsonDocument.Parse(sr.ReadToEnd());
                    if (doc.RootElement.TryGetProperty("depends", out var dep) && dep.ValueKind == JsonValueKind.Object)
                        foreach (var p in dep.EnumerateObject())
                            if (!string.IsNullOrWhiteSpace(p.Name)) ids.Add(p.Name);
                }

                var toml = zip.GetEntry("META-INF/mods.toml");
                if (toml is not null)
                {
                    using var sr = new StreamReader(toml.Open(), Encoding.UTF8);
                    var text = sr.ReadToEnd();
                    foreach (var block in text.Split("[[", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!block.Contains("dependencies", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!Regex.IsMatch(block, @"mandatory\s*=\s*true", RegexOptions.IgnoreCase)) continue;
                        var m = Regex.Match(block, @"modId\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase);
                        if (m.Success) ids.Add(m.Groups[1].Value);
                    }
                }
            }
            catch (Exception ex)
            {
                AppData.Log("读取 jar 前置信息失败：" + ex.Message);
            }
            return ids.Where(i => !string.IsNullOrWhiteSpace(i)).ToList();
        }

        // ================= HTTP =================

        private static async Task<string> GetOfficialJsonAsync(string url)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("x-api-key", Key);
            req.Headers.UserAgent.ParseAdd("PCE-CE-Pro-Max/1.0 (Windows)");
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await Http.SendAsync(req);
            var text = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                throw new Exception($"CurseForge API 返回 {(int)resp.StatusCode}：" + Short(text));
            return text;
        }

        private static async Task<string> GetWidgetJsonAsync(string url)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd("PCE-CE-Pro-Max/1.0 (Windows)");
                using var resp = await Http.SendAsync(req);
                if ((int)resp.StatusCode == 202)
                {
                    await Task.Delay(1500);
                    continue;
                }
                var text = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                    throw new Exception($"CurseForge 项目信息返回 {(int)resp.StatusCode}：" + Short(text));
                return text;
            }
            throw new Exception("CurseForge 项目信息仍在同步，请稍后重试。");
        }

        private static string Short(string s) => s.Length > 300 ? s[..300] : s;

        private static string Str(JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        private static long Num(JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

        // ================= 免费通道热门项目 =================

        private static readonly (string Slug, string Name, string Desc)[] PopularMods =
        {
            ("jei", "Just Enough Items (JEI)", "查看物品与配方，几乎所有整合包必备"),
            ("fabric-api", "Fabric API", "Fabric 生态核心前置，大多数 Fabric 模组依赖"),
            ("sodium", "Sodium", "高性能渲染优化，显著提升帧数"),
            ("iris", "Iris Shaders", "光影加载器，兼容 OptiFine 光影"),
            ("create", "Create", "机械动力：齿轮、传送带与自动化"),
            ("ae2", "Applied Energistics 2", "应用能源：数字存储与自动化网络"),
            ("journeymap", "JourneyMap", "实时地图与小地图"),
            ("xaeros-minimap", "Xaero's Minimap", "轻量小地图，支持路径点"),
            ("xaeros-world-map", "Xaero's World Map", "全屏世界地图"),
            ("cloth-config", "Cloth Config API", "大量模组使用的配置界面前置"),
            ("architectury-api", "Architectury API", "跨加载器模组前置"),
            ("geckolib", "GeckoLib", "动画实体模组前置"),
            ("curios", "Curios API", "饰品栏前置"),
            ("patchouli", "Patchouli", "游戏内指南书前置"),
            ("appleskin", "AppleSkin", "显示饥饿值与饱和度"),
            ("jade", "Jade", "方块信息提示（WAILA 后继）"),
            ("waystones", "Waystones", "传送石碑"),
            ("farmers-delight", "Farmer's Delight", "农业与料理扩展"),
            ("twilight-forest", "The Twilight Forest", "暮色森林维度冒险"),
            ("biomes-o-plenty", "Biomes O' Plenty", "大量新群系"),
            ("mekanism", "Mekanism", "科技与能源自动化"),
            ("immersive-engineering", "Immersive Engineering", "沉浸式科技工程"),
            ("storage-drawers", "Storage Drawers", "抽屉式存储"),
            ("sophisticated-backpacks", "Sophisticated Backpacks", "可升级背包")
        };
    }
}

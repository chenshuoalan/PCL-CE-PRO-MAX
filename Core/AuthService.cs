using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PceCeProMax.Core
{
    public sealed class AccountItem
    {
        public string Type { get; set; } = "offline";  // offline / msa / thirdparty
        public string Name { get; set; } = "";
        public string Uuid { get; set; } = "";
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";  // 仅微软账号
        public string AuthServer { get; set; } = "";    // 仅第三方 Yggdrasil 服务器
        /// <summary>登录时实际使用的微软 Client ID（刷新令牌必须用同一个，否则会 invalid_grant）。</summary>
        public string MsaClientId { get; set; } = "";
        public DateTime ExpiresAt { get; set; } = DateTime.MinValue;

        public string Id => Uuid.Length > 0 ? Uuid : Name;

        public string TypeLabel => Type switch
        {
            "msa" => "微软正版",
            "thirdparty" => "第三方",
            _ => "离线"
        };
    }

    /// <summary>账号认证：离线 / 微软正版（OAuth 设备码）/ 第三方 Yggdrasil（authlib-injector）。</summary>
    public static class AuthService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

        // 旧版本曾内置 Prism Launcher 的 Azure Client ID。
        // 该 ID 已废弃：只用于识别并清理旧账号，绝不用于新的登录或刷新。
        private const string RetiredPrismClientId = "c36a9fb6-4f2a-41ff-90bd-ae7cc92031eb";

        private static bool IsRetiredClientId(string? id)
            => !string.IsNullOrWhiteSpace(id) &&
               id.Trim().Equals(RetiredPrismClientId, StringComparison.OrdinalIgnoreCase);

        /// <summary>微软登录是否已配置（必须填写自己的 Azure 应用 Client ID）。</summary>
        public static bool IsMicrosoftLoginConfigured => !string.IsNullOrWhiteSpace(MsaClientId);

        /// <summary>
        /// 当前使用的微软 Client ID：环境变量 PCL_MS_CLIENT_ID &gt; 设置页填写值。
        /// 不再提供任何内置公共 ID；留空表示未配置。
        /// </summary>
        private static string MsaClientId
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("PCL_MS_CLIENT_ID");
                if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
                var cfg = PceCeProMax.AppData.Settings.MsaClientId;
                return IsRetiredClientId(cfg) ? "" : cfg.Trim();
            }
        }

        public static string OfflineUuid(string name)
        {
            var md5 = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
            md5[6] = (byte)((md5[6] & 0x0F) | 0x30);
            md5[8] = (byte)((md5[8] & 0x3F) | 0x80);
            return new Guid(md5.Take(16).ToArray()).ToString();
        }

        // ================= 离线 =================

        public static AccountItem LoginOffline(string name)
        {
            name = name.Trim();
            if (name.Length == 0) throw new Exception("请输入玩家名。");
            return new AccountItem { Type = "offline", Name = name, Uuid = OfflineUuid(name) };
        }

        // ================= 微软正版（设备码流） =================

        public sealed class DeviceLogin
        {
            public string UserCode { get; set; } = "";
            public string VerifyUrl { get; set; } = "";
            public string DeviceCode { get; set; } = "";
            public int Interval { get; set; } = 5;
            /// <summary>本次设备码使用的 Client ID（轮询时必须一致）。</summary>
            public string ClientId { get; set; } = "";
            /// <summary>非空表示发生过 Client ID 自动回退，需要提示用户。</summary>
            public string Notice { get; set; } = "";
        }

        /// <summary>申请设备码。只返回原始 JSON，便于上层判断 Client ID 是否有效。</summary>
        private static async Task<string> RequestDeviceCodeJsonAsync(string clientId)
        {
            var resp = await Http.PostAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["scope"] = "XboxLive.signin offline_access"
                }));
            return await resp.Content.ReadAsStringAsync();
        }

        /// <summary>响应是否表示「Client ID 本身无效/不存在」。</summary>
        private static bool IsInvalidClient(string json) =>
            json.Contains("AADSTS700016") ||     // 应用在目录中不存在（ID 填错或未注册）
            json.Contains("unauthorized_client") ||
            json.Contains("invalid_client") ||
            json.Contains("AADSTS70011");        // scope 被该应用拒绝

        /// <summary>校验一个 Client ID 是否真的能向微软申请设备码（用于保存前检查）。</summary>
        public static async Task<(bool Ok, string Message)> CheckClientIdAsync(string clientId)
        {
            clientId = clientId.Trim();
            if (clientId.Length == 0)
                return (false, "请填写你自己的微软 Azure 应用 Client ID。启动器不再内置 Prism Launcher 等第三方公共 ID。");
            if (!Guid.TryParse(clientId, out _))
                return (false, "Client ID 格式不正确，应为 xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx。");
            try
            {
                var json = await RequestDeviceCodeJsonAsync(clientId);
                if (IsInvalidClient(json))
                    return (false, "微软服务器上没有这个应用：该 Client ID 不存在或不允许个人账号登录。请确认是在「应用注册」里复制的「应用程序(客户端) ID」。");
                if (!json.Contains("device_code"))
                    return (false, "微软返回异常：" + ShortError(json));
                return (true, "");
            }
            catch (Exception ex)
            {
                return (false, "网络请求失败：" + ex.Message);
            }
        }

        /// <summary>从微软的 JSON 错误里提取可读信息（优先 error_description 的首句）。</summary>
        private static string ShortError(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var desc = doc.RootElement.TryGetProperty("error_description", out var ed) ? ed.GetString() : null;
                if (!string.IsNullOrWhiteSpace(desc))
                {
                    var s = desc.Replace("\r", " ").Replace("\n", " ");
                    var cut = s.IndexOf("Trace ID", StringComparison.OrdinalIgnoreCase);
                    if (cut > 0) s = s[..cut];
                    if (json.Contains("AADSTS700016"))
                        return "Client ID 无效：微软服务器上不存在该应用（AADSTS700016）。请填写你自己 Azure 应用注册里的「应用程序(客户端) ID」，并确认账户类型允许个人 Microsoft 账户。";
                    return s.Trim();
                }
                if (doc.RootElement.TryGetProperty("error", out var er)) return er.GetString() ?? json;
            }
            catch { }
            return json.Length > 300 ? json[..300] : json;
        }

        public static async Task<DeviceLogin> BeginMicrosoftLoginAsync()
        {
            var clientId = MsaClientId;
            if (string.IsNullOrWhiteSpace(clientId))
                throw new Exception("微软正版登录需要你自己的 Azure 应用 Client ID。请先在账号页填写（页面内有注册步骤），启动器不再借用 Prism Launcher 等第三方公共 ID。");

            var json = await RequestDeviceCodeJsonAsync(clientId);
            if (IsInvalidClient(json))
                throw new Exception("微软登录失败：" + ShortError(json));

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("device_code", out var dc))
                throw new Exception("微软登录服务请求失败：" + ShortError(json));
            return new DeviceLogin
            {
                UserCode = doc.RootElement.GetProperty("user_code").GetString() ?? "",
                VerifyUrl = doc.RootElement.TryGetProperty("verification_uri", out var vu) ? vu.GetString() ?? "" : "https://www.microsoft.com/link",
                DeviceCode = dc.GetString() ?? "",
                Interval = doc.RootElement.TryGetProperty("interval", out var iv) ? iv.GetInt32() : 5,
                ClientId = clientId,
                Notice = ""
            };
        }

        /// <summary>轮询一次设备码登录。返回 null 表示用户尚未完成授权。</summary>
        public static async Task<AccountItem?> PollMicrosoftLoginAsync(DeviceLogin login)
        {
            var resp = await Http.PostAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    // 必须与申请设备码时使用的 Client ID 完全一致
                    ["client_id"] = string.IsNullOrWhiteSpace(login.ClientId) ? MsaClientId : login.ClientId,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = login.DeviceCode
                }));
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                var code = err.GetString();
                if (code == "authorization_pending" || code == "slow_down") return null;
                throw new Exception("微软登录失败：" + ShortError(json));
            }

            var msaAccessToken = doc.RootElement.GetProperty("access_token").GetString() ?? "";
            var refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? "" : "";
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 86400;
            var usedClientId = string.IsNullOrWhiteSpace(login.ClientId) ? MsaClientId : login.ClientId;
            return await FinishMicrosoftLoginAsync(msaAccessToken, refreshToken, expiresIn, usedClientId);
        }

        /// <summary>MSA token → XBL → XSTS → Minecraft → Profile。</summary>
        private static async Task<AccountItem> FinishMicrosoftLoginAsync(string msaToken, string refreshToken, long expiresIn, string clientId = "")
        {
            // 1. XBL —— RelyingParty 必须是 http://auth.xboxlive.com（不是 http://xboxlive.com，后者返回 400）
            var xblJson = await PostJsonAsync("https://user.auth.xboxlive.com/user/authenticate",
                $$"""{"Properties":{"AuthMethod":"RPS","SiteName":"user.auth.xboxlive.com","RpsTicket":"d={{msaToken}}"},"RelyingParty":"http://auth.xboxlive.com","TokenType":"JWT"}""");
            var xblToken = xblJson.RootElement.GetProperty("Token").GetString() ?? "";

            // 2. XSTS —— 路径是 /xsts/authorize（不是 /authorize，后者 404）；
            //    RelyingParty 必须是 rp://api.minecraftservices.com/ 才能用于 Minecraft
            var xstsJson = await PostJsonAsync("https://xsts.auth.xboxlive.com/xsts/authorize",
                $$"""{"Properties":{"SandboxId":"RETAIL","UserTokens":["{{xblToken}}"]},"RelyingParty":"rp://api.minecraftservices.com/","TokenType":"JWT"}""");
            var xstsToken = xstsJson.RootElement.GetProperty("Token").GetString() ?? "";
            var uhs = xstsJson.RootElement.GetProperty("DisplayClaims")
                .GetProperty("xui")[0].GetProperty("uhs").GetString() ?? "";

            // 3. Minecraft services
            var mcJson = await PostJsonAsync("https://api.minecraftservices.com/authentication/login_with_xbox",
                $$"""{"identityToken":"XBL3.0 x={{uhs}};{{xstsToken}}"}""");
            var mcToken = mcJson.RootElement.GetProperty("access_token").GetString() ?? "";

            // 4. Profile
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
            using var prof = await Http.SendAsync(req);
            var profJson = await prof.Content.ReadAsStringAsync();
            using var pdoc = JsonDocument.Parse(profJson);
            if (!pdoc.RootElement.TryGetProperty("id", out var pid))
                throw new Exception("该微软账号尚未购买 Minecraft Java 版，无法登录。");
            var uuid = FormatUuid(pid.GetString() ?? "");
            var name = pdoc.RootElement.GetProperty("name").GetString() ?? "";

            return new AccountItem
            {
                Type = "msa",
                Name = name,
                Uuid = uuid,
                AccessToken = mcToken,
                RefreshToken = refreshToken,
                MsaClientId = clientId,
                ExpiresAt = DateTime.UtcNow.AddSeconds(Math.Min(expiresIn, 86400))
            };
        }

        /// <summary>刷新微软账号 token（过期时调用）。</summary>
        public static async Task RefreshMicrosoftAsync(AccountItem acc)
        {
            if (string.IsNullOrEmpty(acc.RefreshToken)) throw new Exception("该账号缺少刷新令牌，请重新登录。");

            // 刷新令牌绑定签发它的 Client ID：优先用登录时记录的那个，
            // 老账号若记录了已废弃的 Prism ID，则忽略并要求重新登录。
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(acc.MsaClientId) && !IsRetiredClientId(acc.MsaClientId))
                candidates.Add(acc.MsaClientId);
            var current = MsaClientId;
            if (!string.IsNullOrWhiteSpace(current) && !candidates.Contains(current))
                candidates.Add(current);
            if (candidates.Count == 0)
                throw new Exception("该微软账号使用的是旧版 Prism Launcher 公共 ID，已不再支持自动刷新。请在账号页填写你自己的 Client ID 后重新登录微软账号。");

            var resp = default(HttpResponseMessage);
            var json = "";
            foreach (var cid in candidates)
            {
                resp = await Http.PostAsync(
                    "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
                    new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["client_id"] = cid,
                        ["grant_type"] = "refresh_token",
                        ["refresh_token"] = acc.RefreshToken,
                        ["scope"] = "XboxLive.signin offline_access"
                    }));
                json = await resp.Content.ReadAsStringAsync();
                if (!IsInvalidClient(json)) { acc.MsaClientId = cid; break; }
            }

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
                throw new Exception("刷新登录失败，请重新登录微软账号：" + err.GetString());
            var msaToken = doc.RootElement.GetProperty("access_token").GetString() ?? "";
            if (doc.RootElement.TryGetProperty("refresh_token", out var rt))
                acc.RefreshToken = rt.GetString() ?? acc.RefreshToken;
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 86400;
            var fresh = await FinishMicrosoftLoginAsync(msaToken, acc.RefreshToken, expiresIn, acc.MsaClientId);
            acc.AccessToken = fresh.AccessToken;
            acc.ExpiresAt = fresh.ExpiresAt;
            if (!string.IsNullOrEmpty(fresh.Name)) acc.Name = fresh.Name;
        }

        /// <summary>确保账号 token 可用（微软账号过期自动刷新）。</summary>
        public static async Task EnsureFreshAsync(AccountItem acc)
        {
            if (acc.Type == "msa" && DateTime.UtcNow.AddMinutes(5) >= acc.ExpiresAt)
                await RefreshMicrosoftAsync(acc);
        }

        // ================= 第三方（authlib-injector / Yggdrasil） =================

        /// <summary>常用第三方服务器预设。</summary>
        public static readonly (string Name, string Url)[] KnownServers =
        {
            ("LittleSkin（小骨皮肤站）", "https://littleskin.cn/api/yggdrasil")
        };

        public static async Task<AccountItem> LoginThirdPartyAsync(string serverUrl, string email, string password)
        {
            serverUrl = serverUrl.Trim().TrimEnd('/');
            if (!serverUrl.StartsWith("http")) throw new Exception("服务器地址需以 http(s):// 开头。");
            if (email.Trim().Length == 0 || password.Length == 0) throw new Exception("请输入邮箱和密码。");

            var resp = await Http.PostAsync(serverUrl + "/authserver/authenticate",
                new StringContent(JsonSerializer.Serialize(new
                {
                    // 注意：Yggdrasil 规范要求 agent.name 必须严格等于 "Minecraft"，
                    // 否则服务端（如 LittleSkin）会返回 400 IllegalArgumentException。
                    agent = new { name = "Minecraft", version = 1 },
                    username = email.Trim(),
                    password,
                    clientToken = "pcep-promax"
                }), Encoding.UTF8, "application/json"));
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
                throw new Exception("登录失败：" + err.GetString() +
                    (doc.RootElement.TryGetProperty("errorMessage", out var em) ? " · " + em.GetString() : ""));
            var token = doc.RootElement.GetProperty("accessToken").GetString() ?? "";
            if (!doc.RootElement.TryGetProperty("selectedProfile", out var prof))
                throw new Exception("该账号没有可用的游戏角色档案。");
            return new AccountItem
            {
                Type = "thirdparty",
                Name = prof.GetProperty("name").GetString() ?? "",
                // Yggdrasil 返回的 id 通常为 32 位无连字符，启动游戏需要标准连字符格式
                Uuid = FormatUuid(prof.GetProperty("id").GetString() ?? ""),
                AccessToken = token,
                AuthServer = serverUrl,
                ExpiresAt = DateTime.UtcNow.AddHours(24)
            };
        }

        // ================= 工具 =================

        private static async Task<JsonDocument> PostJsonAsync(string url, string body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            // Xbox Live / XSTS 端点要求同时带 Accept: application/json，否则会返回 400
            req.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

            using var resp = await Http.SendAsync(req);
            var json = await resp.Content.ReadAsStringAsync();

            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch { throw new Exception("服务响应异常（HTTP " + (int)resp.StatusCode + "）：" + json); }

            // XSTS 失败时会返回具名的 XErr 错误码，转换成用户可读的提示
            if (!resp.IsSuccessStatusCode)
            {
                var msg = DescribeXboxError(doc, (int)resp.StatusCode);
                doc.Dispose();
                throw new Exception(msg);
            }
            return doc;
        }

        /// <summary>把 Xbox/XSTS 的错误响应翻译成中文提示。</summary>
        private static string DescribeXboxError(JsonDocument doc, int status)
        {
            if (doc.RootElement.TryGetProperty("XErr", out var xe) && xe.TryGetInt64(out var code))
            {
                return code switch
                {
                    2148916227 => "该账号已被 Xbox Live 封禁，无法登录。",
                    2148916233 => "该微软账号尚未创建 Xbox 档案。请先访问 https://www.xbox.com 登录一次完成创建，再回来重试。",
                    2148916235 => "该账号所在国家/地区不支持 Xbox Live。",
                    2148916236 or 2148916237 => "该账号需要在 Xbox 页面完成成年人验证（韩国地区要求）。",
                    2148916238 => "这是未成年人账号，需要由成年人的 Microsoft 家庭组添加后才能登录。",
                    _ => $"Xbox 认证失败（错误码 {code}）。"
                };
            }
            if (doc.RootElement.TryGetProperty("Message", out var m) && !string.IsNullOrWhiteSpace(m.GetString()))
                return $"Xbox 认证失败（HTTP {status}）：{m.GetString()}";
            return $"Xbox 认证失败（HTTP {status}）。";
        }

        /// <summary>UUID 无连字符形式 → 标准连字符形式。</summary>
        private static string FormatUuid(string hex)
        {
            if (hex.Contains('-') || hex.Length != 32) return hex;
            return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
        }
    }
}

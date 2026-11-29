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

        // 内置公共客户端 ID（已获 Mojang 白名单，可完成 Minecraft 正版验证）。
        // 该 ID 对应的 Azure 应用注册名为 "Prism Launcher"，所以微软授权页会显示它。
        // 授权页显示名由微软服务器端的应用注册决定，本地代码无法改写。
        private const string DefaultMsaClientId = "c36a9fb6-4f2a-41ff-90bd-ae7cc92031eb";

        /// <summary>
        /// 当前使用的微软 Client ID：环境变量 PCL_MS_CLIENT_ID &gt; 设置页填写值 &gt; 内置公共 ID。
        /// </summary>
        private static string MsaClientId
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("PCL_MS_CLIENT_ID");
                if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
                var cfg = PceCeProMax.AppData.Settings.MsaClientId;
                return string.IsNullOrWhiteSpace(cfg) ? DefaultMsaClientId : cfg.Trim();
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
        }

        public static async Task<DeviceLogin> BeginMicrosoftLoginAsync()
        {
            var resp = await Http.PostAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = MsaClientId,
                    ["scope"] = "XboxLive.signin offline_access"
                }));
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("device_code", out var dc))
                throw new Exception("微软登录服务请求失败：" + json);
            return new DeviceLogin
            {
                UserCode = doc.RootElement.GetProperty("user_code").GetString() ?? "",
                VerifyUrl = doc.RootElement.TryGetProperty("verification_uri", out var vu) ? vu.GetString() ?? "" : "https://www.microsoft.com/link",
                DeviceCode = dc.GetString() ?? "",
                Interval = doc.RootElement.TryGetProperty("interval", out var iv) ? iv.GetInt32() : 5
            };
        }

        /// <summary>轮询一次设备码登录。返回 null 表示用户尚未完成授权。</summary>
        public static async Task<AccountItem?> PollMicrosoftLoginAsync(DeviceLogin login)
        {
            var resp = await Http.PostAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = MsaClientId,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = login.DeviceCode
                }));
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                var code = err.GetString();
                if (code == "authorization_pending" || code == "slow_down") return null;
                throw new Exception("微软登录失败：" + (doc.RootElement.TryGetProperty("error_description", out var ed) ? ed.GetString() : code));
            }

            var msaAccessToken = doc.RootElement.GetProperty("access_token").GetString() ?? "";
            var refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? "" : "";
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 86400;
            return await FinishMicrosoftLoginAsync(msaAccessToken, refreshToken, expiresIn);
        }

        /// <summary>MSA token → XBL → XSTS → Minecraft → Profile。</summary>
        private static async Task<AccountItem> FinishMicrosoftLoginAsync(string msaToken, string refreshToken, long expiresIn)
        {
            // 1. XBL
            var xblJson = await PostJsonAsync("https://user.auth.xboxlive.com/user/authenticate",
                $$"""{"Properties":{"AuthMethod":"RPS","SiteName":"user.auth.xboxlive.com","RpsTicket":"d={{msaToken}}"},"RelyingParty":"http://xboxlive.com","TokenType":"JWT"}""");
            var xblToken = xblJson.RootElement.GetProperty("Token").GetString() ?? "";

            // 2. XSTS
            var xstsJson = await PostJsonAsync("https://xsts.auth.xboxlive.com/authorize",
                $$"""{"Properties":{"SandboxId":"RETAIL","UserTokens":["{{xblToken}}"]},"RelyingParty":"http://xboxlive.com","TokenType":"JWT"}""");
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
                ExpiresAt = DateTime.UtcNow.AddSeconds(Math.Min(expiresIn, 86400))
            };
        }

        /// <summary>刷新微软账号 token（过期时调用）。</summary>
        public static async Task RefreshMicrosoftAsync(AccountItem acc)
        {
            if (string.IsNullOrEmpty(acc.RefreshToken)) throw new Exception("该账号缺少刷新令牌，请重新登录。");
            var resp = await Http.PostAsync(
                "https://login.microsoftonline.com/consumers/oauth2/v2.0/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = MsaClientId,
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = acc.RefreshToken,
                    ["scope"] = "XboxLive.signin offline_access"
                }));
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
                throw new Exception("刷新登录失败，请重新登录微软账号：" + err.GetString());
            var msaToken = doc.RootElement.GetProperty("access_token").GetString() ?? "";
            if (doc.RootElement.TryGetProperty("refresh_token", out var rt))
                acc.RefreshToken = rt.GetString() ?? acc.RefreshToken;
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 86400;
            var fresh = await FinishMicrosoftLoginAsync(msaToken, acc.RefreshToken, expiresIn);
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
                    agent = new { name = "MinecraftLauncher", version = 1 },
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
                Uuid = prof.GetProperty("id").GetString() ?? "",
                AccessToken = token,
                AuthServer = serverUrl,
                ExpiresAt = DateTime.UtcNow.AddHours(24)
            };
        }

        // ================= 工具 =================

        private static async Task<JsonDocument> PostJsonAsync(string url, string body)
        {
            var resp = await Http.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json"));
            var json = await resp.Content.ReadAsStringAsync();
            try { return JsonDocument.Parse(json); }
            catch { throw new Exception("服务响应异常：" + json); }
        }

        /// <summary>UUID 无连字符形式 → 标准连字符形式。</summary>
        private static string FormatUuid(string hex)
        {
            if (hex.Contains('-') || hex.Length != 32) return hex;
            return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
        }
    }
}

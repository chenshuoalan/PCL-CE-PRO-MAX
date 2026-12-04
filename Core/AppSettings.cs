using System.Text.Json;

namespace PceCeProMax.Core
{
    public sealed class AppSettings
    {
        public string JavaPath { get; set; } = "";
        public string UserName { get; set; } = "Steve";
        public int MaxMemoryMB { get; set; } = 4096;
        public bool UseMirror { get; set; } = true;
        /// <summary>CurseForge 官方 API Key（可选）。填写后可搜索全量 CurseForge 模组并读取前置依赖。</summary>
        public string CurseForgeApiKey { get; set; } = "";
        public string GameRoot { get; set; } = "";
        public int GameWidth { get; set; } = 0;      // 0 = 默认
        public int GameHeight { get; set; } = 0;
        public string CustomJvmArgs { get; set; } = "";
        public string PreLaunchCommand { get; set; } = "";
        public string PostLaunchCommand { get; set; } = "";
        public string AccentColor { get; set; } = "#5B67DB";
        public int LaunchCount { get; set; } = 0;
        public bool HideNotice { get; set; } = false;

        /// <summary>
        /// 微软正版登录使用的 Azure 应用 Client ID。留空则使用内置公共客户端 ID。
        /// 微软授权页面显示的应用名称由此 ID 对应的应用注册决定，不能通过本地代码修改。
        /// </summary>
        public string MsaClientId { get; set; } = "";

        /// <summary>上次选中的游戏版本（实例 ID），启动时恢复，避免每次都挑错版本。</summary>
        public string SelectedVersion { get; set; } = "";

        /// <summary>联机页显示的房主用户名，留空则自动生成。</summary>
        public string MultiplayerUserName { get; set; } = "";

        /// <summary>创建房间时是否自动启动服务端。</summary>
        public bool MultiplayerAutoStartServer { get; set; } = true;

        /// <summary>自定义背景文件路径（复制到 AppDir/backgrounds 后保存）。空 = 默认渐变背景。</summary>
        public string BackgroundPath { get; set; } = "";

        /// <summary>背景遮罩深度 0-100，越大越暗、文字越清晰。</summary>
        public int BackgroundDim { get; set; } = 48;

        /// <summary>已保存的账号（离线 / 微软正版 / 第三方）。</summary>
        public List<AccountItem> Accounts { get; set; } = new();

        /// <summary>当前使用的账号 ID（Uuid 或玩家名）。</summary>
        public string CurrentAccountId { get; set; } = "";

        /// <summary>获取当前账号；无保存账号时返回默认离线账号。</summary>
        public AccountItem GetCurrentAccount()
        {
            var acc = Accounts.FirstOrDefault(a => a.Id == CurrentAccountId);
            if (acc is not null) return acc;
            if (Accounts.Count > 0) return Accounts[0];
            return new AccountItem { Type = "offline", Name = string.IsNullOrWhiteSpace(UserName) ? "Steve" : UserName, Uuid = AuthService.OfflineUuid(UserName) };
        }

        /// <summary>应用数据目录：由启动器（自解压壳）通过环境变量传入 exe 所在目录；独立运行时为程序目录。</summary>
        public static string AppDir
        {
            get
            {
                var d = Environment.GetEnvironmentVariable("PCLCE_LAUNCHER_DIR");
                return !string.IsNullOrWhiteSpace(d) && Directory.Exists(d) ? d : AppContext.BaseDirectory;
            }
        }

        private static string ConfigPath => Path.Combine(AppDir, "config.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(ConfigPath));
                    if (s is not null) return s;
                }
            }
            catch { }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(GameRoot))
                    GameRoot = Path.Combine(AppDir, ".minecraft");
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}

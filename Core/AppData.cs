using PceCeProMax.Core;

namespace PceCeProMax
{
    /// <summary>全局共享：设置 / 启动核心 / 日志。</summary>
    public static class AppData
    {
        public static readonly AppSettings Settings = AppSettings.Load();

        private static LauncherCore? _core;

        public static LauncherCore Core => _core ??= new LauncherCore(Settings, Log);

        /// <summary>当前选中的游戏实例（版本 ID），会持久化到 config.json。</summary>
        public static string SelectedVersion
        {
            get => Settings.SelectedVersion;
            set => Settings.SelectedVersion = value ?? "";
        }

        /// <summary>启动页点击「登录」后置位：账号页加载后自动发起微软登录并打开浏览器。</summary>
        public static bool AutoStartMicrosoftLogin { get; set; }

        public static event Action<string>? LogAppended;

        private static readonly object _logLock = new();

        public static void Log(string s)
        {
            LogAppended?.Invoke(s);
            try
            {
                lock (_logLock)
                {
                    File.AppendAllText(
                        Path.Combine(AppContext.BaseDirectory, "launcher.log"),
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {s}{Environment.NewLine}");
                }
            }
            catch { }
        }

        public static MainWindow Win => (MainWindow)App.MainWindow!;
    }
}

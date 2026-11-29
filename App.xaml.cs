using Microsoft.UI.Xaml;
using System.IO;

namespace PceCeProMax
{
    public partial class App : Application
    {
        public static Window? MainWindow { get; private set; }

        public App()
        {
            InitializeComponent();

            // 全局异常日志：崩溃时写入 crash.log，便于定位
            this.UnhandledException += (s, e) =>
            {
                try
                {
                    File.AppendAllText(
                        Path.Combine(AppContext.BaseDirectory, "crash.log"),
                        $"\r\n==== {DateTime.Now:HH:mm:ss} XAML UnhandledException ====\r\n{e.Message}\r\n{e.Exception}\r\n");
                }
                catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    File.AppendAllText(
                        Path.Combine(AppContext.BaseDirectory, "crash.log"),
                        $"\r\n==== {DateTime.Now:HH:mm:ss} AppDomain Unhandled ====\r\n{e.ExceptionObject}\r\n");
                }
                catch { }
            };
        }

        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            if (MainWindow is null)
            {
                MainWindow = new MainWindow();
            }
            MainWindow.Activate();

            // 支持命令行直接打开指定页面：PceCeProMax.exe download / settings / tools / instances / instancesettings
            // 未打包应用需从命令行读取（LaunchActivatedEventArgs.Arguments 不含 CLI 参数）
            var page = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(page))
            {
                var mw = (MainWindow as MainWindow);
                var parts = page.Split(':');
                if (parts.Length == 2 && parts[0].Equals("download", StringComparison.OrdinalIgnoreCase))
                    mw?.SetDownloadCategory(parts[1]);   // download:模组 / download:光影包 等
                else
                    mw?.SelectNav(page.ToLowerInvariant());
            }
        }
    }
}

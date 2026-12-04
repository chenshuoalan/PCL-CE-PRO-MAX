using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed partial class LaunchPage : Page
    {
        private Process? _game;
        private CrashLogBuffer? _launchBuffer;
        private Action<string>? _launchLogHandler;
        private DateTime _launchStartedAt;

        public LaunchPage()
        {
            InitializeComponent();
            ScanVersions();
            UpdateProfileBar();
            if (AppData.Settings.HideNotice)
                NoticePanel.Visibility = Visibility.Collapsed;

            // 调试辅助：PCEP_AUTOLAUNCH=1 启动后自动点一次「启动游戏」，便于排查启动问题
            if (Environment.GetEnvironmentVariable("PCEP_AUTOLAUNCH") == "1")
                Loaded += async (_, _) =>
                {
                    try { await LaunchGameAsync(); }
                    catch (Exception ex) { Trace("ESCAPED: " + ex); }
                };
        }

        private void UpdateProfileBar()
        {
            var acc = AppData.Settings.GetCurrentAccount();
            TxtAccountName.Text = $"{acc.Name}（{acc.TypeLabel}）";
            bool hasAccount = acc.Type == "offline"
                ? !string.IsNullOrWhiteSpace(acc.Name) && acc.Name != "Steve"
                : true;
            BtnLogin.Content = hasAccount ? "切换账号" : "登录";
            if (hasAccount)
            {
                BarProfile.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Microsoft.UI.ColorHelper.FromArgb(255, 46, 140, 79));
                TxtProfile.Text = $"当前账号：{acc.Name}（{acc.TypeLabel}）";
            }
            LoadAvatar(acc);
        }

        private static readonly HttpClient AvatarHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

        /// <summary>
        /// 显示玩家头像：微软账号走 Mojang 会话服取皮肤，第三方账号走其 Yggdrasil 会话服；
        /// 皮肤是 64×64 图，头部在左上角 (8,8,8,8)，界面上用放大 8 倍 + 裁剪的方式显示。
        /// </summary>
        private void LoadAvatar(AccountItem acc)
        {
            var uuid = acc.Uuid;
            if (string.IsNullOrWhiteSpace(uuid)) return;
            var authServer = acc.AuthServer;

            _ = Task.Run(async () =>
            {
                try
                {
                    var skinUrl = await GetSkinUrlAsync(uuid, authServer);
                    if (skinUrl is null) return;
                    var bytes = await AvatarHttp.GetByteArrayAsync(skinUrl);
                    if (bytes.Length < 100) return;

                    // 从皮肤图里裁出头部并放大成 64×64，界面直接显示，无需布局裁剪
                    var headPng = SkinHead.CreateHeadPng(bytes);
                    if (headPng is null) return;

                    var path = Path.Combine(Path.GetTempPath(), "pcep_head_" + uuid + ".png");
                    await File.WriteAllBytesAsync(path, headPng);

                    DispatcherQueue.TryEnqueue(() =>
                    {
                        try
                        {
                            var bmp = new BitmapImage(new Uri(path));
                            bmp.ImageOpened += (_, _) =>
                            {
                                ImgAvatar.Visibility = Visibility.Visible;
                                IconProfile.Visibility = Visibility.Collapsed;
                            };
                            bmp.ImageFailed += (_, e) =>
                                AppData.Log("头像渲染失败：" + e.ErrorMessage);
                            ImgAvatar.Source = bmp;
                        }
                        catch (Exception ex) { AppData.Log("头像显示异常：" + ex.Message); }
                    });
                }
                catch (Exception ex)
                {
                    // 断网 / 未设置皮肤时不影响启动，保留默认人形图标
                    AppData.Log("头像加载失败（不影响启动）：" + ex.Message);
                }
            });
        }

        /// <summary>查询皮肤地址：微软账号用 sessionserver.mojang.com，第三方用其 Yggdrasil 会话接口。</summary>
        private static async Task<string?> GetSkinUrlAsync(string uuid, string? authServer)
        {
            var id = uuid.Replace("-", "");
            var api = string.IsNullOrWhiteSpace(authServer)
                ? "https://sessionserver.mojang.com/session/minecraft/profile/"
                : authServer.TrimEnd('/') + "/sessionserver/session/minecraft/profile/";

            var json = await AvatarHttp.GetStringAsync(api + id);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("properties", out var props)) return null;

            foreach (var p in props.EnumerateArray())
            {
                if (p.TryGetProperty("name", out var nm) && nm.GetString() != "textures") continue;
                if (!p.TryGetProperty("value", out var val)) continue;
                var b64 = val.GetString();
                if (string.IsNullOrEmpty(b64)) continue;
                using var t = JsonDocument.Parse(Convert.FromBase64String(b64));
                if (t.RootElement.TryGetProperty("textures", out var tex) &&
                    tex.TryGetProperty("SKIN", out var skin) &&
                    skin.TryGetProperty("url", out var su))
                {
                    var u = su.GetString();
                    return u?.Replace("http://", "https://");
                }
            }
            return null;
        }

        private List<string> _installed = new();

        private void ScanVersions()
        {
            _installed = AppData.Core.GetInstalledVersions();
            if (_installed.Count > 0)
            {
                var current = AppData.SelectedVersion;
                if (string.IsNullOrEmpty(current) || !_installed.Contains(current))
                {
                    // 之前按字母序取“最后一个”，会把 rd-132211 这种 2009 年的远古版本当成默认，
                    // 一启动就报错/闪退。改成优先选正式版号最大的版本，并持久化选择。
                    AppData.SelectedVersion = PickDefaultVersion(_installed);
                    AppData.Settings.Save();
                    AppData.Log("自动选择默认版本：" + AppData.SelectedVersion);
                }
                TxtVersionSub.Text = AppData.SelectedVersion;
            }
            else
            {
                TxtVersionSub.Text = "未安装任何版本";
            }
        }

        /// <summary>挑选默认版本：正式版号最大的优先（26.3 &gt; 1.21.4），远古/快照版本排最后。</summary>
        private static string PickDefaultVersion(List<string> versions)
        {
            static (int, int, int) Key(string id)
            {
                var m = System.Text.RegularExpressions.Regex.Match(id, @"^(\d+)(?:\.(\d+))?(?:\.(\d+))?$");
                if (!m.Success) return (0, 0, 0);
                return (int.Parse(m.Groups[1].Value),
                        m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0,
                        m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
            }
            return versions.OrderByDescending(Key)
                           .ThenByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                           .First();
        }

        private void BtnProfile_Click(object sender, RoutedEventArgs e)
            => AppData.Win.SelectNav("account");

        private void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            // 对齐官方 PCL CE：点「登录」直接进入微软设备码登录，并自动打开验证网页。
            AppData.AutoStartMicrosoftLogin = true;
            AppData.Win.SelectNav("account");
        }

        private void BtnBuy_Click(object sender, RoutedEventArgs e)
            => OpenUrl("https://www.minecraft.net/zh-hans/store/minecraft-java-edition");

        private void BtnWebsite_Click(object sender, RoutedEventArgs e)
            => OpenUrl("https://www.pclc.cc/");

        private static void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppData.Log($"无法打开链接 {url}：{ex.Message}");
            }
        }

        private void BtnInstances_Click(object sender, RoutedEventArgs e) => AppData.Win.SelectNav("instances");

        private void BtnInstanceSettings_Click(object sender, RoutedEventArgs e)
        {
            if (_installed.Count == 0) AppData.Log("请先下载一个游戏版本。");
            AppData.Win.SelectNav("instancesettings");
        }

        private async void BtnCloseNotice_Click(object sender, RoutedEventArgs e)
        {
            NoticePanel.Visibility = Visibility.Collapsed;
            AppData.Settings.HideNotice = true;
            AppData.Settings.Save();
        }

        private async void BtnLaunch_Click(object sender, RoutedEventArgs e) => await LaunchGameAsync();

        private static void Trace(string s)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "launch-trace.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} {s}{Environment.NewLine}");
            }
            catch { }
        }

        private async Task LaunchGameAsync()
        {
            Trace("enter");
            ScanVersions();
            if (_installed.Count == 0)
            {
                AppData.Log("尚未安装任何版本，请先到「下载」页下载游戏。");
                await ShowError("尚未安装任何版本，请先到「下载」页下载游戏。");
                return;
            }
            if (_game is not null && !_game.HasExited)
            {
                AppData.Log("游戏已在运行中（PID " + _game.Id + "），请勿重复启动。");
                return;
            }
            if (string.IsNullOrEmpty(AppData.Settings.UserName))
                AppData.Settings.UserName = "Steve";

            // 上一次启动的日志订阅还没释放时先清掉，避免重复挂接
            if (_launchLogHandler is not null)
            {
                AppData.LogAppended -= _launchLogHandler;
                _launchLogHandler = null;
            }

            var version = string.IsNullOrEmpty(AppData.SelectedVersion) ? "（未选择版本）" : AppData.SelectedVersion;
            var acc = AppData.Settings.GetCurrentAccount();
            var memMb = AppData.Settings.MaxMemoryMB;
            try
            {
                var inst = AppData.Core.LoadInstanceSettings(AppData.SelectedVersion);
                if (inst.MaxMemoryMB > 0) memMb = inst.MaxMemoryMB;
            }
            catch { }
            var javaLabel = string.IsNullOrWhiteSpace(AppData.Settings.JavaPath)
                ? "自动选择"
                : Path.GetFileName(AppData.Settings.JavaPath);

            AppData.Win.ShowLaunchOverlay(version, $"{acc.Name}（{acc.TypeLabel}）", memMb + " MB", javaLabel);
            AppData.Win.SetLaunchStatus("正在检查游戏文件…");
            Trace("overlay shown");

            _launchStartedAt = DateTime.Now;
            _launchBuffer = new CrashLogBuffer(5000);
            _launchLogHandler = s =>
            {
                _launchBuffer?.Add(s);
                AppData.Win.AppendLaunchLog(s);
            };
            AppData.LogAppended += _launchLogHandler;

            BtnLaunch.IsEnabled = false;
            Ring.IsActive = true;
            try
            {
                AppData.Log("开始启动：" + version);
                _game = await AppData.Core.LaunchAsync(AppData.SelectedVersion, AppData.Log);
                Trace("LaunchAsync returned pid=" + (_game?.Id.ToString() ?? "null"));

                AppData.Win.SetLaunchStatus("等待游戏窗口出现…", 100);
                AppData.Win.SetLaunchTitle("已启动游戏");
                Trace("status set 100");
                _ = AppData.Win.HideLaunchOverlayAfterAsync(TimeSpan.FromSeconds(4));
                // 不关闭启动器：游戏窗口出现后把启动器最小化到任务栏，进程继续运行
                AppData.Win.MinimizeLauncherAfterGameStart(_game);
                if (_game is not null) _ = MonitorGameExitAsync(_game);
                Trace("monitor started");
            }
            catch (Exception ex)
            {
                Trace("catch: " + ex.GetType().Name + " " + ex.Message);
                if (_launchLogHandler is not null)
                {
                    AppData.LogAppended -= _launchLogHandler;
                    _launchLogHandler = null;
                }
                _launchBuffer = null;
                AppData.Win.SetLaunchStatus("启动失败：" + ex.Message);
                await Task.Delay(1200);
                AppData.Win.HideLaunchOverlay();
                AppData.Log("× 启动失败：" + ex.Message);
                await ShowError(ex.Message);
            }
            finally
            {
                BtnLaunch.IsEnabled = true;
                Ring.IsActive = false;
            }
        }

        /// <summary>等待游戏退出；异常退出时调用崩溃分析并弹窗。</summary>
        private async Task MonitorGameExitAsync(Process game)
        {
            try { await game.WaitForExitAsync(); }
            catch { }
            Trace("game exited");

            try
            {
                int exitCode = 0;
                try { exitCode = game.ExitCode; } catch { }
                var analysis = CrashAnalyzer.Analyze(_launchBuffer?.Text, AppData.Core.Root, exitCode, _launchStartedAt);
                CrashAnalyzer.WriteReport(analysis);
                AppData.Log($"[崩溃分析] 退出码 {exitCode} → {analysis.Title}");
                Trace("analyzed: " + analysis.Title + " isCrash=" + analysis.IsCrash);

                if (!analysis.IsCrash)
                {
                    AppData.Log("游戏正常退出。");
                    return;
                }

                DispatcherQueue.TryEnqueue(async () =>
                {
                    Trace("dialog enqueue");
                    try { await ShowCrashDialogAsync(analysis); }
                    catch (Exception ex) { Trace("DIALOG ESCAPED: " + ex); }
                });
            }
            finally
            {
                if (_launchLogHandler is not null)
                {
                    AppData.LogAppended -= _launchLogHandler;
                    _launchLogHandler = null;
                }
                _launchBuffer = null;
            }
        }

        /// <summary>展示崩溃分析结果：原因 + 建议 + 日志片段。</summary>
        private async Task ShowCrashDialogAsync(CrashAnalysis a)
        {
            AppData.Win.HideLaunchOverlay();
            Trace("dlg: enter");
            try
            {
                var panel = new StackPanel { Spacing = 9 };
                panel.Children.Add(new TextBlock
                {
                    Text = a.Summary,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 230, 233, 245))
                });
                Trace("dlg: summary");

                panel.Children.Add(new TextBlock
                {
                    Text = "可能原因",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13.5,
                    Margin = new Thickness(0, 8, 0, 0),
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 209, 160))
                });
                foreach (var c in a.Causes) panel.Children.Add(Bullet(c));

                panel.Children.Add(new TextBlock
                {
                    Text = "建议这样处理",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13.5,
                    Margin = new Thickness(0, 8, 0, 0),
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 143, 170, 255))
                });
                foreach (var s in a.Suggestions) panel.Children.Add(Bullet(s));

                panel.Children.Add(new TextBlock
                {
                    Text = "日志片段（完整日志可在「工具」页查看）",
                    FontSize = 12,
                    Margin = new Thickness(0, 10, 0, 0),
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 138, 144, 168))
                });
                panel.Children.Add(new TextBox
                {
                    Text = a.Excerpt,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11.5,
                    Height = 165,
                    Margin = new Thickness(0, 2, 0, 0),
                    // 深色面板里如果不显式指定，TextBox 会用浅色主题的黑色前景，
                    // 看起来就像"日志片段是空的"。
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 229, 244)),
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 18, 22, 34)),
                    BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 58, 65, 92))
                });

                var dialog = new ContentDialog
                {
                    Title = "游戏崩溃分析 · " + a.Title,
                    Content = new ScrollViewer
                    {
                        Content = panel,
                        MaxHeight = 520,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                    },
                    PrimaryButtonText = "打开完整日志",
                    CloseButtonText = "知道了",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot
                };
                Trace("dlg: built, xamlroot=" + (XamlRoot is null ? "null" : "ok"));
                var res = await dialog.ShowAsync();
                Trace("dlg: shown result=" + res);
                if (res == ContentDialogResult.Primary)
                {
                    var logPath = Path.Combine(AppContext.BaseDirectory, "launcher.log");
                    Process.Start(new ProcessStartInfo("notepad.exe", "\"" + logPath + "\"")
                    {
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                AppData.Log("[崩溃分析] 弹窗失败：" + ex.Message);
            }
        }

        private static TextBlock Bullet(string text) => new()
        {
            Text = "• " + text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Margin = new Thickness(10, 0, 0, 0),
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 221, 227, 245))
        };

        /// <summary>启动失败时弹窗告知，而不是只写日志（用户看不到日志会以为点了没反应）。</summary>
        private async Task ShowError(string message)
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "启动失败",
                    Content = message + "\n\n详细信息可在「工具」页的启动日志中查看。",
                    PrimaryButtonText = "查看日志",
                    CloseButtonText = "知道了",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    AppData.Win.SelectNav("tools");
            }
            catch { }
        }
    }
}

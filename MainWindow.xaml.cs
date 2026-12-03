using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PceCeProMax.Core;
using PceCeProMax.Pages;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PceCeProMax
{
    public sealed partial class MainWindow : Window
    {
        public static new MainWindow? Current;
        private string _lastMain = "launch";
        private bool _bgLoopHooked;

        [DllImport("user32.dll")]
        private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        public MainWindow()
        {
            InitializeComponent();
            Current = this;
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarBg);
            // 合理的初始窗口大小与最小尺寸（构造期尝试一次，首次激活用 Win32 再兜底一次）
            try
            {
                AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 780));
                AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "PceCeProMax.ico"));
            }
            catch { }
            bool resized = false;
            Activated += (s, e) =>
            {
                if (resized) return;
                resized = true;
                try
                {
                    var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                    uint dpi = GetDpiForWindow(hwnd);
                    if (dpi == 0) dpi = 96;
                    MoveWindow(hwnd, 80, 40, 1280 * (int)dpi / 96, 780 * (int)dpi / 96, true);
                }
                catch { }
            };
            ApplyAccent(AppData.Settings.AccentColor);
            ApplyBackground();

            // 启动时异步拉取远程开关（失败一律宽容放行），完成后若要求强制更新则弹窗提示
            RemoteConfig.EnsureFetched(s =>
            {
                if (!RemoteConfig.NeedsForceUpdate) return;
                RootFrame.DispatcherQueue.TryEnqueue(async () =>
                {
                    try
                    {
                        var msg = string.IsNullOrWhiteSpace(s.ForcedMessage)
                            ? $"当前版本 v{RemoteConfig.AppVersion} 已不再受支持，请更新到新版本后继续使用。"
                            : s.ForcedMessage;
                        var d = new ContentDialog
                        {
                            Title = "需要更新启动器",
                            Content = msg,
                            PrimaryButtonText = "前往下载",
                            CloseButtonText = "稍后",
                            XamlRoot = RootFrame.XamlRoot
                        };
                        if (await d.ShowAsync() == ContentDialogResult.Primary)
                        {
                            var url = string.IsNullOrWhiteSpace(s.UpdateUrl)
                                ? "https://github.com/chenshuoalan/PCL-CE-PRO-MAX/releases/latest" : s.UpdateUrl;
                            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                        }
                    }
                    catch (Exception ex) { AppData.Log("[远程开关] 强制更新弹窗异常：" + ex.Message); }
                });
            });
            RootFrame.NavigationFailed += (s, e) =>
                AppData.Log($"[导航失败] {e.SourcePageType?.Name}：{e.Exception}");
            SelectNav("launch");

            // 调试辅助：PCEP_AUTOMSLOGIN=1 启动时直接进入账号页并自动发起微软登录（验证用）
            if (Environment.GetEnvironmentVariable("PCEP_AUTOMSLOGIN") == "1")
            {
                AppData.AutoStartMicrosoftLogin = true;
                SelectNav("account");
            }

            // 调试辅助：PCEP_PINGTEST=host:port 用 Minecraft 协议测试连通性，结果写进日志
            var pingTest = Environment.GetEnvironmentVariable("PCEP_PINGTEST");
            if (!string.IsNullOrEmpty(pingTest))
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        var pieces = pingTest.Split(':');
                        var port = int.Parse(pieces[1]);
                        var r = Core.ConnectivityService.Ping(pieces[0], port);
                        AppData.Log($"[联机自测] {pingTest} => ok={r.Ok} version={r.Version} players={r.Online}/{r.Max} motd={r.Motd} error={r.Error}");
                    }
                    catch (Exception ex) { AppData.Log("[联机自测] 失败：" + ex.Message); }
                });
            }

            // 调试辅助：设置 PCEP_AUTONAV=download 可模拟"从启动页停留数秒后点下载"的真实路径
            var auto = Environment.GetEnvironmentVariable("PCEP_AUTONAV");
            if (!string.IsNullOrEmpty(auto))
            {
                var t = RootFrame.DispatcherQueue.CreateTimer();
                t.Interval = TimeSpan.FromSeconds(2);
                t.Tick += (s, e) =>
                {
                    t.Stop();
                    if (auto == "mods")
                    {
                        SelectNav("download");
                        (RootFrame.Content as Pages.DownloadPage)?.SwitchToCategory("模组");
                    }
                    else if (auto == "detail")
                    {
                        SelectNav("resourcedetail", new Core.RowItem
                        {
                            Title = "Fabric API",
                            Sub = "Fabric 生态的核心 API 模组",
                            Payload = "P7dR8mSH",
                            ItemType = "mod",
                            Tag = "模组"
                        });
                    }
                    else SelectNav(auto.ToLowerInvariant());
                };
                t.Start();
            }
        }

        private void BtnNav_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string tag)
                SelectNav(tag);
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
            => SelectNav(_lastMain);

        public void SelectNav(string tag, object? parameter = null)
        {
            bool sub = tag is "instances" or "instancesettings" or "account" or "resourcedetail";
            if (!sub) _lastMain = tag;

            NavPanel.Visibility = sub ? Visibility.Collapsed : Visibility.Visible;
            BackHeader.Visibility = sub ? Visibility.Visible : Visibility.Collapsed;
            LogoPanel.Visibility = sub ? Visibility.Collapsed : Visibility.Visible;
            TxtPageTitle.Text = tag switch
            {
                "instances" => "实例选择",
                "instancesettings" => "实例设置",
                "multiplayer" => "联机大厅",
                "account" => "账号设置",
                "resourcedetail" => "资源预览",
                _ => ""
            };

            try
            {
                switch (tag)
                {
                    case "download": RootFrame.Navigate(typeof(DownloadPage)); break;
                    case "settings": RootFrame.Navigate(typeof(SettingsPage)); break;
                    case "tools": RootFrame.Navigate(typeof(ToolsPage)); break;
                    case "instances": RootFrame.Navigate(typeof(InstanceSelectPage)); break;
                    case "instancesettings": RootFrame.Navigate(typeof(InstanceSettingsPage)); break;
                    case "multiplayer": RootFrame.Navigate(typeof(MultiplayerPage)); break;
                    case "account": RootFrame.Navigate(typeof(AccountPage)); break;
                    case "resourcedetail": RootFrame.Navigate(typeof(ResourceDetailPage), parameter); break;
                    default: RootFrame.Navigate(typeof(LaunchPage)); break;
                }
            }
            catch (Exception ex)
            {
                // 页面 XAML 解析失败时不能让主窗口直接崩掉，至少留下可查的日志
                AppData.Log($"[导航] 打开 {tag} 失败：{ex}");
            }

            if (!sub)
            {
                var active = tag switch
                {
                    "download" => BtnDownload,
                    "multiplayer" => BtnMultiplayer,
                    "settings" => BtnSettings,
                    "tools" => BtnTools,
                    _ => BtnLaunch
                };
                foreach (var b in new[] { BtnLaunch, BtnDownload, BtnMultiplayer, BtnSettings, BtnTools })
                    PaintNav(b, Windows.UI.Color.FromArgb(0, 255, 255, 255), Windows.UI.Color.FromArgb(255, 255, 255, 255));
                PaintNav(active, Windows.UI.Color.FromArgb(255, 255, 255, 255), Windows.UI.Color.FromArgb(255, 27, 32, 51));
            }
        }

        /// <summary>
        /// 同时设置按钮与内容（FontIcon / TextBlock）的前景色。
        /// 只改 Button.Foreground 时，子元素在某些视觉状态下会回落到主题默认色，
        /// 出现「白胶囊 + 白字」看不见文字的情况。
        /// </summary>
        private static void PaintNav(Button b, Windows.UI.Color bg, Windows.UI.Color fg)
        {
            b.Background = new SolidColorBrush(bg);
            b.Foreground = new SolidColorBrush(fg);
            if (b.Content is not StackPanel sp) return;
            foreach (var child in sp.Children)
            {
                switch (child)
                {
                    case FontIcon fi:
                        fi.Foreground = new SolidColorBrush(fg);
                        break;
                    case TextBlock tb:
                        tb.Foreground = new SolidColorBrush(fg);
                        break;
                }
            }
        }

        /// <summary>跳转到下载页并切换到指定分类（供实例设置「修改」等入口使用）。</summary>
        public void SetDownloadCategory(string tag)
        {
            SelectNav("download");
            if (RootFrame.Content is DownloadPage dp) dp.SwitchToCategory(tag);
        }

        /// <summary>个性化：切换主题色（标题栏与主按钮）。</summary>
        public void ApplyAccent(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return;
            try
            {
                var c = ConvertStringToColor(hex);
                // 自定义背景启用时标题栏半透明，让背景铺满整个窗口
                var bg = AppData.Settings.BackgroundPath;
                if (!string.IsNullOrWhiteSpace(bg) && File.Exists(bg)) c.A = 0xCC;
                TitleBarBg.Background = new SolidColorBrush(c);
                App.Current.Resources["PclAccent"] = new SolidColorBrush(c);
                App.Current.Resources["PclAccentColor"] = c;
            }
            catch { }
        }

        /// <summary>
        /// 应用自定义背景：图片直接显示，视频循环静音播放；遮罩深度让前景文字保持可读。
        /// 设置页改完后会立即再调用一次，无需重启。
        /// </summary>
        public void ApplyBackground()
        {
            try
            {
                var s = AppData.Settings;
                var path = s.BackgroundPath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    BgLayer.Visibility = Visibility.Collapsed;
                    BgPicture.Source = null;
                    BgVideo.Source = null;
                    BgVideo.Visibility = Visibility.Collapsed;
                    ApplyAccent(AppData.Settings.AccentColor);
                    return;
                }

                BgLayer.Visibility = Visibility.Visible;
                var dim = Math.Clamp(s.BackgroundDim, 0, 100) / 100.0;
                BgVeil.Background = new SolidColorBrush(
                    Windows.UI.Color.FromArgb((byte)(dim * 255), 0x08, 0x0A, 0x16));

                var ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext is ".mp4" or ".m4v" or ".webm" or ".mov" or ".avi" or ".mkv")
                {
                    BgPicture.Source = null;
                    BgVideo.Visibility = Visibility.Visible;
                    BgVideo.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path));
                    if (BgVideo.MediaPlayer is not null)
                    {
                        var player = BgVideo.MediaPlayer;
                        player.IsMuted = true;
                        if (!_bgLoopHooked)
                        {
                            _bgLoopHooked = true;
                            player.MediaEnded += (_, _) =>
                            {
                                try
                                {
                                    player.PlaybackSession.Position = TimeSpan.Zero;
                                    player.Play();
                                }
                                catch { }
                            };
                        }
                        player.Play();
                    }
                }
                else
                {
                    BgVideo.Source = null;
                    BgVideo.Visibility = Visibility.Collapsed;
                    BgPicture.Source = new BitmapImage(new Uri(path));
                }
                ApplyAccent(AppData.Settings.AccentColor);
                AppData.Log("[背景] 已应用：" + path);
            }
            catch (Exception ex)
            {
                BgLayer.Visibility = Visibility.Collapsed;
                AppData.Log("[背景] 应用失败：" + ex.Message);
            }
        }

        private static Windows.UI.Color ConvertStringToColor(string hex)
        {
            hex = hex.TrimStart('#');
            if (hex.Length == 6) hex = "FF" + hex;
            return Microsoft.UI.ColorHelper.FromArgb(
                Convert.ToByte(hex.Substring(0, 2), 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16),
                Convert.ToByte(hex.Substring(6, 2), 16));
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Dispatching;
using PceCeProMax.Core;
using PceCeProMax.Pages;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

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

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        // UI 线程的 DispatcherQueue 在构造期缓存：java 输出回调来自线程池，
        // 从后台线程读 RootFrame.DispatcherQueue 这种 DependencyObject 属性会触发
        // RPC_E_WRONG_THREAD，在 WinUI 里表现为 0xC000027B（stowed exception）直接闪退。
        private DispatcherQueue? _uiQueue;
        private DispatcherQueue UiQueue => _uiQueue ??= DispatcherQueue.GetForCurrentThread();

        private DispatcherQueueTimer? _launchTypeTimer;
        private DispatcherQueueTimer? _launchElapsedTimer;
        private readonly Queue<char> _launchTypeQueue = new();
        private readonly StringBuilder _launchTyped = new();
        private bool _launchCursorOn = true;
        private DateTime _launchShownAt;
        private int _launchTickCount;

        public MainWindow()
        {
            InitializeComponent();
            Current = this;
            _uiQueue = DispatcherQueue.GetForCurrentThread();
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
                                ? "https://github.com/chenshuoalan/PCL2-PRO-MAX/releases/latest" : s.UpdateUrl;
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

        // ================= 启动动画（PCL 风格稿纸打字机） =================

        public void ShowLaunchOverlay(string version, string account, string memory, string java)
        {
            try
            {
                _launchTypeQueue.Clear();
                _launchTyped.Clear();
                _launchTickCount = 0;
                _launchCursorOn = true;
                _launchShownAt = DateTime.Now;

                TxtLaunchTyping.Text = "";
                TxtLaunchTitle.Text = "正在启动游戏";
                TxtLaunchVersion.Text = version;
                TxtLaunchAccount.Text = account;
                TxtLaunchMemory.Text = memory;
                TxtLaunchJava.Text = java;
                TxtLaunchLogin.Text = GuessLoginLabel(account);
                TxtLaunchElapsed.Text = "00:00";
                TxtLaunchCount.Text = $"第 {AppData.Settings.LaunchCount + 1} 次";
                TxtLaunchSub.Text = "准备启动…";
                TxtLaunchStatus.Text = "正在检查游戏文件…";
                LaunchProgress.IsIndeterminate = true;
                LaunchLogPanel.Visibility = Visibility.Collapsed;
                BtnToggleLog.Content = "显示启动日志";
                LaunchOverlay.Visibility = Visibility.Visible;

                var dq = UiQueue;
                _launchTypeTimer ??= dq.CreateTimer();
                _launchTypeTimer.Interval = TimeSpan.FromMilliseconds(28);
                _launchTypeTimer.Tick -= LaunchTypeTimer_Tick;
                _launchTypeTimer.Tick += LaunchTypeTimer_Tick;
                _launchTypeTimer.Start();

                _launchElapsedTimer ??= dq.CreateTimer();
                _launchElapsedTimer.Interval = TimeSpan.FromSeconds(1);
                _launchElapsedTimer.Tick -= LaunchElapsedTimer_Tick;
                _launchElapsedTimer.Tick += LaunchElapsedTimer_Tick;
                _launchElapsedTimer.Start();
            }
            catch (Exception ex)
            {
                AppData.Log("[启动动画] 显示失败：" + ex.Message);
            }
        }

        /// <summary>把「A（离线）」这种账号串翻译成 PCL 风格的登录方式文案。</summary>
        private static string GuessLoginLabel(string account)
        {
            var a = account ?? "";
            if (a.Contains("微软")) return "微软账号登录";
            if (a.Contains("第三方")) return "第三方登录";
            if (a.Contains("离线")) return "离线登录";
            return "离线登录";
        }

        /// <summary>切换启动页主标题：启动中 → 已启动游戏。</summary>
        public void SetLaunchTitle(string text)
        {
            var dq = _uiQueue;
            if (dq is null) return;
            void Apply() { try { TxtLaunchTitle.Text = text; } catch { } }
            if (dq.HasThreadAccess) Apply();
            else dq.TryEnqueue(Apply);
        }

        /// <summary>展开 / 收起右侧的启动日志（对应 PCL 的「调试模式」）。</summary>
        private void BtnToggleLog_Click(object sender, RoutedEventArgs e)
        {
            bool show = LaunchLogPanel.Visibility != Visibility.Visible;
            LaunchLogPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnToggleLog.Content = show ? "隐藏启动日志" : "显示启动日志";
            if (show)
            {
                try { LaunchTextScroll.ChangeView(null, LaunchTextScroll.ScrollableHeight, null, true); }
                catch { }
            }
        }

        /// <summary>向启动动画追加一行日志（可从后台线程调用）。</summary>
        public void AppendLaunchLog(string line)
        {
            var dq = _uiQueue;
            if (dq is null) return;
            if (dq.HasThreadAccess) AppendLaunchLogCore(line);
            else dq.TryEnqueue(() => AppendLaunchLogCore(line));
        }

        private void AppendLaunchLogCore(string line)
        {
            if (LaunchOverlay.Visibility != Visibility.Visible) return;
            foreach (var ch in (line ?? "") + "\n") _launchTypeQueue.Enqueue(ch);
            while (_launchTypeQueue.Count > 12000) _launchTypeQueue.Dequeue();
        }

        private void LaunchTypeTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            var budget = 3;
            while (budget-- > 0 && _launchTypeQueue.Count > 0)
                _launchTyped.Append(_launchTypeQueue.Dequeue());
            if (_launchTyped.Length > 6000)
                _launchTyped.Remove(0, _launchTyped.Length - 4500);

            _launchTickCount++;
            if (_launchTickCount % 18 == 0) _launchCursorOn = !_launchCursorOn;
            TxtLaunchTyping.Text = _launchTyped.ToString() + (_launchCursorOn ? "▌" : " ");
            try { LaunchTextScroll.ChangeView(null, LaunchTextScroll.ScrollableHeight, null, true); }
            catch { }
        }

        private void LaunchElapsedTimer_Tick(DispatcherQueueTimer sender, object args)
        {
            var span = DateTime.Now - _launchShownAt;
            TxtLaunchElapsed.Text = span.TotalHours >= 1
                ? $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes:00}:{span.Seconds:00}";
        }

        public void SetLaunchStatus(string text, double? progress = null)
        {
            var dq = _uiQueue;
            if (dq is null) return;

            void Apply()
            {
                TxtLaunchStatus.Text = text;
                TxtLaunchSub.Text = text;
                if (progress.HasValue)
                {
                    LaunchProgress.IsIndeterminate = false;
                    LaunchProgress.Value = Math.Clamp(progress.Value, 0, 100);
                }
            }

            if (dq.HasThreadAccess) Apply();
            else dq.TryEnqueue(Apply);
        }

        public void HideLaunchOverlay()
        {
            try
            {
                _launchTypeTimer?.Stop();
                _launchElapsedTimer?.Stop();
                _launchTypeQueue.Clear();
                LaunchLogPanel.Visibility = Visibility.Collapsed;
                BtnToggleLog.Content = "显示启动日志";
                LaunchOverlay.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        public async Task HideLaunchOverlayAfterAsync(TimeSpan delay)
        {
            await Task.Delay(delay);
            HideLaunchOverlay();
        }

        /// <summary>游戏启动后最小化启动器，但保持进程运行，绝不关闭主窗口。</summary>
        public async void MinimizeLauncherAfterGameStart(Process? game = null)
        {
            await Task.Delay(2500);

            // 只有确认游戏仍在运行才最小化。游戏已经退出（例如秒崩）时保持窗口可见，
            // 否则接下来的崩溃分析弹窗会被一起藏到任务栏，用户只会觉得"点了没反应"。
            bool running;
            try { running = game is not null && !game.HasExited; }
            catch { running = false; }
            if (!running)
            {
                AppData.Log("[启动] 游戏已退出，跳过最小化，保持窗口可见以便查看分析结果。");
                return;
            }

            try
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                ShowWindow(hwnd, 6); // SW_MINIMIZE
                AppData.Log("[启动] 游戏已启动，启动器已最小化到任务栏并保持运行。");
            }
            catch (Exception ex)
            {
                AppData.Log("[启动] 最小化启动器失败（不影响游戏）：" + ex.Message);
            }
        }

        private void BtnLaunchOverlayClose_Click(object sender, RoutedEventArgs e)
        {
            HideLaunchOverlay();
            AppData.Log("[启动] 启动动画已收起，启动流程继续在后台进行。");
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

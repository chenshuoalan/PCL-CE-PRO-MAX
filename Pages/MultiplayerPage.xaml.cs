using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed partial class MultiplayerPage : Page
    {
        private Process? _game;
        private DispatcherTimer? _serverTimer;

        public MultiplayerPage()
        {
            InitializeComponent();
            Loaded += (_, _) =>
            {
                LanServerService.SetLogSink(line => TxtServerLog.Text += line);
                _serverTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _serverTimer.Tick += (_, _) => UpdateServerStatus();
                _serverTimer.Start();
                UpdateServerStatus();
                _ = LoadServerVersionsAsync();

                // 调试：PCEP_AUTOSERVER=1 自动开服，用于端到端验证（正常用户不会设置）
                if (Environment.GetEnvironmentVariable("PCEP_AUTOSERVER") == "1")
                {
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    t.Tick += (_, _) => { t.Stop(); BtnStartServer_Click(this, new RoutedEventArgs()); };
                    t.Start();
                }
            };
            Unloaded += (_, _) =>
            {
                _serverTimer?.Stop();
                _serverTimer = null;
            };
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var root = AppData.Core.Root;
            TxtLocalIp.Text = "本机局域网地址：" + MultiplayerService.LocalIPv4();
            TxtHostPort.Text = MultiplayerService.GetGamePort(root).ToString();
            RefreshList();
            UpdateServerStatus();
        }

        private async Task LoadServerVersionsAsync()
        {
            var installed = AppData.Core.GetInstalledVersions()
                .Where(v => !v.Contains("forge", StringComparison.OrdinalIgnoreCase)
                         && !v.Contains("fabric", StringComparison.OrdinalIgnoreCase))
                .ToList();
            // 正式版优先，其次按版本号降序；预览版/snapshot 排最后
            installed = installed
                .OrderBy(v => v.Contains("pre", StringComparison.OrdinalIgnoreCase)
                           || v.Contains("snapshot", StringComparison.OrdinalIgnoreCase)
                           || v.Contains("rc", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var items = new List<ComboBoxItem>();
            foreach (var v in installed)
                items.Add(new ComboBoxItem { Content = v + "（已安装）", Tag = v });

            try
            {
                var remote = await AppData.Core.GetRemoteVersionsAsync();
                foreach (var v in remote.Where(v => v.Type == "release").Take(12))
                    if (!installed.Contains(v.Id, StringComparer.OrdinalIgnoreCase))
                        items.Add(new ComboBoxItem { Content = v.Id, Tag = v.Id });
            }
            catch { }

            CmbServerVersion.ItemsSource = items;
            if (items.Count > 0)
            {
                CmbServerVersion.SelectedIndex = 0;
                CmbServerVersion.PlaceholderText = "";
            }
            else CmbServerVersion.PlaceholderText = "未找到版本，请先在下载页安装";
        }

        private void UpdateServerStatus()
        {
            var running = LanServerService.IsRunning;
            BtnStartServer.IsEnabled = !running;
            BtnStopServer.IsEnabled = running;
            ServerBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            if (!running)
            {
                ServerBadgeText.Text = "";
                TxtServerStatus.Text = "未启动";
                return;
            }
            var ready = LanServerService.IsReady;
            ServerBadgeText.Text = ready ? "运行中 · 已就绪" : "启动中…";
            var port = LanServerService.RunningPort;
            var addr = MultiplayerService.LocalIPv4() + ":" + port;
            TxtServerStatus.Text = $"服务端 {LanServerService.RunningVersion} · PID {FindServerPid()} · 局域网地址 {addr}" +
                (ready ? "（好友在多人游戏中添加此地址即可加入）" : "（首次启动需 1-3 分钟生成世界，请等待日志出现 Done）");
            TxtServerPort.Text = port.ToString();
        }

        private static int FindServerPid()
        {
            try
            {
                var procs = Process.GetProcessesByName("java");
                foreach (var p in procs) { var pid = p.Id; p.Dispose(); if (pid > 0) return pid; }
            }
            catch { }
            return 0;
        }

        private async void BtnStartServer_Click(object sender, RoutedEventArgs e)
        {
            var item = CmbServerVersion.SelectedItem as ComboBoxItem;
            var version = item?.Tag as string ?? "";
            if (string.IsNullOrWhiteSpace(version))
            {
                Show("请先选择服务端版本。", InfoBarSeverity.Warning);
                return;
            }
            if (!int.TryParse(TxtServerPort.Text.Trim(), out var port) || port is < 1 or > 65535)
            {
                Show("端口无效，请输入 1-65535 之间的数字。", InfoBarSeverity.Warning);
                return;
            }
            if (!int.TryParse(TxtServerMemory.Text.Trim(), out var mem) || mem < 512)
            {
                Show("内存请填写不小于 512 的数字。", InfoBarSeverity.Warning);
                return;
            }

            BtnStartServer.IsEnabled = false;
            try
            {
                var status = await LanServerService.StartAsync(AppData.Core.Root, version, port, mem,
                    ChkAllowOffline.IsChecked == true, line => TxtServerLog.Text += line);
                UpdateServerStatus();
                Show($"服务端已启动（PID {status.Pid}），等待日志出现 Done 后即可让好友加入 {status.Address}。",
                    InfoBarSeverity.Success);

                // 开服后自动把房间码填好，方便一键复制
                var name = string.IsNullOrWhiteSpace(TxtHostName.Text) ? "PCL CE 局域网服务器" : TxtHostName.Text.Trim();
                TxtRoomCode.Text = MultiplayerService.BuildRoomCode(MultiplayerService.LocalIPv4(), port, name);
                BtnCopyCode.IsEnabled = true;
                MultiplayerService.AddOrUpdateServer(AppData.Core.Root,
                    new LanServer { Name = name, Ip = MultiplayerService.LocalIPv4() + ":" + port });
                RefreshList();
            }
            catch (Exception ex) { Show("开服失败：" + ex.Message, InfoBarSeverity.Error); }
            finally { UpdateServerStatus(); }
        }

        private async void BtnStopServer_Click(object sender, RoutedEventArgs e)
        {
            BtnStopServer.IsEnabled = false;
            try
            {
                await LanServerService.StopAsync();
                UpdateServerStatus();
                Show("服务器已停止。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show("停止失败：" + ex.Message, InfoBarSeverity.Error); }
            finally { UpdateServerStatus(); }
        }

        private void BtnOpenServerFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var version = (CmbServerVersion.SelectedItem as ComboBoxItem)?.Tag as string ?? "当前版本";
                var dir = LanServerService.ServerDir(AppData.Core.Root, version);
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
            catch (Exception ex) { Show("打开目录失败：" + ex.Message, InfoBarSeverity.Warning); }
        }

        private void Show(string message, InfoBarSeverity severity)
        {
            StatusInfo.Title = message;
            StatusInfo.Severity = severity;
            StatusInfo.IsOpen = true;
            AppData.Log("[联机] " + message);
        }

        private void RefreshList()
        {
            try { ServerList.ItemsSource = MultiplayerService.ReadServers(AppData.Core.Root); }
            catch (Exception ex) { Show("读取服务器列表失败：" + ex.Message, InfoBarSeverity.Error); }
        }

        private void BtnCreateRoom_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!int.TryParse(TxtHostPort.Text.Trim(), out var port) || port is < 1 or > 65535)
                {
                    Show("端口无效，请输入 1-65535 之间的数字。", InfoBarSeverity.Warning);
                    return;
                }
                var name = string.IsNullOrWhiteSpace(TxtHostName.Text) ? "PCL CE 联机房间" : TxtHostName.Text.Trim();
                var ip = MultiplayerService.LocalIPv4();
                TxtRoomCode.Text = MultiplayerService.BuildRoomCode(ip, port, name);
                BtnCopyCode.IsEnabled = true;
                Show($"房间码已生成（{ip}:{port}），发给好友即可加入。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show("生成房间码失败：" + ex.Message, InfoBarSeverity.Error); }
        }

        private void BtnCopyCode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(TxtRoomCode.Text)) return;
                SetClipboardText(TxtRoomCode.Text);
                Show("房间码已复制到剪贴板。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show("复制失败：" + ex.Message, InfoBarSeverity.Warning); }
        }

        private void BtnJoinRoom_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var room = MultiplayerService.ParseRoomCode(TxtJoinCode.Text);
                var address = room.Ip + ":" + room.Port;
                MultiplayerService.AddOrUpdateServer(AppData.Core.Root,
                    new LanServer { Name = string.IsNullOrWhiteSpace(room.Name) ? "联机房间" : room.Name, Ip = address });
                RefreshList();
                TxtJoinStatus.Text = "已添加：" + room.Name + "（" + address + "）";
                Show("已加入房间，启动游戏后可在多人游戏列表中找到它。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show(ex.Message, InfoBarSeverity.Warning); }
        }

        private void BtnRefreshList_Click(object sender, RoutedEventArgs e) => RefreshList();

        private void BtnRemoveServer_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var ip = (sender as Button)?.Tag as string ?? "";
                if (string.IsNullOrWhiteSpace(ip)) return;
                if (MultiplayerService.RemoveServer(AppData.Core.Root, ip))
                {
                    RefreshList();
                    Show("已移除服务器：" + ip, InfoBarSeverity.Success);
                }
            }
            catch (Exception ex) { Show("移除失败：" + ex.Message, InfoBarSeverity.Error); }
        }

        private async void BtnLaunchGame_Click(object sender, RoutedEventArgs e)
        {
            if (_game is not null && !_game.HasExited)
            {
                Show("游戏已在运行中（PID " + _game.Id + "）。", InfoBarSeverity.Informational);
                return;
            }
            var version = AppData.SelectedVersion;
            if (string.IsNullOrWhiteSpace(version))
                version = AppData.Core.GetInstalledVersions().FirstOrDefault() ?? "";
            if (string.IsNullOrWhiteSpace(version))
            {
                Show("尚未安装游戏版本，请先到「下载」页下载。", InfoBarSeverity.Warning);
                return;
            }

            BtnLaunchGame.IsEnabled = false;
            try
            {
                _game = await AppData.Core.LaunchAsync(version, AppData.Log);
                Show("游戏已启动，进入多人游戏列表即可看到已添加的房间。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show("启动失败：" + ex.Message, InfoBarSeverity.Error); }
            finally { BtnLaunchGame.IsEnabled = true; }
        }

        // WinUI 3 桌面项目没有 UWP Clipboard.SetText，直接用 Win32 剪贴板。
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool OpenClipboard(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool EmptyClipboard();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr hMem);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        private static void SetClipboardText(string text)
        {
            const uint CF_UNICODETEXT = 13, GMEM_MOVEABLE = 0x0002;
            if (!OpenClipboard(IntPtr.Zero)) throw new Exception("无法打开剪贴板。");
            try
            {
                if (!EmptyClipboard()) throw new Exception("无法清空剪贴板。");
                var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)((text.Length + 1) * 2));
                if (h == IntPtr.Zero) throw new Exception("无法分配剪贴板内存。");
                var p = GlobalLock(h);
                if (p == IntPtr.Zero) { GlobalFree(h); throw new Exception("无法锁定剪贴板内存。"); }
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
                    Marshal.WriteInt16(p, text.Length * 2, 0);
                }
                finally { GlobalUnlock(h); }
                if (SetClipboardData(CF_UNICODETEXT, h) == IntPtr.Zero)
                {
                    GlobalFree(h);
                    throw new Exception("无法写入剪贴板。");
                }
            }
            finally { CloseClipboard(); }
        }
    }
}

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    /// <summary>
    /// 联机页：左侧是本机连接状态与快捷操作，右侧是房间列表与联机设置，
    /// 交互参考 PCL2 的联机频道（建立连接 / 创建房间 / 连接码）。
    /// </summary>
    public sealed partial class MultiplayerPage : Page
    {
        private DispatcherTimer? _serverTimer;
        private string _myCode = "";
        private Task<bool>? _serverStartTask;

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

        public MultiplayerPage()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            LanServerService.SetLogSink(AppendLog);

            LoadPeer();
            TxtRoomUser.Text = string.IsNullOrWhiteSpace(AppData.Settings.MultiplayerUserName)
                ? AutoUserName()
                : AppData.Settings.MultiplayerUserName;
            ChkAutoStartServer.IsChecked = AppData.Settings.MultiplayerAutoStartServer;

            _serverTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _serverTimer.Tick += (_, _) => UpdateServerStatus();
            _serverTimer.Start();

            UpdateServerStatus();
            _ = LoadServerVersionsAsync();
            _ = DetectNetworkAsync();

            // 调试：PCEP_AUTOSERVER=1 自动开服，用于端到端验证（正常用户不会设置）
            if (Environment.GetEnvironmentVariable("PCEP_AUTOSERVER") == "1")
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                t.Tick += (_, _) => { t.Stop(); BtnStartServer_Click(this, new RoutedEventArgs()); };
                t.Start();
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _serverTimer?.Stop();
            _serverTimer = null;
            AppData.Settings.MultiplayerUserName = TxtRoomUser.Text.Trim();
            AppData.Settings.Save();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var root = AppData.Core.Root;
            TxtServerPort.Text = MultiplayerService.GetGamePort(root).ToString();
            RefreshList();
            UpdateServerStatus();
        }

        // ------------------------------------------------------------ 本机连接

        private void LoadPeer()
        {
            var acc = AppData.Settings.GetCurrentAccount();
            TxtPeerName.Text = string.IsNullOrWhiteSpace(acc.Name) ? "未连接" : acc.Name;

            var ip = MultiplayerService.LocalIPv4();
            var online = !ip.StartsWith("127.", StringComparison.Ordinal);
            TxtLocalIp.Text = online
                ? "本机地址：" + ip
                : "本机地址：" + ip + "（未接入局域网）";
            TxtNetGrade.Text = online ? "网络环境评级：A · 局域网可用" : "网络环境评级：C · 未联网";
            DotPeer.Background = new SolidColorBrush(online
                ? Windows.UI.Color.FromArgb(255, 0x5E, 0xC8, 0x8B)
                : Windows.UI.Color.FromArgb(255, 0x4A, 0x51, 0x70));

            LoadAvatar(acc);
        }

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
                    var bytes = await Http.GetByteArrayAsync(skinUrl);
                    if (bytes.Length < 100) return;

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
                                BrushPeerHead.ImageSource = bmp;
                                BrdPeerHead.Visibility = Visibility.Visible;
                                IconPeer.Visibility = Visibility.Collapsed;
                            };
                            bmp.ImageFailed += (_, ex) => AppData.Log("联机页头像渲染失败：" + ex.ErrorMessage);
                        }
                        catch (Exception ex) { AppData.Log("联机页头像显示异常：" + ex.Message); }
                    });
                }
                catch (Exception ex)
                {
                    // 断网 / 未设置皮肤时保留默认方块图标
                    AppData.Log("联机页头像加载失败（不影响联机）：" + ex.Message);
                }
            });
        }

        private static async Task<string?> GetSkinUrlAsync(string uuid, string? authServer)
        {
            var id = uuid.Replace("-", "");
            var api = string.IsNullOrWhiteSpace(authServer)
                ? "https://sessionserver.mojang.com/session/minecraft/profile/"
                : authServer.TrimEnd('/') + "/sessionserver/session/minecraft/profile/";

            var json = await Http.GetStringAsync(api + id);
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
                    return su.GetString()?.Replace("http://", "https://");
            }
            return null;
        }

        // ------------------------------------------------------------ 服务端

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
            var starting = _serverStartTask is not null || LanServerService.IsStarting;
            // 下载 jar / 启动 Java 期间按钮必须保持禁用：状态定时器每秒都会跑到这里，
            // 之前无条件写 !running 会把按钮重新启用，导致重复点击抢同一个临时文件。
            BtnStartServer.IsEnabled = !running && !starting;
            BtnStopServer.IsEnabled = running;
            ServerBadge.Visibility = running || starting ? Visibility.Visible : Visibility.Collapsed;
            if (starting) ServerBadgeText.Text = "启动中…";

            if (!running)
            {
                if (starting)
                {
                    TxtServerStatus.Text = "正在启动服务端（下载 jar / 等待 Java 就绪）…";
                    return;
                }
                ServerBadgeText.Text = "";
                TxtServerStatus.Text = "未启动";
                if (string.IsNullOrEmpty(_myCode)) TxtMyCode.Text = "尚未创建房间";
                return;
            }

            var ready = LanServerService.IsReady;
            ServerBadgeText.Text = ready ? "运行中 · 已就绪" : "启动中…";
            var port = LanServerService.RunningPort;
            var addr = MultiplayerService.LocalIPv4() + ":" + port;
            TxtServerStatus.Text = $"版本 {LanServerService.RunningVersion} · 端口 {port}\n{addr}" +
                (ready ? "\n好友添加此地址即可加入。" : "\n首次启动需 1-3 分钟生成世界，等待日志出现 Done。");
            TxtServerPort.Text = port.ToString();

            // 服务端跑起来但还没有码（例如从设置里直接启动），补一个
            if (string.IsNullOrEmpty(_myCode)) SetMyCode(port);
        }

        private void SetMyCode(int port)
        {
            var name = string.IsNullOrWhiteSpace(TxtRoomUser.Text) ? "PCL2 Pro Max 联机房间" : TxtRoomUser.Text.Trim();
            _myCode = MultiplayerService.BuildRoomCode(MultiplayerService.LocalIPv4(), port, name);
            TxtMyCode.Text = _myCode;
        }

        private Task<bool> EnsureServerAsync()
        {
            if (LanServerService.IsRunning) return Task.FromResult(true);
            if (_serverStartTask is not null) return _serverStartTask;

            // 启动按钮 / 创建房间 / 开启公网房间 / 自动开服 共用同一次启动，
            // 重复点击直接等待已有任务，不再并发触发第二次 jar 下载。
            var task = EnsureServerCoreAsync();
            _serverStartTask = task;
            _ = task.ContinueWith(_ =>
            {
                _serverStartTask = null;
                UpdateServerStatus();
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return task;
        }

        private async Task<bool> EnsureServerCoreAsync()
        {
            try
            {
                var item = CmbServerVersion.SelectedItem as ComboBoxItem;
                var version = item?.Tag as string ?? "";
                if (string.IsNullOrWhiteSpace(version))
                {
                    Show("请先在「联机设置」里选择服务端版本。", InfoBarSeverity.Warning);
                    return false;
                }
                if (!int.TryParse(TxtServerPort.Text.Trim(), out var port) || port is < 1 or > 65535)
                {
                    Show("端口无效，请输入 1-65535 之间的数字。", InfoBarSeverity.Warning);
                    return false;
                }
                if (!int.TryParse(TxtServerMemory.Text.Trim(), out var mem) || mem < 512)
                {
                    Show("内存请填写不小于 512 的数字。", InfoBarSeverity.Warning);
                    return false;
                }

                var status = await LanServerService.StartAsync(AppData.Core.Root, version, port, mem,
                    ChkAllowOffline.IsChecked == true, AppendLog);
                Show($"服务端已启动（PID {status.Pid}），等待日志出现 Done 后好友即可加入 {status.Address}。",
                    InfoBarSeverity.Success);
                return true;
            }
            catch (Exception ex)
            {
                Show("开服失败：" + ex.Message, InfoBarSeverity.Error);
                return false;
            }
            finally { UpdateServerStatus(); }
        }

        private void AppendLog(string line)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                TxtServerLog.Text += line;
                if (TxtServerLog.Text.Length > 24000)
                    TxtServerLog.Text = TxtServerLog.Text[^20000..];
            });
        }

        // ------------------------------------------------------------ 房间操作

        private async void BtnCreateRoom_Click(object sender, RoutedEventArgs e)
        {
            var nameBox = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(TxtRoomUser.Text) ? "PCL2 Pro Max 联机房间" : TxtRoomUser.Text.Trim(),
                PlaceholderText = "房间名称",
            };
            var portBox = new TextBox { Text = TxtServerPort.Text.Trim(), PlaceholderText = "25565" };

            var panel = new StackPanel { Spacing = 10, Width = 320 };
            panel.Children.Add(new TextBlock { Text = "房间名称", FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x8A, 0x90, 0xA8)) });
            panel.Children.Add(nameBox);
            panel.Children.Add(new TextBlock { Text = "端口", FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x8A, 0x90, 0xA8)) });
            panel.Children.Add(portBox);

            var dlg = new ContentDialog
            {
                Title = "创建房间",
                Content = panel,
                PrimaryButtonText = "创建",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            if (!int.TryParse(portBox.Text.Trim(), out var port) || port is < 1 or > 65535)
            {
                Show("端口无效，请输入 1-65535 之间的数字。", InfoBarSeverity.Warning);
                return;
            }
            TxtServerPort.Text = port.ToString();

            var name = string.IsNullOrWhiteSpace(nameBox.Text) ? "PCL2 Pro Max 联机房间" : nameBox.Text.Trim();

            if (!LanServerService.IsRunning)
            {
                if (ChkAutoStartServer.IsChecked != true)
                {
                    // 不开服也能先拿到码，等真正开服后再用
                    SetMyCode(port);
                    Show("已生成连接码。服务端启动后好友才能连进来。", InfoBarSeverity.Informational);
                    return;
                }
                TxtServerPort.Text = port.ToString();
                if (!await EnsureServerAsync()) return;
            }

            SetMyCode(LanServerService.IsRunning ? LanServerService.RunningPort : port);
            MultiplayerService.AddOrUpdateServer(AppData.Core.Root,
                new LanServer { Name = name, Ip = MultiplayerService.LocalIPv4() + ":" + (LanServerService.IsRunning ? LanServerService.RunningPort : port) });
            RefreshList();
            Show("房间已创建。把连接码发给好友，对方点「建立连接」粘贴即可加入。", InfoBarSeverity.Success);
        }

        private async void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            var box = new TextBox
            {
                PlaceholderText = "PCLCE1-… 或 192.168.1.10:25565",
                AcceptsReturn = false,
                TextWrapping = TextWrapping.Wrap
            };
            var panel = new StackPanel { Spacing = 10, Width = 340 };
            panel.Children.Add(new TextBlock
            {
                Text = "粘贴好友给你的连接码，或直接填 IP:端口。",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x8A, 0x90, 0xA8))
            });
            panel.Children.Add(box);

            var dlg = new ContentDialog
            {
                Title = "建立连接",
                Content = panel,
                PrimaryButtonText = "连接",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };
            dlg.Opened += (_, _) => box.Focus(FocusState.Programmatic);
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            if (string.IsNullOrWhiteSpace(box.Text))
            {
                Show("连接码不能为空。", InfoBarSeverity.Warning);
                return;
            }

            try
            {
                var room = MultiplayerService.ParseRoomCode(box.Text);
                var address = room.Ip + ":" + room.Port;
                var displayName = string.IsNullOrWhiteSpace(room.Name) ? "联机房间" : room.Name;

                if (room.IsTunnel)
                {
                    Show("正在建立公网连接（首次会自动下载组件，约 53 MB）…", InfoBarSeverity.Informational);
                    var localPort = GetFreePort();
                    await TunnelService.StartClientAsync(room.Ip, localPort, AppendLog);
                    address = "127.0.0.1:" + localPort;
                    displayName = displayName + "（公网）";

                    var ping = await Task.Run(() => ConnectivityService.Ping("127.0.0.1", localPort, 12000));
                    if (!ping.Ok)
                    {
                        Show("代理已启动，但暂时没收到服务端响应：" + ping.Error + "。请确认房主那边已开启公网房间。",
                            InfoBarSeverity.Warning);
                    }
                    else
                    {
                        Show($"√ 已连通：{ping.Version} · {ping.Online}/{ping.Max} 人 · {ping.Motd}", InfoBarSeverity.Success);
                    }
                }

                MultiplayerService.AddOrUpdateServer(AppData.Core.Root,
                    new LanServer { Name = displayName, Ip = address });
                RefreshList();

                TxtPeerName.Text = displayName;
                TxtNetGrade.Text = "已加入：" + address + (room.IsTunnel ? "（经公网转发）" : "");
                DotPeer.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x5E, 0xC8, 0x8B));

                if (!room.IsTunnel)
                    Show("已加入房间，启动游戏后可在多人游戏列表中找到它。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show(ex.Message, InfoBarSeverity.Warning); }
        }

        private void BtnCopyCode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var code = string.IsNullOrWhiteSpace(_myCode) ? TxtMyCode.Text : _myCode;
                if (string.IsNullOrWhiteSpace(code) || code == "尚未创建房间")
                {
                    Show("还没有连接码，请先点「创建房间」。", InfoBarSeverity.Warning);
                    return;
                }
                SetClipboardText(code);
                Show("连接码已复制到剪贴板，发给好友即可。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show("复制失败：" + ex.Message, InfoBarSeverity.Warning); }
        }

        // ------------------------------------------------------------ 真实连通性 / 公网

        private async Task DetectNetworkAsync()
        {
            var pub = await ConnectivityService.PublicIPv4Async();
            var cgnat = string.IsNullOrEmpty(pub) || ConnectivityService.IsPrivateOrCgnat(pub);
            DispatcherQueue.TryEnqueue(() =>
            {
                TxtNetStatus.Text = cgnat
                    ? "当前是大内网 / 无公网 IP，局域网好友直连即可；异地朋友请用「开启公网房间」。"
                    : $"检测到公网 IP：{pub}。同 WiFi 可直连；异地朋友建议用「开启公网房间」。";
            });
        }

        private async void BtnPublicRoom_Click(object sender, RoutedEventArgs e)
        {
            BtnPublicRoom.IsEnabled = false;
            try
            {
                if (!LanServerService.IsRunning && !await EnsureServerAsync()) return;

                var port = LanServerService.RunningPort;
                for (var i = 0; i < 120 && !LanServerService.IsReady; i++)
                {
                    if (i == 0) Show("正在生成世界，请等日志出现 Done…", InfoBarSeverity.Informational);
                    await Task.Delay(1000);
                }
                if (!LanServerService.IsReady)
                {
                    Show("服务端还没就绪，请查看服务端日志。", InfoBarSeverity.Warning);
                    return;
                }

                var name = string.IsNullOrWhiteSpace(TxtRoomUser.Text) ? "PCL2 Pro Max 联机房间" : TxtRoomUser.Text.Trim();
                var host = await TunnelService.StartHostAsync(port, AppendLog);
                _myCode = MultiplayerService.BuildTunnelCode(host, port, name);
                TxtMyCode.Text = _myCode;

                MultiplayerService.AddOrUpdateServer(AppData.Core.Root,
                    new LanServer { Name = name + "（本机）", Ip = "127.0.0.1:" + port });
                RefreshList();

                TxtNetStatus.Text = "公网房间已开启：" + host + "\n把连接码发给好友，对方点「建立连接」粘贴即可（首次会自动下载组件）。";
                Show("公网房间已开启，连接码已生成。异地好友也能直接加入。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show("开启公网房间失败：" + ex.Message, InfoBarSeverity.Error); }
            finally { BtnPublicRoom.IsEnabled = true; }
        }

        private async void BtnTestConnection_Click(object sender, RoutedEventArgs e)
        {
            BtnTestConnection.IsEnabled = false;
            try
            {
                var port = LanServerService.IsRunning
                    ? LanServerService.RunningPort
                    : (int.TryParse(TxtServerPort.Text.Trim(), out var p) ? p : 25565);
                var host = TunnelService.IsHostRunning ? "127.0.0.1" : MultiplayerService.LocalIPv4();
                Show("正在用 Minecraft 协议测试 " + host + ":" + port + " …", InfoBarSeverity.Informational);

                var result = await Task.Run(() => ConnectivityService.Ping(host, port));
                if (result.Ok)
                {
                    var listening = FirewallService.IsPortListening(port);
                    var rule = FirewallService.HasRule(port);
                    var hint = listening && rule ? "端口监听与防火墙规则均正常。"
                        : listening ? "端口在监听，但防火墙可能未放行（点「放行防火墙」）。"
                        : "端口未监听，请确认服务端已启动。";
                    Show($"√ 可以连上：{result.Version} · {result.Online}/{result.Max} 人 · {result.Motd}。{hint}",
                        InfoBarSeverity.Success);
                }
                else Show("× 连不上：" + result.Error, InfoBarSeverity.Warning);
            }
            catch (Exception ex) { Show("测试失败：" + ex.Message, InfoBarSeverity.Error); }
            finally { BtnTestConnection.IsEnabled = true; }
        }

        private async void BtnFirewall_Click(object sender, RoutedEventArgs e)
        {
            BtnFirewall.IsEnabled = false;
            try
            {
                var port = LanServerService.IsRunning
                    ? LanServerService.RunningPort
                    : (int.TryParse(TxtServerPort.Text.Trim(), out var p) ? p : 25565);
                if (FirewallService.HasRule(port))
                {
                    Show("端口 " + port + " 已放行，无需重复操作。", InfoBarSeverity.Informational);
                    return;
                }
                Show("正在放行防火墙（可能会弹出管理员授权窗口）…", InfoBarSeverity.Informational);
                var r = await FirewallService.AllowAsync(port);
                Show(r.ok ? "√ " + r.message : "× " + r.message, r.ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            }
            catch (Exception ex) { Show("放行失败：" + ex.Message, InfoBarSeverity.Error); }
            finally { BtnFirewall.IsEnabled = true; }
        }

        private static int GetFreePort()
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, 0);
                l.Start();
                var port = ((IPEndPoint)l.LocalEndpoint).Port;
                l.Stop();
                return port;
            }
            catch { return 25565; }
        }

        // ------------------------------------------------------------ 用户名

        private static string AutoUserName()
        {
            var acc = AppData.Settings.GetCurrentAccount();
            var baseName = string.IsNullOrWhiteSpace(acc.Name) ? "Player" : acc.Name;
            return baseName + Random.Shared.Next(10, 100);
        }

        private void BtnGenUser_Click(object sender, RoutedEventArgs e)
        {
            TxtRoomUser.Text = AutoUserName();
            AppData.Settings.MultiplayerUserName = TxtRoomUser.Text;
            AppData.Settings.Save();
        }

        private void TxtRoomUser_TextChanged(object sender, TextChangedEventArgs e)
        {
            AppData.Settings.MultiplayerUserName = TxtRoomUser.Text.Trim();
        }

        private void ChkAutoStartServer_Click(object sender, RoutedEventArgs e)
        {
            AppData.Settings.MultiplayerAutoStartServer = ChkAutoStartServer.IsChecked == true;
            AppData.Settings.Save();
        }

        // ------------------------------------------------------------ 服务端按钮

        private async void BtnStartServer_Click(object sender, RoutedEventArgs e)
        {
            if (await EnsureServerAsync()) RefreshList();
        }

        private async void BtnStopServer_Click(object sender, RoutedEventArgs e)
        {
            BtnStopServer.IsEnabled = false;
            try
            {
                await LanServerService.StopAsync();
                TunnelService.StopHost();
                _myCode = "";
                TxtMyCode.Text = "尚未创建房间";
                UpdateServerStatus();
                Show("服务器与公网隧道已停止。", InfoBarSeverity.Success);
            }
            catch (Exception ex) { Show("停止失败：" + ex.Message, InfoBarSeverity.Error); }
            finally { UpdateServerStatus(); }
        }

        private void BtnOpenServerFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var version = (CmbServerVersion.SelectedItem as ComboBoxItem)?.Tag as string;
                if (string.IsNullOrWhiteSpace(version))
                    version = string.IsNullOrWhiteSpace(LanServerService.RunningVersion) ? "当前版本" : LanServerService.RunningVersion;
                var dir = LanServerService.ServerDir(AppData.Core.Root, version);
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
            catch (Exception ex) { Show("打开目录失败：" + ex.Message, InfoBarSeverity.Warning); }
        }

        // ------------------------------------------------------------ 列表

        private void Show(string message, InfoBarSeverity severity)
        {
            StatusInfo.Title = message;
            StatusInfo.Severity = severity;
            StatusInfo.IsOpen = true;
            AppData.Log("[联机] " + message);
        }

        private void RefreshList()
        {
            try
            {
                var list = MultiplayerService.ReadServers(AppData.Core.Root);
                ServerList.ItemsSource = list;
                TxtEmptyRooms.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { Show("读取房间列表失败：" + ex.Message, InfoBarSeverity.Error); }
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
                    Show("已移除：" + ip, InfoBarSeverity.Success);
                }
            }
            catch (Exception ex) { Show("移除失败：" + ex.Message, InfoBarSeverity.Error); }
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

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed class AccountRow
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Id { get; set; } = "";
    }

    public sealed partial class AccountPage : Page
    {
        private AuthService.DeviceLogin? _msLogin;
        private DispatcherTimer? _msTimer;
        private bool _msBusy;
        private MicrosoftLoginWindow? _loginWindow;

        public AccountPage()
        {
            InitializeComponent();
            // 第三方服务器预设
            var servers = new List<object>();
            foreach (var (name, url) in AuthService.KnownServers)
                servers.Add(new ComboBoxItem { Content = name, Tag = url });
            servers.Add(new ComboBoxItem { Content = "自定义服务器（在下方输入地址）", Tag = "" });
            CmbServer.ItemsSource = servers;
            TxtServerUrl.Text = AuthService.KnownServers.Length > 0 ? AuthService.KnownServers[0].Url : "";
            TxtMsaClientId.Text = AppData.Settings.MsaClientId;
            Reload();

            // 从启动页「登录」入口进来时，自动发起微软登录并打开验证浏览器。
            if (AppData.AutoStartMicrosoftLogin)
            {
                AppData.AutoStartMicrosoftLogin = false;
                Loaded += (_, _) => _ = StartMicrosoftLoginAsync();
            }
        }

        private void Reload()
        {
            var accounts = AppData.Settings.Accounts;
            TxtListHeader.Text = $"已保存的账号 ({accounts.Count})";
            ListAccounts.ItemsSource = accounts.Select(a => new AccountRow
            {
                Name = a.Name,
                Type = a.TypeLabel,
                Id = a.Id
            }).ToList();

            var cur = AppData.Settings.GetCurrentAccount();
            TxtCurName.Text = cur.Name.Length > 0 ? cur.Name : "—";
            TxtCurType.Text = cur.TypeLabel;
            TxtCurUuid.Text = "UUID：" + (string.IsNullOrEmpty(cur.Uuid) ? "—" : cur.Uuid);
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e) => AppData.Win.SelectNav("launch");

        private async void BtnSaveMsaClientId_Click(object sender, RoutedEventArgs e)
        {
            var id = TxtMsaClientId.Text.Trim();
            if (id.Length == 0)
            {
                Hint("× 请填写你自己的 Azure 应用 Client ID；启动器不再使用 Prism Launcher 等第三方公共 ID。");
                return;
            }
            if (!Guid.TryParse(id, out _))
            {
                Hint("× Client ID 格式不正确，应为 xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx。");
                return;
            }

            // 保存前先向微软申请一次设备码，确认这个应用真的能用，避免存下无效 ID 导致登录全废
            var (ok, message) = await AuthService.CheckClientIdAsync(id);
            if (!ok)
            {
                Hint("× 未保存：" + message);
                return;
            }

            AppData.Settings.MsaClientId = id;
            AppData.Settings.Save();
            Hint("√ 已保存并验证通过，下次登录时微软授权页将显示该应用注册的名称。");
        }

        private void Hint(string s) => TxtHint.Text = s;

        private void SaveSettings()
        {
            AppData.Settings.Save();
            Reload();
        }

        // ================= 账号列表操作 =================

        private void BtnUseAccount_Click(object sender, RoutedEventArgs e)
        {
            if (ListAccounts.SelectedItem is not AccountRow row) { Hint("请先选中一个账号。"); return; }
            AppData.Settings.CurrentAccountId = row.Id;
            SaveSettings();
            Hint("√ 已切换到账号：" + row.Name + "（" + row.Type + "）");
            AppData.Log("切换账号：" + row.Name + "（" + row.Type + "）");
        }

        private async void BtnDeleteAccount_Click(object sender, RoutedEventArgs e)
        {
            if (ListAccounts.SelectedItem is not AccountRow row) { Hint("请先选中一个账号。"); return; }
            var dialog = new ContentDialog
            {
                Title = "删除账号？",
                Content = "将从启动器中移除账号 " + row.Name + "（" + row.Type + "）。微软账号的登录信息也会一并清除。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            AppData.Settings.Accounts.RemoveAll(a => a.Id == row.Id);
            if (AppData.Settings.CurrentAccountId == row.Id) AppData.Settings.CurrentAccountId = "";
            SaveSettings();
            Hint("√ 已删除账号：" + row.Name);
        }

        // ================= 微软正版 =================

        private async void BtnMsStart_Click(object sender, RoutedEventArgs e)
            => await StartMicrosoftLoginAsync();

        /// <summary>发起微软设备码登录，自动打开验证网页并开始轮询授权结果。</summary>
        private async Task StartMicrosoftLoginAsync()
        {
            if (_msBusy || _msTimer is not null) return; // 已在登录中
            if (!AuthService.IsMicrosoftLoginConfigured)
            {
                await ShowClientIdGuideAsync();
                return;
            }
            _msBusy = true;
            BtnMsStart.IsEnabled = false;
            RingMs.IsActive = true;
            TxtMsHint.Text = "";
            try
            {
                _msLogin = await AuthService.BeginMicrosoftLoginAsync();
                MsCodePanel.Visibility = Visibility.Visible;
                TxtMsCode.Text = _msLogin.UserCode;
                if (!string.IsNullOrEmpty(_msLogin.Notice))
                {
                    TxtMsHint.Text = _msLogin.Notice;
                    AppData.Log(_msLogin.Notice);
                }
                Hint($"已打开内嵌登录窗口，请输入代码 {_msLogin.UserCode}；登录后本窗口会自动关闭。");
                AppData.Log("微软正版登录：已打开内嵌 WebView2 登录窗口，等待授权…");

                StopMsTimer();
                _msTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(_msLogin.Interval, 3)) };
                _msTimer.Tick += async (_, _) => await PollMsAsync();
                _msTimer.Start();

                // 内嵌小窗口登录（WebView2）；失败时回退到系统浏览器
                try
                {
                    _loginWindow = new MicrosoftLoginWindow(_msLogin);
                    _loginWindow.Cancelled += () => { StopMsTimer(); BtnMsStart.IsEnabled = true; RingMs.IsActive = false; _msBusy = false; };
                    _loginWindow.Activate();
                }
                catch (Exception ex)
                {
                    AppData.Log("内嵌登录窗口创建失败，回退到浏览器：" + ex.Message);
                    OpenBrowser(_msLogin.VerifyUrl);
                }
            }
            catch (Exception ex)
            {
                TxtMsHint.Text = "× " + ex.Message;
                BtnMsStart.IsEnabled = true;
                RingMs.IsActive = false;
                _msBusy = false;
            }
        }

        private async Task ShowClientIdGuideAsync()
        {
            try
            {
                var d = new ContentDialog
                {
                    Title = "先配置微软登录应用",
                    Content = "启动器不再内置 Prism Launcher 的公共 Client ID。\n\n" +
                              "请使用你自己的 Azure 应用：\n" +
                              "1. 打开 entra.microsoft.com → 应用注册 → 新注册；\n" +
                              "2. 账户类型选「个人 Microsoft 账户」；\n" +
                              "3. 身份验证 → 允许「公共客户端流」；\n" +
                              "4. 复制「应用程序(客户端) ID」，填到本页上方并保存；\n" +
                              "5. 到 aka.ms/mce-reviewappid 提交 Minecraft AppID 审核。\n\n" +
                              "未配置时可以先用离线登录或第三方登录。",
                    PrimaryButtonText = "打开应用注册",
                    CloseButtonText = "知道了",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot
                };
                if (await d.ShowAsync() == ContentDialogResult.Primary)
                    OpenBrowser("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade");
            }
            catch (Exception ex)
            {
                AppData.Log("打开 Client ID 指引失败：" + ex.Message);
            }
        }

        private static void OpenBrowser(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                AppData.Log($"已打开浏览器：{url}");
            }
            catch (Exception ex)
            {
                AppData.Log($"无法打开浏览器：{ex.Message}");
            }
        }

        private async Task PollMsAsync()
        {
            if (_msLogin is null) { StopMsTimer(); return; }
            try
            {
                var acc = await AuthService.PollMicrosoftLoginAsync(_msLogin);
                if (acc is null) return; // 尚未授权，继续轮询
                StopMsTimer();
                SaveAccount(acc);
                MsCodePanel.Visibility = Visibility.Collapsed;
                TxtMsHint.Text = "√ 微软正版账号登录成功：" + acc.Name;
                AppData.Log("√ 微软正版账号登录成功：" + acc.Name);
                _loginWindow?.CloseOnSuccess();
                _loginWindow = null;
            }
            catch (Exception ex)
            {
                StopMsTimer();
                MsCodePanel.Visibility = Visibility.Collapsed;
                TxtMsHint.Text = "× " + ex.Message;
                AppData.Log("× 微软正版登录失败：" + ex.Message);
                _loginWindow?.CloseOnSuccess();
                _loginWindow = null;
            }
            finally
            {
                BtnMsStart.IsEnabled = true;
                RingMs.IsActive = false;
                _msBusy = false;
            }
        }

        private void StopMsTimer()
        {
            _msTimer?.Stop();
            _msTimer = null;
        }

        private void SaveAccount(AccountItem acc)
        {
            var s = AppData.Settings;
            s.Accounts.RemoveAll(a => a.Id == acc.Id);
            s.Accounts.Insert(0, acc);
            s.CurrentAccountId = acc.Id;
            s.UserName = acc.Name;   // 兼容旧字段
            SaveSettings();
        }

        // ================= 第三方 =================

        private void CmbServer_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbServer is null || TxtServerUrl is null) return;
            if (CmbServer.SelectedItem is ComboBoxItem it && it.Tag is string url && url.Length > 0)
                TxtServerUrl.Text = url;
        }

        private async void BtnTpLogin_Click(object sender, RoutedEventArgs e)
        {
            BtnTpLogin.IsEnabled = false;
            RingTp.IsActive = true;
            try
            {
                var acc = await AuthService.LoginThirdPartyAsync(TxtServerUrl.Text, TxtEmail.Text, TxtPassword.Password);
                SaveAccount(acc);
                TxtTpHint.Text = "√ 登录成功：" + acc.Name + "（" + new Uri(acc.AuthServer).Host + "）";
                AppData.Log("√ 第三方账号登录成功：" + acc.Name + " · " + acc.AuthServer);
            }
            catch (Exception ex)
            {
                TxtTpHint.Text = "× " + ex.Message;
            }
            finally
            {
                BtnTpLogin.IsEnabled = true;
                RingTp.IsActive = false;
            }
        }

        // ================= 离线 =================

        private void BtnOfflineAdd_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var acc = AuthService.LoginOffline(TxtOfflineName.Text);
                SaveAccount(acc);
                Hint("√ 已添加离线账号：" + acc.Name);
                AppData.Log("添加离线账号：" + acc.Name);
                TxtOfflineName.Text = "";
            }
            catch (Exception ex)
            {
                Hint("× " + ex.Message);
            }
        }
    }
}

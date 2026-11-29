using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed partial class LaunchPage : Page
    {
        private Process? _game;

        public LaunchPage()
        {
            InitializeComponent();
            ScanVersions();
            UpdateProfileBar();
            if (AppData.Settings.HideNotice)
                NoticePanel.Visibility = Visibility.Collapsed;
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
        }

        private List<string> _installed = new();

        private void ScanVersions()
        {
            _installed = AppData.Core.GetInstalledVersions();
            if (_installed.Count > 0)
            {
                var current = AppData.SelectedVersion;
                if (string.IsNullOrEmpty(current) || !_installed.Contains(current))
                    AppData.SelectedVersion = _installed[^1];
                TxtVersionSub.Text = AppData.SelectedVersion;
            }
            else
            {
                TxtVersionSub.Text = "未安装任何版本";
            }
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

        private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
        {
            ScanVersions();
            if (_installed.Count == 0)
            {
                AppData.Log("尚未安装任何版本，请先到「下载」页下载游戏。");
                return;
            }
            if (_game is not null && !_game.HasExited)
            {
                AppData.Log("游戏已在运行中（PID " + _game.Id + "），请勿重复启动。");
                return;
            }
            if (string.IsNullOrEmpty(AppData.Settings.UserName))
                AppData.Settings.UserName = "Steve";

            BtnLaunch.IsEnabled = false;
            Ring.IsActive = true;
            try
            {
                _game = await AppData.Core.LaunchAsync(AppData.SelectedVersion, AppData.Log);
            }
            catch (Exception ex)
            {
                AppData.Log("× 启动失败：" + ex.Message);
            }
            finally
            {
                BtnLaunch.IsEnabled = true;
                Ring.IsActive = false;
            }
        }
    }
}

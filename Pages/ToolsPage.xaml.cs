using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed partial class ToolsPage : Page
    {
        private static readonly Random _rng = new();

        public ToolsPage()
        {
            InitializeComponent();
            TxtStats.Text = $"软件总启动次数：{AppData.Settings.LaunchCount} · 游戏目录：{AppData.Core.Root}";
        }

        private void BtnMultiplayer_Click(object sender, RoutedEventArgs e) => AppData.Win.SelectNav("multiplayer");

        private void BtnClean_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var (files, mb) = AppData.Core.CleanGameGarbage();
                TxtToolHint.Text = files == 0
                    ? "√ 游戏目录很干净，没有可清理的文件。"
                    : $"√ 已清理 {files} 个垃圾文件，释放 {mb:F1} MB。";
            }
            catch (Exception ex) { TxtToolHint.Text = "× 清理失败：" + ex.Message; }
        }

        private void BtnLuck_Click(object sender, RoutedEventArgs e)
        {
            var v = _rng.Next(0, 101);
            TxtToolHint.Text = v switch
            {
                >= 90 => $"今日人品 {v}：欧皇附体！今天的运气爆棚，做什么都顺利！",
                >= 60 => $"今日人品 {v}：运气不错，适合开新存档、抽个奖。",
                >= 30 => $"今日人品 {v}：普普通通的一天，稳扎稳打就好。",
                >= 10 => $"今日人品 {v}：今天小心别掉进岩浆……记得带水桶。",
                _ => $"今日人品 {v}：非酋警告！今天适合挂机种田，别去打boss。"
            };
        }

        private void BtnLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("notepad.exe",
                    "\"" + Path.Combine(AppContext.BaseDirectory, "launcher.log") + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { TxtToolHint.Text = "× 打开日志失败：" + ex.Message; }
        }

        private void BtnRoot_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppData.Core.Root);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppData.Core.Root + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { TxtToolHint.Text = "× 打开失败：" + ex.Message; }
        }

        private async void BtnDownloadFile_Click(object sender, RoutedEventArgs e)
        {
            var url = TxtUrl.Text.Trim();
            if (url.Length == 0) { TxtToolHint.Text = "请输入文件直链 URL。"; return; }
            TxtToolHint.Text = "下载中…";
            try
            {
                var name = Uri.UnescapeDataString(new Uri(url).AbsolutePath.Split('/').Last());
                if (name.Length == 0) name = "download.bin";
                var path = await AppData.Core.DownloadCustomFileAsync(url, "", name);
                TxtToolHint.Text = "√ 已下载到 " + path;
            }
            catch (Exception ex) { TxtToolHint.Text = "× 下载失败：" + ex.Message; }
        }

        private async void BtnSkin_Click(object sender, RoutedEventArgs e)
        {
            var name = TxtSkinName.Text.Trim();
            if (name.Length == 0) { TxtToolHint.Text = "请输入正版玩家名。"; return; }
            TxtToolHint.Text = "正在获取 " + name + " 的皮肤…";
            try
            {
                var path = await AppData.Core.DownloadSkinAsync(name);
                TxtToolHint.Text = path.Length == 0
                    ? "该玩家没有正版皮肤（或账号不存在）。"
                    : "√ 皮肤已下载到 " + path;
            }
            catch (Exception ex) { TxtToolHint.Text = "× 获取失败：" + ex.Message; }
        }
    }
}

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    /// <summary>资源预览页：点击模组/光影等条目后展示的介绍页面。</summary>
    public sealed partial class ResourceDetailPage : Page
    {
        private RowItem? _item;
        private ModrinthProject? _project;
        private bool _autoInstalled;

        public ResourceDetailPage()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _item = e.Parameter as RowItem;
            if (_item is null)
            {
                TxtStatus.Text = "未找到资源信息，请返回列表重新点击。";
                return;
            }

            TxtTitle.Text = _item.Title;
            TxtMeta.Text = "";
            TxtBody.Text = "正在加载介绍…";
            TxtVersions.Text = "正在加载支持版本…";
            if (!string.IsNullOrWhiteSpace(_item.IconUrl)) ImgIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(_item.IconUrl));

            try
            {
                _project = await AppData.Core.GetModrinthProjectAsync(_item.Payload);
                var type = _project.ProjectType switch
                {
                    "mod" => "模组", "modpack" => "整合包", "datapack" => "数据包",
                    "resourcepack" => "资源包", "shader" => "光影包", _ => _project.ProjectType
                };
                var meta = type + (string.IsNullOrWhiteSpace(_project.Author) ? "" : " · 作者 " + _project.Author);
                meta += _project.Downloads >= 10000
                    ? $" · {_project.Downloads / 10000} 万下载" : $" · {_project.Downloads} 下载";
                TxtMeta.Text = meta;
                if (!string.IsNullOrWhiteSpace(_project.IconUrl))
                    ImgIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(_project.IconUrl));
                TxtBody.Text = string.IsNullOrWhiteSpace(_project.Body)
                    ? _project.Description
                    : _project.Body.Length > 8000 ? _project.Body[..8000] + "\n…（完整内容请打开 Modrinth 页面）" : _project.Body;
                TxtVersions.Text = _project.GameVersions.Count == 0
                    ? "未标注（安装时仍可选择匹配版本）"
                    : string.Join(" · ", _project.GameVersions.Take(40))
                      + (_project.GameVersions.Count > 40 ? $" … 等 {_project.GameVersions.Count} 个版本" : "");
                TxtStatus.Text = "";
                // 调试用：PCEP_AUTOINSTALL=1 时直接弹出安装选择窗口，便于验证交互。
                if (!_autoInstalled && Environment.GetEnvironmentVariable("PCEP_AUTOINSTALL") == "1")
                {
                    _autoInstalled = true;
                    BtnInstall_Click(BtnInstall, new RoutedEventArgs());
                }
            }
            catch (Exception ex)
            {
                TxtBody.Text = _item.Sub;
                TxtVersions.Text = "加载失败：" + ex.Message;
                TxtStatus.Text = "介绍加载失败，可尝试打开 Modrinth 页面查看。";
            }
        }

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_item is null || BtnInstall.IsEnabled is false) return;
            var mode = string.IsNullOrWhiteSpace(_item.ItemType) ? _project?.ProjectType ?? "" : _item.ItemType;
            BtnInstall.IsEnabled = false;
            TxtStatus.Text = "正在准备安装…";
            try
            {
                await ResourceInstaller.InstallAsync(_item, mode, XamlRoot, null);
                TxtStatus.Text = "安装完成，文件已放入游戏目录。";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "安装失败：" + ex.Message;
                AppData.Log("× " + ex.Message);
            }
            finally { BtnInstall.IsEnabled = true; }
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            var url = _project?.PageUrl;
            if (string.IsNullOrWhiteSpace(url)) return;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex) { TxtStatus.Text = "打开网页失败：" + ex.Message; }
        }
    }
}

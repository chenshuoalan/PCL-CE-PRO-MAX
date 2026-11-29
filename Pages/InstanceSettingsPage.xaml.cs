using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed partial class InstanceSettingsPage : Page
    {
        private string _ver = "";
        private LauncherCore.InstanceOverrides _ov = new();
        private bool _loading = true;

        public InstanceSettingsPage()
        {
            InitializeComponent();
            _ver = AppData.SelectedVersion;
            if (string.IsNullOrEmpty(_ver))
            {
                var installed = AppData.Core.GetInstalledVersions();
                if (installed.Count > 0) _ver = installed[0];
            }
            TxtTitle.Text = "实例设置" + (string.IsNullOrEmpty(_ver) ? "" : " - " + _ver);
            TxtVersion.Text = string.IsNullOrEmpty(_ver) ? "（未选择实例）" : _ver;
            TxtPath.Text = "路径：" + (string.IsNullOrEmpty(_ver) ? "—" : Path.Combine(AppData.Core.VersionsDir, _ver));
            TxtStats.Text = "软件总启动次数：" + AppData.Settings.LaunchCount;
            LoadInstance();
            ShowPanel("概览");
        }

        private void LoadInstance()
        {
            try
            {
                _ov = AppData.Core.LoadInstanceSettings(_ver);
                bool custom = _ov.MaxMemoryMB > 0;
                RbCustom.IsChecked = custom;
                RbGlobal.IsChecked = !custom;
                SldMem.Value = custom ? Math.Min(_ov.MaxMemoryMB, 16384) : AppData.Settings.MaxMemoryMB;
                SldMem.IsEnabled = custom;
                TxtJvm.Text = _ov.CustomJvmArgs ?? "";
                TxtWidth.Text = _ov.GameWidth > 0 ? _ov.GameWidth.ToString() : "";
                TxtHeight.Text = _ov.GameHeight > 0 ? _ov.GameHeight.ToString() : "";
            }
            catch (Exception ex) { AppData.Log("× 读取实例设置失败：" + ex.Message); }
            _loading = false;
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e) => AppData.Win.SelectNav("instances");

        // ================= 侧栏切换 =================

        private void ShowPanel(string tag)
        {
            PanelOverview.Visibility = tag == "概览" ? Visibility.Visible : Visibility.Collapsed;
            PanelSettings.Visibility = tag == "设置" ? Visibility.Visible : Visibility.Collapsed;
            PanelModify.Visibility = tag == "修改" ? Visibility.Visible : Visibility.Collapsed;
            PanelExport.Visibility = tag == "导出" ? Visibility.Visible : Visibility.Collapsed;
            PanelRes.Visibility = tag is "存档" or "截图" or "模组" or "资源包" or "光影包" ? Visibility.Visible : Visibility.Collapsed;
            PanelServer.Visibility = tag == "服务器" ? Visibility.Visible : Visibility.Collapsed;
            if (PanelRes.Visibility == Visibility.Visible)
            {
                _resTag = tag;
                LoadRes(tag);
            }
        }

        private void BtnSide_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string tag) ShowPanel(tag);
        }

        // ================= 概览 =================

        private void RbMem_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool custom = RbCustom.IsChecked == true;
            SldMem.IsEnabled = custom;
            SldMem.Value = custom ? SldMem.Value : AppData.Settings.MaxMemoryMB;
        }

        private void SldMem_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (TxtMem is not null) TxtMem.Text = ((int)SldMem.Value) + " MB";
        }

        // ================= 设置 =================

        private void BtnSaveInst_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_ver)) { Hint("请先选择实例。"); return; }
            try
            {
                _ov.CustomJvmArgs = TxtJvm.Text.Trim();
                _ov.GameWidth = int.TryParse(TxtWidth.Text.Trim(), out var w) ? w : 0;
                _ov.GameHeight = int.TryParse(TxtHeight.Text.Trim(), out var h) ? h : 0;
                if (RbCustom.IsChecked == true) _ov.MaxMemoryMB = (int)SldMem.Value;
                else _ov.MaxMemoryMB = 0;
                AppData.Core.SaveInstanceSettings(_ver, _ov);
                Hint("√ 实例设置已保存。");
            }
            catch (Exception ex) { Hint("× 保存失败：" + ex.Message); }
        }

        private void Hint(string s) => TxtHint.Text = s;

        // ================= 修改 / 导出 =================

        private void BtnLoader_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not string tag) return;
            AppData.Win.SelectNav("download");
            // 跳转后让下载页切到对应分类（通过窗口级回调）
            MainWindow.Current?.SetDownloadCategory(tag);
        }

        private void BtnBackup_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_ver)) { TxtExportHint.Text = "请先选择实例。"; return; }
            try
            {
                var path = AppData.Core.BackupVersion(_ver);
                TxtExportHint.Text = "√ 已备份到 " + path;
            }
            catch (Exception ex) { TxtExportHint.Text = "× 备份失败：" + ex.Message; }
        }

        // ================= 资源面板 =================

        private string ResDir(string tag) => tag switch
        {
            "存档" => Path.Combine(AppData.Core.Root, "saves"),
            "截图" => Path.Combine(AppData.Core.Root, "screenshots"),
            "模组" => Path.Combine(AppData.Core.Root, "mods"),
            "资源包" => Path.Combine(AppData.Core.Root, "resourcepacks"),
            "光影包" => Path.Combine(AppData.Core.Root, "shaderpacks"),
            _ => AppData.Core.Root
        };

        private void LoadRes(string tag)
        {
            TxtResTitle.Text = tag;
            var dir = ResDir(tag);
            var items = new List<ResItem>();
            try
            {
                if (Directory.Exists(dir))
                {
                    foreach (var d in Directory.GetDirectories(dir))
                        items.Add(new ResItem { Name = Path.GetFileName(d), Sub = "文件夹 · " + DirSize(d) });
                    foreach (var f in Directory.GetFiles(dir))
                        items.Add(new ResItem { Name = Path.GetFileName(f), Sub = "文件 · " + ((new FileInfo(f).Length + 1023) / 1024) + " KB" });
                }
            }
            catch (Exception ex) { TxtResHint.Text = "× 读取失败：" + ex.Message; }
            TxtResHint.Text = items.Count == 0 ? $"目录为空：{dir}" : $"共 {items.Count} 项 · {dir}";
            ListRes.ItemsSource = items;
        }

        private static string DirSize(string d)
        {
            try
            {
                long len = 0;
                foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories)) len += new FileInfo(f).Length;
                return ((len + 1023) / 1024) + " KB";
            }
            catch { return "?"; }
        }

        private string _resTag = "存档";

        private void LoadResTagged() => LoadRes(_resTag);

        private void BtnResRefresh_Click(object sender, RoutedEventArgs e) => LoadResTagged();

        private void BtnResOpen_Click(object sender, RoutedEventArgs e)
        {
            var dir = ResDir(TxtResTitle.Text);
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { TxtResHint.Text = "× 打开失败：" + ex.Message; }
        }

        private async void BtnResDelete_Click(object sender, RoutedEventArgs e)
        {
            if (ListRes.SelectedItem is not ResItem it) { TxtResHint.Text = "请先选中一项。"; return; }
            var path = Path.Combine(ResDir(TxtResTitle.Text), it.Name);
            var dialog = new ContentDialog
            {
                Title = "删除该项？",
                Content = path,
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
                LoadResTagged();
            }
            catch (Exception ex) { TxtResHint.Text = "× 删除失败：" + ex.Message; }
        }

        // ================= 服务器 =================

        private async void BtnQueryServer_Click(object sender, RoutedEventArgs e)
        {
            var addr = TxtAddr.Text.Trim();
            if (addr.Length == 0) { TxtServerResult.Text = "请输入服务器地址。"; return; }
            TxtServerResult.Text = "查询中…";
            try
            {
                var (online, detail) = await AppData.Core.QueryServerAsync(addr);
                TxtServerResult.Text = (online ? "√ 在线 · " : "× ") + detail;
            }
            catch (Exception ex) { TxtServerResult.Text = "× 查询失败：" + ex.Message; }
        }

        public sealed class ResItem
        {
            public string Name { get; set; } = "";
            public string Sub { get; set; } = "";
        }
    }
}

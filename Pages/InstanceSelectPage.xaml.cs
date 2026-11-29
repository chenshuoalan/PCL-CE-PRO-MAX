using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PceCeProMax.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PceCeProMax.Pages
{
    /// <summary>ListView 条目模型。</summary>
    public sealed class InstanceItem
    {
        public string Id { get; set; } = "";
        public string Sub { get; set; } = "";
    }

    public sealed partial class InstanceSelectPage : Page
    {
        private List<InstanceItem> _items = new();

        public InstanceSelectPage()
        {
            InitializeComponent();
            Reload();
        }

        private void Reload()
        {
            var versions = AppData.Core.GetInstalledVersions();
            _items = versions.Select(v => new InstanceItem
            {
                Id = v,
                Sub = v.Contains("snapshot", StringComparison.OrdinalIgnoreCase) ? "快照版"
                    : v.StartsWith("fabric-loader", StringComparison.OrdinalIgnoreCase) ? "Fabric 整合版"
                    : v.StartsWith("legacyfabric", StringComparison.OrdinalIgnoreCase) ? "Legacy Fabric 整合版"
                    : v.Contains("forge", StringComparison.OrdinalIgnoreCase) ? "Forge 整合版"
                    : v.Contains("neoforge", StringComparison.OrdinalIgnoreCase) ? "NeoForge 整合版"
                    : (v.StartsWith("1.") || (v.Length > 0 && char.IsDigit(v[0])) ? "正式版" : "其他")
            }).ToList();
            TxtRegularHeader.Text = $"常规实例 ({_items.Count})";
            TxtRootPath.Text = AppData.Core.Root;
            ApplySearch();
        }

        private void ApplySearch()
        {
            var q = TxtSearch.Text.Trim();
            var list = q.Length == 0
                ? _items
                : _items.Where(i => i.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            ListInstances.ItemsSource = list;
            if (!string.IsNullOrEmpty(AppData.SelectedVersion))
            {
                var found = list.FirstOrDefault(i => i.Id == AppData.SelectedVersion);
                if (found is not null) ListInstances.SelectedItem = found;
            }
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplySearch();

        private void BtnBack_Click(object sender, RoutedEventArgs e) => AppData.Win.SelectNav("launch");

        private void BtnFolder_Click(object sender, RoutedEventArgs e)
        {
            AppData.Log("游戏目录：" + AppData.Core.Root);
            try
            {
                Directory.CreateDirectory(AppData.Core.Root);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppData.Core.Root + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { AppData.Log("× 打开失败：" + ex.Message); }
        }

        private string? SelectedId
            => ListInstances.SelectedItem is InstanceItem it ? it.Id : null;

        private void BtnAddFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string tag)
            {
                if (tag == "modpack") { _ = ImportModpackAsync(); return; }
                TxtHint.Text = tag switch
                {
                    "new" => "已在程序目录自动创建 .minecraft 文件夹，无需手动新建。",
                    _ => "可在「设置」页修改全局游戏目录来使用已有文件夹。"
                };
            }
        }

        private async Task ImportModpackAsync()
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(AppData.Win));
                picker.FileTypeFilter.Add(".mrpack");
                picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;

                TxtHint.Text = "正在导入整合包 " + file.Name + " …";
                // 复制到临时路径（zip API 需要物理路径）
                var tmp = Path.Combine(Path.GetTempPath(), file.Name);
                var buf = await File.ReadAllBytesAsync(file.Path);
                await File.WriteAllBytesAsync(tmp, buf);
                await Task.Run(() => AppData.Core.InstallModpackAsync(tmp).GetAwaiter().GetResult());
                try { File.Delete(tmp); } catch { }
                TxtHint.Text = "√ 整合包导入完成！";
                Reload();
            }
            catch (Exception ex)
            {
                TxtHint.Text = "";
                AppData.Log("× 整合包导入失败：" + ex.Message);
            }
        }

        private void ListInstances_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (ListInstances.SelectedItem is InstanceItem it)
                UseInstance(it.Id);
        }

        private void UseInstance(string id)
        {
            AppData.SelectedVersion = id;
            AppData.Log("已选择实例：" + id);
            AppData.Win.SelectNav("launch");
        }

        private void BtnUse_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedId is not string id) { TxtHint.Text = "请先单击选中一个实例。"; return; }
            AppData.SelectedVersion = id;
            AppData.Log("已选择实例：" + id);
            TxtHint.Text = "√ 已设为当前实例：" + id;
        }

        private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedId is not string id) { TxtHint.Text = "请先单击选中一个实例。"; return; }
            AppData.SelectedVersion = id;
            AppData.Win.SelectNav("launch");
        }

        private void BtnBackup_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedId is not string id) { TxtHint.Text = "请先单击选中一个实例。"; return; }
            try
            {
                var path = AppData.Core.BackupVersion(id);
                TxtHint.Text = "√ 已备份到 " + path;
            }
            catch (Exception ex) { AppData.Log("× 备份失败：" + ex.Message); }
        }

        private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedId is not string id) { TxtHint.Text = "请先单击选中一个实例。"; return; }
            var dir = Path.Combine(AppData.Core.VersionsDir, id);
            try
            {
                if (Directory.Exists(dir))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { AppData.Log("× 打开失败：" + ex.Message); }
        }

        private async void BtnRename_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedId is not string id) { TxtHint.Text = "请先单击选中一个实例。"; return; }
            var input = new TextBox { Text = id, PlaceholderText = "输入新的实例名称" };
            var dialog = new ContentDialog
            {
                Title = "重命名实例：" + id,
                Content = new StackPanel { Spacing = 8, Children = { input } },
                PrimaryButtonText = "确定",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            try
            {
                AppData.Core.RenameVersion(id, input.Text.Trim());
                if (AppData.SelectedVersion == id) AppData.SelectedVersion = input.Text.Trim();
                Reload();
                TxtHint.Text = "√ 已重命名为 " + input.Text.Trim();
            }
            catch (Exception ex) { AppData.Log("× 重命名失败：" + ex.Message); }
        }

        private async void BtnDelete_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedId is not string id) { TxtHint.Text = "请先单击选中一个实例。"; return; }
            var dialog = new ContentDialog
            {
                Title = "删除实例？",
                Content = "将永久删除版本目录 " + id + "（含版本 JSON 与 Jar），此操作不可恢复。建议先备份。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            try
            {
                AppData.Core.DeleteVersion(id);
                if (AppData.SelectedVersion == id) AppData.SelectedVersion = "";
                Reload();
                TxtHint.Text = "√ 已删除 " + id;
            }
            catch (Exception ex) { AppData.Log("× 删除失败：" + ex.Message); }
        }
    }
}

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using WinRT.Interop;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed partial class SettingsPage : Page
    {
        public SettingsPage()
        {
            InitializeComponent();
            var s = AppData.Settings;
            TxtUser.Text = s.UserName;
            SldMem.Value = Math.Clamp(s.MaxMemoryMB, 1024, 16384);
            TxtMem.Text = ((int)SldMem.Value) + " MB";
            TxtWidth.Text = s.GameWidth > 0 ? s.GameWidth.ToString() : "";
            TxtHeight.Text = s.GameHeight > 0 ? s.GameHeight.ToString() : "";
            TxtJvm.Text = s.CustomJvmArgs;
            TxtPre.Text = s.PreLaunchCommand;
            TxtPost.Text = s.PostLaunchCommand;
            TxtJava.Text = s.JavaPath;
            TxtRoot.Text = AppData.Core.Root;
            ChkMirror.IsChecked = s.UseMirror;
            ChkHideNotice.IsChecked = s.HideNotice;
            SldBgDim.Value = Math.Clamp(s.BackgroundDim, 0, 90);
            TxtBgDim.Text = ((int)SldBgDim.Value) + "%";
            RefreshBgPreview();
            TxtAboutStats.Text = "软件总启动次数：" + s.LaunchCount;
            ListJavas();
        }

        private void BtnGroup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not string tag) return;
            PanelLaunch.Visibility = tag == "启动" ? Visibility.Visible : Visibility.Collapsed;
            PanelJava.Visibility = tag == "Java" ? Visibility.Visible : Visibility.Collapsed;
            PanelManage.Visibility = tag == "管理" ? Visibility.Visible : Visibility.Collapsed;
            PanelTheme.Visibility = tag == "个性化" ? Visibility.Visible : Visibility.Collapsed;
            PanelAbout.Visibility = tag == "软件" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SldMem_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (TxtMem is not null) TxtMem.Text = ((int)SldMem.Value) + " MB";
        }

        // ================= 启动 =================

        private void BtnSaveLaunch_Click(object sender, RoutedEventArgs e)
        {
            var s = AppData.Settings;
            s.UserName = string.IsNullOrWhiteSpace(TxtUser.Text) ? "Steve" : TxtUser.Text.Trim();
            s.MaxMemoryMB = (int)SldMem.Value;
            s.GameWidth = int.TryParse(TxtWidth.Text.Trim(), out var w) ? w : 0;
            s.GameHeight = int.TryParse(TxtHeight.Text.Trim(), out var h) ? h : 0;
            s.CustomJvmArgs = TxtJvm.Text.Trim();
            s.PreLaunchCommand = TxtPre.Text.Trim();
            s.PostLaunchCommand = TxtPost.Text.Trim();
            s.Save();
            AppData.Log("√ 启动设置已保存。");
        }

        // ================= Java =================

        private void BtnSaveJava_Click(object sender, RoutedEventArgs e)
        {
            AppData.Settings.JavaPath = TxtJava.Text.Trim();
            AppData.Settings.Save();
            AppData.Log("√ Java 路径已保存。");
        }

        private async void BtnInstallJava_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not string tagS) return;
            var major = int.Parse(tagS);
            foreach (var btn in new[] { BtnJ8, BtnJ17, BtnJ21 }) btn.IsEnabled = false;
            RingJava.IsActive = true;
            try
            {
                var path = await AppData.Core.DownloadJavaAsync(major);
                AppData.Settings.JavaPath = path;
                AppData.Settings.Save();
                TxtJava.Text = path;
                AppData.Log("√ Java " + major + " 安装完成：" + path);
            }
            catch (Exception ex)
            {
                AppData.Log("× Java " + major + " 安装失败：" + ex.Message);
            }
            finally
            {
                foreach (var btn in new[] { BtnJ8, BtnJ17, BtnJ21 }) btn.IsEnabled = true;
                RingJava.IsActive = false;
                ListJavas();
            }
        }

        private void ListJavas()
        {
            try
            {
                var javas = AppData.Core.ListJavas();
                TxtJavaList.Text = javas.Count == 0
                    ? "未在本机找到 Java，可用上方按钮一键安装。"
                    : string.Join("\n", javas.Select(j => $"Java {j.major} · {j.path}"));
            }
            catch (Exception ex) { TxtJavaList.Text = "× 扫描失败：" + ex.Message; }
        }

        // ================= 管理 =================

        private void BtnOpenRoot_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(TxtRoot.Text.Trim());
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + TxtRoot.Text.Trim() + "\"") { UseShellExecute = true });
            }
            catch (Exception ex) { AppData.Log("× 打开失败：" + ex.Message); }
        }

        private void BtnSaveRoot_Click(object sender, RoutedEventArgs e)
        {
            AppData.Settings.GameRoot = TxtRoot.Text.Trim();
            AppData.Settings.Save();
            AppData.Log("√ 游戏目录已保存，重启启动器后生效。");
        }

        private void BtnSaveManage_Click(object sender, RoutedEventArgs e)
        {
            AppData.Settings.UseMirror = ChkMirror.IsChecked == true;
            AppData.Settings.HideNotice = ChkHideNotice.IsChecked == true;
            AppData.Settings.Save();
            AppData.Log("√ 管理设置已保存。");
        }

        // ================= 个性化 =================

        private void BtnAccent_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string hex)
            {
                AppData.Settings.AccentColor = hex;
                AppData.Settings.Save();
                AppData.Win.ApplyAccent(hex);
                AppData.Log("√ 主题色已应用：" + hex);
            }
        }

        // ================= 自定义背景 =================

        private static readonly string[] BgExtensions =
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp",
            ".mp4", ".m4v", ".webm", ".mov", ".avi", ".mkv"
        };

        private static bool IsVideoBg(string path)
            => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4v" or ".webm" or ".mov" or ".avi" or ".mkv";

        private void RefreshBgPreview()
        {
            var path = AppData.Settings.BackgroundPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                BgPreviewImage.Source = null;
                BgPreviewHint.Text = "默认背景";
                BgPreviewHint.Visibility = Visibility.Visible;
                TxtBgPath.Text = "当前：默认渐变背景";
                return;
            }

            TxtBgPath.Text = "当前：" + Path.GetFileName(path);
            if (IsVideoBg(path))
            {
                BgPreviewImage.Source = null;
                BgPreviewHint.Text = "视频背景 · 自动循环播放";
                BgPreviewHint.Visibility = Visibility.Visible;
            }
            else
            {
                BgPreviewHint.Visibility = Visibility.Collapsed;
                try { BgPreviewImage.Source = new BitmapImage(new Uri(path)); }
                catch { BgPreviewImage.Source = null; }
            }
        }

        private async void BtnPickBg_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker();
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(AppData.Win));
                foreach (var ext in BgExtensions) picker.FileTypeFilter.Add(ext);
                picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;

                var dir = Path.Combine(AppSettings.AppDir, "backgrounds");
                Directory.CreateDirectory(dir);
                var fileExt = Path.GetExtension(file.Path);
                if (string.IsNullOrWhiteSpace(fileExt)) fileExt = ".png";
                var target = Path.Combine(dir, "bg" + fileExt.ToLowerInvariant());
                foreach (var old in Directory.GetFiles(dir, "bg.*"))
                {
                    if (string.Equals(old, target, StringComparison.OrdinalIgnoreCase)) continue;
                    try { File.Delete(old); } catch { }
                }
                File.Copy(file.Path, target, true);

                AppData.Settings.BackgroundPath = target;
                AppData.Settings.Save();
                AppData.Win?.ApplyBackground();
                RefreshBgPreview();
                AppData.Log("√ 自定义背景已应用：" + Path.GetFileName(target));
            }
            catch (Exception ex) { AppData.Log("× 设置背景失败：" + ex.Message); }
        }

        private void BtnClearBg_Click(object sender, RoutedEventArgs e)
        {
            AppData.Settings.BackgroundPath = "";
            AppData.Settings.Save();
            AppData.Win?.ApplyBackground();
            RefreshBgPreview();
            AppData.Log("√ 已恢复默认背景。");
        }

        private void SldBgDim_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (TxtBgDim is null || SldBgDim is null) return;
            var value = (int)SldBgDim.Value;
            TxtBgDim.Text = value + "%";
            if (AppData.Settings.BackgroundDim == value) return;
            AppData.Settings.BackgroundDim = value;
            AppData.Settings.Save();
            AppData.Win?.ApplyBackground();
        }

        // ================= 软件 =================

        private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + Path.Combine(AppContext.BaseDirectory, "launcher.log") + "\"")
                { UseShellExecute = true });
            }
            catch (Exception ex) { AppData.Log("× 打开日志失败：" + ex.Message); }
        }

        private void BtnClean_Click(object sender, RoutedEventArgs e)
        {
            var (files, mb) = AppData.Core.CleanGameGarbage();
            TxtCleanResult.Text = files == 0
                ? "游戏目录很干净，没有可清理的文件。"
                : $"√ 已清理 {files} 个文件，释放 {mb:F1} MB。";
            AppData.Log("清理垃圾：" + TxtCleanResult.Text);
        }
    }
}

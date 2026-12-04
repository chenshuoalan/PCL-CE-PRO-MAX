using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PceCeProMax.Core
{
    /// <summary>CurseForge 模组安装入口：确认文件 → 下载到 mods → 尽力补全前置。</summary>
    public static class CurseForgeInstaller
    {
        public static async Task InstallAsync(RowItem item, string mode, XamlRoot root,
            string? preferredVersion = null, string? loader = null)
        {
            var rc = RemoteConfig.Current;
            if (rc.Loaded && !rc.DownloadEnabled)
                throw new Exception("下载功能已由维护者临时关闭：" +
                    (string.IsNullOrWhiteSpace(rc.Notice) ? "请稍后再试。" : rc.Notice));

            if (mode != "mod")
                throw new Exception("CurseForge 目前支持模组安装；整合包/资源包请切换到 Modrinth 来源。");

            var mod = await CurseForgeService.GetProjectAsync(item.Payload, mode);
            if (mod.Id <= 0)
                throw new Exception("没有找到这个 CurseForge 项目，请检查链接或项目 ID。");

            var game = string.IsNullOrWhiteSpace(preferredVersion) || preferredVersion == "任意"
                ? null : preferredVersion;

            CfFile? file = null;
            if (CurseForgeService.HasKey)
            {
                var files = await CurseForgeService.GetOfficialFilesAsync(mod.Id, game, loader);
                file = files.FirstOrDefault();
            }
            file ??= await CurseForgeService.GetRecommendedFileAsync(mod, mode, game, loader);

            var panel = new StackPanel { Spacing = 9 };
            panel.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(mod.Summary) ? "（没有简介）" : mod.Summary,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 221, 227, 245))
            });
            panel.Children.Add(new TextBlock
            {
                Text = $"文件：{file.FileName}\n" +
                       $"游戏版本：{(file.GameVersions.Count > 0 ? string.Join(" / ", file.GameVersions) : "未知")}\n" +
                       $"加载器：{(file.Loaders.Count > 0 ? string.Join(" / ", file.Loaders) : "未知")}\n" +
                       $"大小：{file.FileLength / 1048576.0:F1} MB",
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 174, 182, 208))
            });
            if (!CurseForgeService.HasKey)
                panel.Children.Add(new TextBlock
                {
                    Text = "提示：未填写 CurseForge API Key，只能安装当前匹配文件；前置依赖会尝试从 jar 内元数据识别，识别不到的需手动安装。",
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 209, 160))
                });

            var dialog = new ContentDialog
            {
                Title = "安装 CurseForge · " + mod.Name,
                Content = new ScrollViewer
                {
                    Content = panel,
                    MaxHeight = 420,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                PrimaryButtonText = "安装",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = root
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            await CurseForgeService.DownloadAsync(file, "mods");
            if (CurseForgeService.HasKey)
            {
                var n = await CurseForgeService.InstallDependenciesAsync(file, game ?? "", loader ?? "", new HashSet<int>());
                if (n > 0) AppData.Log($"√ 已自动安装 {n} 个 CurseForge 前置。");
            }
            else
            {
                var jar = Path.Combine(AppData.Core.Root, "mods", file.FileName);
                var n = await CurseForgeService.TryInstallJarDependenciesAsync(jar, game ?? "", loader ?? "", new HashSet<string>());
                if (n > 0) AppData.Log($"√ 已尽力自动安装 {n} 个 CurseForge 前置。");
            }
            AppData.Log($"√ 已安装 CurseForge 资源：{mod.Name}（{file.FileName}）");
        }

        /// <summary>CurseForge 预览：显示简介与项目页链接，避免走 Modrinth 详情接口。</summary>
        public static async Task ShowPreviewAsync(RowItem item, string mode, XamlRoot root)
        {
            try
            {
                var mod = await CurseForgeService.GetProjectAsync(item.Payload, mode);
                var panel = new StackPanel { Spacing = 10 };
                panel.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(mod.Summary) ? "（没有简介）" : mod.Summary,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 221, 227, 245))
                });
                panel.Children.Add(new TextBlock
                {
                    Text = $"来源：CurseForge\n项目 ID：{mod.Id}\n下载量：{mod.Downloads:N0}",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 154, 166, 200))
                });
                var d = new ContentDialog
                {
                    Title = mod.Name,
                    Content = new ScrollViewer
                    {
                        Content = panel,
                        MaxHeight = 420,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                    },
                    PrimaryButtonText = "打开 CurseForge 页面",
                    CloseButtonText = "关闭",
                    XamlRoot = root
                };
                if (await d.ShowAsync() == ContentDialogResult.Primary &&
                    !string.IsNullOrWhiteSpace(mod.WebsiteUrl))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(mod.WebsiteUrl)
                    {
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                AppData.Log("× 加载 CurseForge 项目失败：" + ex.Message);
            }
        }
    }
}

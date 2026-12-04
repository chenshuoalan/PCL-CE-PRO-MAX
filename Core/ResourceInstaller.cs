using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PceCeProMax.Core
{
    /// <summary>
    /// 资源安装统一入口：弹出「选择游戏版本 / 匹配文件」窗口，确认后下载到对应目录。
    /// 下载页列表里的「安装」按钮与资源预览页共用这里。
    /// </summary>
    public static class ResourceInstaller
    {
        private sealed class FileChoice
        {
            public string Label { get; set; } = "";
            public ModrinthFile File { get; set; } = new();
        }

        public static async Task InstallAsync(RowItem item, string mode, XamlRoot root, string? preferredVersion = null)
        {
            // 远程开关统一守卫：覆盖下载页、预览页、收藏夹等所有调用方
            var rc = RemoteConfig.Current;
            if (rc.Loaded && !rc.DownloadEnabled)
                throw new Exception("下载功能已由维护者临时关闭：" +
                    (string.IsNullOrWhiteSpace(rc.Notice) ? "请稍后再试。" : rc.Notice));

            var versions = await AppData.Core.GetModrinthProjectVersionsAsync(item.Payload, null);
            if (versions.Count == 0)
                throw new Exception("该资源没有可下载的文件。");

            var gameVersions = versions.SelectMany(v => v.GameVersions)
                .Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().ToList();
            gameVersions.Sort(new VersionComparer());
            gameVersions.Reverse();
            if (gameVersions.Count == 0) gameVersions.Add("任意");

            var file = await ChooseFileAsync(item.Title, versions, gameVersions, root, preferredVersion);
            if (file is null) return;   // 用户取消

            switch (mode)
            {
                case "modpack":
                {
                    var mp = Path.Combine(AppData.Core.Root, file.FileName);
                    AppData.Log($"下载整合包 {file.FileName} ...");
                    await AppData.Core.DownloadModrinthFileAsync(file, "");
                    await AppData.Core.InstallModpackAsync(mp);
                    try { File.Delete(mp); } catch { }
                    break;
                }
                case "mod":
                {
                    await AppData.Core.DownloadModrinthFileAsync(file, "mods");
                    // 自动补全前置：只处理 Modrinth 标记为 required 的依赖，递归安装并跳过已存在文件。
                    var targetGame = !string.IsNullOrWhiteSpace(preferredVersion) && file.GameVersions.Contains(preferredVersion)
                        ? preferredVersion
                        : file.GameVersions.FirstOrDefault();
                    var targetLoader = file.Loaders.FirstOrDefault();
                    await InstallModDependenciesAsync(file, targetGame, targetLoader, new HashSet<string>());
                    break;
                }
                case "resourcepack":
                    await AppData.Core.DownloadModrinthFileAsync(file, "resourcepacks"); break;
                case "shader":
                    await AppData.Core.DownloadModrinthFileAsync(file, "shaderpacks"); break;
                case "datapack":
                    await AppData.Core.DownloadModrinthFileAsync(file, "datapacks"); break;
                default:
                    throw new Exception("未知的资源类型：" + mode);
            }
            AppData.Log($"√ 已安装 {item.Title}（{file.FileName}，MC {string.Join("/", file.GameVersions)}）");
        }

        /// <summary>
        /// 递归安装 Mod 的 required 前置。Modrinth 的依赖可能只给 project_id，
        /// 这时按当前 MC 版本 + 加载器挑最新匹配文件；已存在的文件直接跳过。
        /// </summary>
        private static async Task InstallModDependenciesAsync(
            ModrinthFile parent, string? gameVersion, string? loader, HashSet<string> visited)
        {
            foreach (var dep in parent.Dependencies.Where(d => d.IsRequired))
            {
                var key = string.IsNullOrWhiteSpace(dep.VersionId)
                    ? "p:" + dep.ProjectId
                    : "v:" + dep.VersionId;
                if (!visited.Add(key)) continue;

                ModrinthFile? depFile = null;
                if (!string.IsNullOrWhiteSpace(dep.VersionId))
                {
                    try { depFile = await AppData.Core.GetModrinthVersionByIdAsync(dep.VersionId); }
                    catch (Exception ex) { AppData.Log($"× 读取前置 {dep.VersionId} 失败：{ex.Message}"); }
                }

                if (depFile is null && !string.IsNullOrWhiteSpace(dep.ProjectId))
                {
                    try
                    {
                        var list = await AppData.Core.GetModrinthProjectVersionsAsync(dep.ProjectId, gameVersion, loader);
                        depFile = list.FirstOrDefault();
                    }
                    catch (Exception ex) { AppData.Log($"× 搜索前置 {dep.ProjectId} 失败：{ex.Message}"); }
                }

                if (depFile is null)
                {
                    var label = string.IsNullOrWhiteSpace(dep.FileName) ? dep.ProjectId : dep.FileName;
                    AppData.Log($"× 前置 {label} 没有匹配当前游戏/加载器的文件，已跳过。");
                    continue;
                }

                var dest = Path.Combine(AppData.Core.Root, "mods", depFile.FileName);
                if (File.Exists(dest))
                {
                    AppData.Log($"前置已存在，跳过：{depFile.FileName}");
                }
                else
                {
                    AppData.Log($"自动安装前置：{depFile.FileName}");
                    try
                    {
                        await AppData.Core.DownloadModrinthFileAsync(depFile, "mods");
                    }
                    catch (Exception ex)
                    {
                        AppData.Log($"× 前置 {depFile.FileName} 下载失败：{ex.Message}");
                        continue;
                    }
                }

                await InstallModDependenciesAsync(depFile, gameVersion, loader, visited);
            }
        }

        private static async Task<ModrinthFile?> ChooseFileAsync(
            string title, List<ModrinthFile> versions, List<string> gameVersions, XamlRoot root, string? preferred)
        {
            var dialog = new ContentDialog
            {
                Title = "安装 " + title,
                PrimaryButtonText = "安装",
                CloseButtonText = "取消",
                XamlRoot = root
            };

            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = "请选择与你的游戏匹配的版本，其它版本的文件不会显示。",
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 154, 166, 200)),
                FontSize = 13
            });

            var cmbGame = new ComboBox { Header = "游戏版本", Width = 360, MinWidth = 360 };
            var cmbFile = new ComboBox { Header = "匹配的文件", Width = 460, MinWidth = 460, DisplayMemberPath = "Label" };
            foreach (var g in gameVersions) cmbGame.Items.Add(g);
            cmbGame.SelectedItem = preferred is not null && gameVersions.Contains(preferred)
                ? preferred : gameVersions[0];

            void RefreshFiles()
            {
                var gv = cmbGame.SelectedItem as string ?? "任意";
                var choices = versions
                    .Where(v => gv == "任意" || v.GameVersions.Count == 0 || v.GameVersions.Contains(gv))
                    .Select(v => new FileChoice
                    {
                        Label = string.IsNullOrWhiteSpace(v.VersionNumber)
                            ? v.VersionName + " · " + v.FileName
                            : v.VersionNumber + " · " + v.FileName,
                        File = v
                    }).ToList();
                cmbFile.ItemsSource = choices;
                if (choices.Count > 0) cmbFile.SelectedIndex = 0;
            }

            cmbGame.SelectionChanged += (_, _) => { if (cmbFile is not null) RefreshFiles(); };
            RefreshFiles();
            panel.Children.Add(cmbGame);
            panel.Children.Add(cmbFile);
            if (cmbFile.Items.Count == 0)
                panel.Children.Add(new TextBlock { Text = "该版本下没有可用文件，请换一个游戏版本。", FontSize = 12 });
            dialog.Content = panel;

            var result = await dialog.ShowAsync();
            return result == ContentDialogResult.Primary
                ? (cmbFile.SelectedItem as FileChoice)?.File
                : null;
        }

        /// <summary>按数字段比较 Minecraft 版本号（1.21 &gt; 1.9）。</summary>
        private sealed class VersionComparer : IComparer<string>
        {
            public int Compare(string? x, string? y)
            {
                if (x is null) return y is null ? 0 : -1;
                if (y is null) return 1;
                var a = Segments(x);
                var b = Segments(y);
                for (var i = 0; i < 3; i++)
                {
                    var c = a[i].CompareTo(b[i]);
                    if (c != 0) return c;
                }
                return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            }

            private static int[] Segments(string v)
            {
                var parts = v.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
                var result = new int[3];
                for (var i = 0; i < result.Length && i < parts.Length; i++)
                    result[i] = int.TryParse(parts[i], out var n) ? n : 0;
                return result;
            }
        }
    }
}

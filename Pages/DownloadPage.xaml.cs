using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PceCeProMax.Core;

namespace PceCeProMax.Pages
{
    public sealed partial class DownloadPage : Page
    {
        private List<McVersionInfo> _all = new();
        private string _mode = "mc";
        private bool _busy;
        private string _inlineLoader = "vanilla";
        private bool _rowButtonPressed;
        private bool _remoteBlocked;   // 远程配置要求关闭下载时置位，统一压制所有按钮启用逻辑

        private static readonly string[] PopularMC =
            { "1.21.1", "1.21", "1.20.1", "1.20.4", "1.19.2", "1.18.2", "1.16.5", "1.12.2", "1.8.9", "1.7.10" };

        public DownloadPage()
        {
            InitializeComponent();
            AppData.Core.Progress = p => SetProgress(p);
            AppData.LogAppended += OnLog;
            SetMode("mc");
            _ = LoadVanillaAsync();

            // 拉取维护者在 GitHub 上设置的远程开关；回调里只更新 UI，绝不在拉取失败时禁用功能
            RemoteConfig.EnsureFetched(_ => DispatcherQueue.TryEnqueue(ApplyRemoteState));
            // 每次进下载页再兜底刷新一次（20 秒节流）：维护者改完开关后用户不必重启
            RemoteConfig.RefreshIfStale(TimeSpan.FromSeconds(20), _ => DispatcherQueue.TryEnqueue(ApplyRemoteState));
            ApplyRemoteState();
        }

        // ================= 远程下载开关 =================

        /// <summary>是否允许执行下载/安装。关闭时弹出提示并阻止所有下载入口。</summary>
        private bool DownloadAllowed()
        {
            var s = RemoteConfig.Current;
            if (s.Loaded && !s.DownloadEnabled)
            {
                AppData.Log("[远程开关] 下载已被维护者关闭：" + (string.IsNullOrWhiteSpace(s.Notice) ? "请稍后再试。" : s.Notice));
                _ = ShowRemoteBlockedAsync(s);
                return false;
            }
            return true;
        }

        private async Task ShowRemoteBlockedAsync(RemoteConfig.State s)
        {
            try
            {
                var msg = string.IsNullOrWhiteSpace(s.Notice)
                    ? "维护者已临时关闭下载功能，请稍后再试。"
                    : s.Notice;
                var d = new ContentDialog
                {
                    Title = "下载功能已关闭",
                    Content = msg + "\n\n（该状态由远程配置控制，点下载页的「重新检查」可刷新）",
                    CloseButtonText = "知道了",
                    XamlRoot = XamlRoot
                };
                await d.ShowAsync();
            }
            catch { }
        }

        /// <summary>统一的按钮启用入口：远程关闭时压制所有启用请求，避免被异步加载逻辑重新点亮。</summary>
        private void SetDlEnabled(bool value, bool startDownload = false)
        {
            var b = startDownload ? BtnStartDownload : BtnDownload;
            if (b is not null) b.IsEnabled = value && !_remoteBlocked;
        }

        /// <summary>把远程状态反映到界面：公告横幅 + 禁用所有下载/安装按钮。</summary>
        private void ApplyRemoteState()
        {
            var s = RemoteConfig.Current;
            bool blocked = s.Loaded && !s.DownloadEnabled;
            _remoteBlocked = blocked;
            RemoteNoticeBar.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
            if (blocked)
                RemoteNoticeText.Text = string.IsNullOrWhiteSpace(s.Notice)
                    ? "维护者已临时关闭下载功能，请稍后再试。"
                    : s.Notice;

            // 所有下载入口统一禁用（列表内的安装按钮通过 DownloadAllowed 拦截）
            SetDlEnabled(ListVersions.SelectedItems.Count > 0);
            SetDlEnabled(false, startDownload: true);
            BtnSearch.IsEnabled = !blocked;
            if (blocked)
                TxtStatus.Text = "下载功能已由维护者关闭";
        }

        private async void RemoteRefreshBtn_Click(object sender, RoutedEventArgs e)
        {
            RemoteRefreshBtn.IsEnabled = false;
            TxtStatus.Text = "正在重新检查远程配置…";
            try
            {
                await RemoteConfig.RefreshAsync();
                ApplyRemoteState();
                var s = RemoteConfig.Current;
                TxtStatus.Text = s.Loaded
                    ? $"远程配置 rev {s.Rev}：下载" + (s.DownloadEnabled ? "已开启" : "已关闭")
                    : "无法读取远程配置，保持默认（允许下载）";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "检查失败：" + ex.Message;
                ApplyRemoteState();
            }
            finally { RemoteRefreshBtn.IsEnabled = true; }
        }

        // ================= 模式管理 =================

        private bool IsVanillaMode => _mode == "mc";
        private bool IsSearchMode => _mode is "mod" or "modpack" or "datapack" or "resourcepack" or "shader";
        private bool IsLoaderMode => _mode is "fabric" or "legacyfabric" or "forge" or "optifine" or "neoforge";
        private bool IsResourceMode => IsSearchMode || _mode == "favorites";
        private bool IsLocalMode => _mode is "world" or "favorites";

        private string GameVer => CmbGameVer.SelectedItem as string ?? "";

        private bool IsCurseForgeSource => CmbResSource?.SelectedIndex == 1;

        private void UpdateSearchPlaceholder()
        {
            TxtSearch.PlaceholderText = _mode switch
            {
                "mc" => "搜索游戏版本…",
                "mod" => IsCurseForgeSource
                    ? (CurseForgeService.HasKey ? "搜索 CurseForge 模组…" : "搜索热门模组，或粘贴 CurseForge 链接 / 项目 ID…")
                    : "搜索 Modrinth 模组…",
                "modpack" => "搜索 Modrinth 整合包…",
                "datapack" => "搜索 Modrinth 数据包…",
                "resourcepack" => "搜索 Modrinth 资源包…",
                "shader" => "搜索 Modrinth 光影包…",
                "world" => "输入关键词打开 Planet Minecraft 搜索…",
                "favorites" => "输入关键词过滤收藏…",
                _ => "过滤当前列表…"
            };
        }

        private void SetMode(string mode)
        {
            _mode = mode;
            // 控件可见性
            CmbFilter.Visibility = IsVanillaMode ? Visibility.Visible : Visibility.Collapsed;
            CmbLoader.Visibility = _mode is "mod" or "datapack" ? Visibility.Visible : Visibility.Collapsed;
            CmbGameVer.Visibility = IsSearchMode || IsLoaderMode ? Visibility.Visible : Visibility.Collapsed;
            CmbSort.Visibility = IsLocalMode ? Visibility.Collapsed : Visibility.Visible;
            CmbSource.Visibility = IsLocalMode ? Visibility.Collapsed : Visibility.Visible;
            CmbResSource.Visibility = _mode == "mod" ? Visibility.Visible : Visibility.Collapsed;
            BtnRefresh.Visibility = IsLocalMode ? Visibility.Collapsed : Visibility.Visible;
            if (VersionInstallPanel is not null && !IsVanillaMode)
                VersionInstallPanel.Visibility = Visibility.Collapsed;

            // 列表模板：资源模式带收藏按钮，收藏夹带移除按钮
            ListVersions.ItemTemplate = mode switch
            {
                "favorites" => (DataTemplate)Resources["FavoritesTemplate"],
                "world" or "mod" or "modpack" or "datapack" or "resourcepack" or "shader"
                    => (DataTemplate)Resources["ResourceTemplate"],
                _ => (DataTemplate)Resources["BasicTemplate"]
            };

            // 游戏版本下拉
            var keep = CmbGameVer.SelectedItem as string;
            var versions = new List<string>();
            if (IsSearchMode) versions.Add("任意");
            var installed = AppData.Core.GetInstalledVersions()
                .Where(v => v.StartsWith("1.") && !v.Contains("fabric") && !v.Contains("forge") && !v.Contains("neoforge"))
                .ToList();
            foreach (var v in PopularMC)
                if (!versions.Contains(v)) versions.Add(v);
            foreach (var v in installed)
                if (!versions.Contains(v)) versions.Insert(1, v);
            CmbGameVer.ItemsSource = versions;
            if (keep is not null && versions.Contains(keep))
                CmbGameVer.SelectedItem = keep;
            else
                CmbGameVer.SelectedIndex = 0;

            // 搜索框与按钮
            UpdateSearchPlaceholder();
            BtnDownload.Content = _mode switch
            {
                "mc" => "下载所选版本",
                "fabric" or "legacyfabric" => "安装所选 Fabric",
                "forge" => "安装所选 Forge",
                "optifine" => "安装所选 OptiFine",
                "neoforge" => "安装所选 NeoForge",
                "modpack" => "下载并安装整合包",
                "world" => "打开世界页面",
                "favorites" => "下载所选收藏",
                _ => "下载到游戏目录"
            };
        }

        // ================= 日志 / 进度 =================

        private void OnLog(string s)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (TxtLog is null) return;
                TxtLog.Text = string.Join("\n", (TxtLog.Text + "\n" + s).Split('\n').TakeLast(4));
            });
        }

        private void SetProgress(double? p)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (Pb is null || Ring is null) return;
                if (p is null) { Pb.IsIndeterminate = true; Ring.IsActive = true; }
                else { Pb.IsIndeterminate = false; Pb.Value = p.Value; Ring.IsActive = false; }
            });
        }

        // ================= 列表加载 =================

        private async Task LoadVanillaAsync()
        {
            if (_busy) return;
            _busy = true;
            SetDlEnabled(false);
            Ring.IsActive = true;
            TxtStatus.Text = "正在获取版本列表…";
            SetProgress(null);
            try
            {
                _all = await AppData.Core.GetRemoteVersionsAsync();
                if (_mode != "mc") return;   // 用户已切到其它分类，放弃渲染版本列表
                ApplyVanillaFilter();
                TxtStatus.Text = $"共 {_all.Count} 个版本";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "";
                AppData.Log("× " + ex.Message);
            }
            finally
            {
                _busy = false;
                if (ListVersions is not null)
                {
                    SetDlEnabled(ListVersions.SelectedItems.Count > 0);
                    Ring.IsActive = false;
                    SetProgress(0);
                }
                // 启动时的版本列表加载期间用户可能已切换到资源分类，完成后自动补载
                if (IsSearchMode) _ = LoadCurrentListAsync();
            }
        }

        private async Task LoadCurrentListAsync()
        {
            if (_busy) return;
            _busy = true;
            SetDlEnabled(false);
            Ring.IsActive = true;
            TxtStatus.Text = "正在获取列表…";
            SetProgress(null);
            try
            {
                List<RowItem> rows;
                switch (_mode)
                {
                    case "fabric": rows = await AppData.Core.GetFabricLoadersAsync(GameVer); break;
                    case "legacyfabric": rows = await AppData.Core.GetFabricLoadersAsync(GameVer, legacy: true); break;
                    case "forge": rows = await AppData.Core.GetForgeVersionsAsync(GameVer); break;
                    case "optifine": rows = await AppData.Core.GetOptiFineVersionsAsync(GameVer); break;
                    case "neoforge":
                        var gv = GameVer;
                        rows = await AppData.Core.GetNeoForgeVersionsAsync(gv.Length > 0 ? gv : null); break;
                    default:
                        if (IsCurseForgeSource)
                        {
                            var mods = await CurseForgeService.SearchAsync(
                                TxtSearch.Text.Trim(), _mode, GameVer, GetLoaderTag());
                            rows = mods.Select(m => new RowItem
                            {
                                Title = m.Name,
                                Sub = m.Summary,
                                Tag = m.Downloads >= 10000 ? $"{m.Downloads / 10000}万下载" : "CurseForge",
                                Payload = m.Id > 0 ? m.Id.ToString() : m.Slug,
                                IconUrl = m.LogoUrl,
                                ItemType = m.Type,
                                Source = "curseforge",
                                DownloadsRaw = m.Downloads
                            }).ToList();
                        }
                        else
                        {
                            var hits = await AppData.Core.SearchModrinthAsync(
                                TxtSearch.Text.Trim(), _mode, GameVer, GetLoaderTag());
                            rows = hits.Select(h => new RowItem
                            {
                                Title = h.Title,
                                Sub = h.Description,
                                Tag = h.Downloads >= 10000 ? $"{h.Downloads / 10000}万下载" : $"{h.Downloads}下载",
                                Payload = h.ProjectId,
                                IconUrl = h.IconUrl,
                                ItemType = h.ProjectType,
                                DownloadsRaw = h.Downloads
                            }).ToList();
                        }
                        break;
                }
                if (CmbSort.SelectedIndex == 1) rows.Reverse();
                ListVersions.ItemsSource = rows;
                TxtStatus.Text = $"共 {rows.Count} 个条目";
            }
            catch (CurseForgeKeyRequiredException ex)
            {
                TxtStatus.Text = "";
                await ShowCurseForgeKeyDialogAsync(ex.Message);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "";
                AppData.Log("× 获取列表失败：" + ex.Message);
            }
            finally
            {
                _busy = false;
                if (ListVersions is not null)
                {
                    SetDlEnabled(ListVersions.SelectedItems.Count > 0);
                    Ring.IsActive = false;
                    SetProgress(0);
                }
            }
        }

        private string GetLoaderTag()
        {
            var item = CmbLoader.SelectedItem as ComboBoxItem;
            var tag = item?.Tag as string ?? "any";
            return tag == "any" ? "" : tag;
        }

        // ================= 收藏夹 =================

        private void LoadFavoritesList()
        {
            var favs = Favorites.All;
            var query = TxtSearch.Text.Trim();
            var rows = favs
                .Where(f => query.Length == 0 || f.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || f.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(f => new RowItem
                {
                    Title = f.Title,
                    Sub = f.Description,
                    Tag = TypeCn(f.ProjectType) + (f.Downloads >= 10000 ? $" · {f.Downloads / 10000}万下载" : $" · {f.Downloads}下载"),
                    Payload = f.ProjectId,
                    IconUrl = f.IconUrl,
                    ItemType = f.ProjectType,
                    Source = f.Source,
                    DownloadsRaw = f.Downloads
                }).ToList();
            ListVersions.ItemsSource = rows;
            TxtStatus.Text = rows.Count == 0
                ? "收藏夹是空的：在模组/光影/资源包等列表里点击「收藏」即可加入"
                : $"共 {rows.Count} 个收藏，选中后点「下载所选收藏」";
            SetDlEnabled(rows.Count > 0);
        }

        private static string TypeCn(string t) => t switch
        {
            "mod" => "模组",
            "modpack" => "整合包",
            "datapack" => "数据包",
            "resourcepack" => "资源包",
            "shader" => "光影包",
            _ => t
        };

        private void BtnFav_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not RowItem it) return;
            if (_mode == "favorites")
            {
                Favorites.Remove(it.Payload);
                AppData.Log("已从收藏夹移除：" + it.Title);
                LoadFavoritesList();
                return;
            }
            var added = Favorites.Toggle(new FavItem
            {
                ProjectId = it.Payload,
                Title = it.Title,
                Description = it.Sub,
                Downloads = it.DownloadsRaw,
                ProjectType = it.ItemType,
                IconUrl = it.IconUrl,
                Source = it.Source
            });
            AppData.Log(added ? "★ 已收藏：" + it.Title : "已取消收藏：" + it.Title);
            if (sender is Button btn)
            {
                var sp = btn.Content as StackPanel;
                var txt = sp?.Children.OfType<TextBlock>().FirstOrDefault();
                var icon = sp?.Children.OfType<FontIcon>().FirstOrDefault();
                if (txt is not null) txt.Text = added ? "已收藏" : "收藏";
                if (icon is not null) icon.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    added ? Microsoft.UI.Colors.Tomato
                          : Windows.UI.Color.FromArgb(255, 255, 201, 102));
            }
        }

        // ================= 世界模板 =================

        /// <summary>精选世界模板：点击「打开世界页面」跳转 Planet Minecraft 搜索下载。Icon = Assets\worlds 下官方预览图。</summary>
        private static (string Title, string Desc, string Cat, string Author, string Icon)[] Worlds =
        {
            ("Parkour Paradise 3", "超大型跑酷地图：彩虹关卡 + 隐藏彩蛋，跑酷爱好者的天堂", "跑酷", "Hielke Maps", "parkour_paradise_3.jpg"),
            ("One Block SkyBlock", "只有一个方块的空岛生存：挖掘方块随机变化，无限挑战", "生存", "IJAMinecraft", "one_block.png"),
            ("The Dropper", "经典掉落解谜：从高空坠落穿过关卡，落地即死", "解谜", "Bigre", "dropper.jpg"),
            ("Terra Swoop Force", "喷射飞行冒险：滑翔穿越洞穴与火山，视觉震撼", "冒险", "Noxcrew", "terra_swoop.jpg"),
            ("Herobrine's Mansion", "Hypixel 经典 RPG：史诗 Boss 战与丰富剧情", "RPG", "Hypixel", "herobrine_mansion.jpg"),
            ("Biome Box", "群系方块挑战：每个格子一个群系，收集全部资源", "挑战", "Razzleberries", "biome_box.jpg"),
            ("Find the Button: Biome Edition", "全群系找按钮：观察力大考验，风景绝美", "解谜", "社区经典", "find_button.jpg"),
            ("The Orphanage", "恐怖冒险地图：探索废弃孤儿院，胆小勿入", "恐怖", "REMO", "orphanage.jpg"),
            ("SkyBlock Classic", "初代空岛生存：从一个箱子与一座岛开始", "生存", "noobcrew", "skyblock_classic.png"),
            ("Rage Parkour", "高难度跑酷：手速与心态的双重考验", "跑酷", "Ptychus", "rage_parkour.jpg"),
            ("Funland 3", "超大型游乐园地图：过山车、游戏厅、密室一应俱全", "观光", "superpish", "funland_3.png"),
            ("Escape Room", "官方密室逃脱：多主题解谜关卡，脑洞大开", "解谜", "RareLoot", "diverse_escapes.jpg"),
        };

        private void LoadWorldList()
        {
            var rows = Worlds.Select(w => new RowItem
            {
                Title = w.Title,
                Sub = $"{w.Author} · {w.Desc}（选中后点「打开世界页面」获取下载）",
                Tag = w.Cat,
                Payload = "https://www.planetminecraft.com/projects/?q=" + Uri.EscapeDataString(w.Title),
                IconUrl = string.IsNullOrEmpty(w.Icon)
                    ? ""
                    : "ms-appx:///Assets/worlds/" + w.Icon
            }).ToList();
            ListVersions.ItemsSource = rows;
            TxtStatus.Text = $"精选 {rows.Count} 个世界模板 · 也可在上方输入关键词回车搜索更多";
            SetDlEnabled(ListVersions.SelectedItems.Count > 0);
        }

        private string Filter => (CmbFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "release";

        private void ApplyVanillaFilter()
        {
            // 关键防护：XAML 解析期间字段尚未装配完时直接返回
            if (ListVersions is null || TxtSearch is null) return;
            var f = Filter;
            var q = TxtSearch.Text.Trim();
            IEnumerable<McVersionInfo> vs = _all;
            if (f == "old")
                vs = vs.Where(v => v.Type.StartsWith("old"));
            else if (f != "all")
                vs = vs.Where(v => v.Type == f);
            if (q.Length > 0)
                vs = vs.Where(v => v.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
            var rows = vs.Take(400).Select(v => new RowItem
            {
                Title = v.Id,
                Sub = "发布于 " + v.ReleaseTime,
                Tag = v.Type
            }).ToList();
            ListVersions.ItemsSource = rows;
        }

        // ================= 事件 =================

        /// <summary>供外部跳转（实例设置「修改」）切换分类。</summary>
        public void SwitchToCategory(string tag)
        {
            var btn = new Button { Tag = tag switch
            {
                "forge" => "install_forge",
                "fabric" => "install_fabric",
                "neoforge" => "install_neoforge",
                "optifine" => "install_optifine",
                "vanilla" or "mc" => "install_mc",
                _ => tag   // 中文分类名（模组/光影包/整合包等）直接透传
            } };
            BtnCat_Click(btn, new RoutedEventArgs());
        }

        private void BtnCat_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not string tag) return;
            switch (tag)
            {
                case "本体": case "install_mc":
                    SetMode("mc");
                    if (_all.Count > 0) { ApplyVanillaFilter(); TxtStatus.Text = $"共 {_all.Count} 个版本"; }
                    else _ = LoadVanillaAsync();
                    break;
                case "模组": SetMode("mod"); _ = LoadCurrentListAsync(); break;
                case "整合包": SetMode("modpack"); _ = LoadCurrentListAsync(); break;
                case "数据包": SetMode("datapack"); _ = LoadCurrentListAsync(); break;
                case "资源包": SetMode("resourcepack"); _ = LoadCurrentListAsync(); break;
                case "光影包": SetMode("shader"); _ = LoadCurrentListAsync(); break;
                case "世界": SetMode("world"); LoadWorldList(); break;
                case "收藏夹": SetMode("favorites"); LoadFavoritesList(); break;
                case "install_fabric": SetMode("fabric"); _ = LoadCurrentListAsync(); break;
                case "install_legacyfabric": SetMode("legacyfabric"); _ = LoadCurrentListAsync(); break;
                case "install_forge": SetMode("forge"); _ = LoadCurrentListAsync(); break;
                case "install_neoforge": SetMode("neoforge"); _ = LoadCurrentListAsync(); break;
                case "install_optifine": SetMode("optifine"); _ = LoadCurrentListAsync(); break;
                default:
                    TxtStatus.Text = "「" + tag.Replace("install_", "") + "」暂不支持，敬请期待。";
                    ListVersions.ItemsSource = new List<RowItem>();
                    break;
            }
        }

        private void CmbFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsVanillaMode) ApplyVanillaFilter();
        }

        private void CmbGameVer_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaderMode || IsSearchMode) _ = LoadCurrentListAsync();
        }

        private void CmbLoader_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsSearchMode) _ = LoadCurrentListAsync();
        }

        private void CmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListVersions is null) return;
            if (IsVanillaMode) ApplyVanillaFilter();
            else if (IsLoaderMode || IsSearchMode) _ = LoadCurrentListAsync();
        }

        private void CmbSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbSource is null) return;
            AppData.Settings.UseMirror = (CmbSource.SelectedItem as ComboBoxItem)?.Content as string != "来源：官方";
            AppData.Settings.Save();
            AppData.Log("下载源：" + (AppData.Settings.UseMirror ? "BMCLAPI 镜像优先" : "官方源"));
        }

        private void CmbResSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbResSource is null) return;
            UpdateSearchPlaceholder();
            if (_mode == "mod")
            {
                AppData.Log("资源来源：" + (IsCurseForgeSource ? "CurseForge" : "Modrinth"));
                _ = LoadCurrentListAsync();
            }
        }

        private async Task ShowCurseForgeKeyDialogAsync(string message)
        {
            try
            {
                var d = new ContentDialog
                {
                    Title = "CurseForge 需要 API Key",
                    Content = message + "\n\n免费申请：https://console.curseforge.com/\n申请后把 Key 填到「设置 → CurseForge」即可搜索全量模组。",
                    PrimaryButtonText = "去设置",
                    CloseButtonText = "知道了",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = XamlRoot
                };
                if (await d.ShowAsync() == ContentDialogResult.Primary)
                    AppData.Win.SelectNav("settings");
            }
            catch { }
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            if (IsVanillaMode) _ = LoadVanillaAsync();
            else _ = LoadCurrentListAsync();
        }

        private void BtnSearch_Click(object sender, RoutedEventArgs e) => DoSearch();

        private void TxtSearch_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter) DoSearch();
        }

        private void DoSearch()
        {
            if (ListVersions is null) return;
            if (_mode == "world")
            {
                var q = TxtSearch.Text.Trim();
                if (q.Length > 0)
                    OpenUrl("https://www.planetminecraft.com/projects/?q=" + Uri.EscapeDataString(q));
                else
                    LoadWorldList();
                return;
            }
            if (_mode == "favorites") { LoadFavoritesList(); return; }
            if (IsVanillaMode) ApplyVanillaFilter();
            else if (IsSearchMode) _ = LoadCurrentListAsync();
            else if (IsLoaderMode)
            {
                // 本地过滤标题
                if (ListVersions.ItemsSource is List<RowItem> rows)
                {
                    var q = TxtSearch.Text.Trim();
                    ListVersions.ItemsSource = q.Length == 0
                        ? rows
                        : rows.Where(r => r.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
                }
            }
        }

        private void OpenUrl(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                AppData.Log("已在浏览器打开：" + url);
            }
            catch (Exception ex) { AppData.Log("× 打开网页失败：" + ex.Message); }
        }

        private async void ListVersions_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (_rowButtonPressed) return;
            await InstallSelectedAsync();
        }

        private async void BtnDownload_Click(object sender, RoutedEventArgs e) => await InstallSelectedAsync();

        // ================= 选中版本后的加载器安装条 =================

        private void ListVersions_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListVersions is null || VersionInstallPanel is null) return;
            VersionInstallPanel.Visibility = IsVanillaMode && ListVersions.SelectedItem is RowItem
                ? Visibility.Visible : Visibility.Collapsed;
            UpdateInlineLoaderUI();

            // 选中项变化时必须重新计算按钮可用性：
            // 之前只更新加载器安装条，导致「下载所选版本」在选中后依然是灰的，
            // 用户以为下载功能坏了。
            bool hasSelection = ListVersions.SelectedItems.Count > 0;
            SetDlEnabled(hasSelection);
            SetDlEnabled(hasSelection, startDownload: true);
        }

        private void BtnInlineLoader_Click(object sender, RoutedEventArgs e)
        {
            var tag = (sender as Button)?.Tag as string;
            if (string.IsNullOrWhiteSpace(tag)) return;
            _inlineLoader = tag;
            UpdateInlineLoaderUI();
        }

        private void UpdateInlineLoaderUI()
        {
            var chips = new[] { BtnLoaderVanilla, BtnLoaderFabric, BtnLoaderForge,
                                BtnLoaderNeoForge, BtnLoaderOptiFine, BtnLoaderLegacyFabric };
            foreach (var btn in chips)
            {
                if (btn is null) continue;
                var active = btn.Tag as string == _inlineLoader;
                btn.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    active ? Windows.UI.Color.FromArgb(255, 91, 108, 219)
                           : Windows.UI.Color.FromArgb(60, 34, 42, 72));
                btn.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    active ? Windows.UI.Color.FromArgb(255, 255, 255, 255)
                           : Windows.UI.Color.FromArgb(255, 201, 211, 236));
            }
        }

        private async void BtnStartDownload_Click(object sender, RoutedEventArgs e)
        {
            await InstallVersionWithLoaderAsync();
        }

        /// <summary>原版 + 所选加载器一键安装（加载器取该 MC 版本的最新稳定版）。</summary>
        private async Task InstallVersionWithLoaderAsync()
        {
            if (!DownloadAllowed()) return;
            if (_busy || ListVersions is null) return;
            if (ListVersions.SelectedItem is not RowItem item)
            {
                TxtStatus.Text = "请先选择一个游戏版本。";
                return;
            }
            var version = _all.FirstOrDefault(x => x.Id == item.Title);
            if (version is null)
            {
                TxtStatus.Text = "版本数据未找到，请刷新列表。";
                return;
            }

            _busy = true;
            SetDlEnabled(false, startDownload: true);
            TxtStatus.Text = $"正在安装 {version.Id}（{_inlineLoader}）…";
            SetProgress(null);
            try
            {
                await AppData.Core.InstallAsync(version);
                switch (_inlineLoader)
                {
                    case "fabric":
                        await AppData.Core.InstallFabricAsync(version.Id, "latest"); break;
                    case "legacyfabric":
                        await AppData.Core.InstallFabricAsync(version.Id, "latest", legacy: true); break;
                    case "forge":
                    {
                        var rows = await AppData.Core.GetForgeVersionsAsync(version.Id);
                        var first = rows.FirstOrDefault() ?? throw new Exception("该版本暂未提供 Forge 安装包。");
                        var ver = first.Title.StartsWith("Forge ") ? first.Title["Forge ".Length..] : first.Title;
                        await AppData.Core.InstallForgeAsync(version.Id, ver, string.IsNullOrWhiteSpace(first.Payload) ? null : first.Payload);
                        break;
                    }
                    case "neoforge":
                    {
                        var rows = await AppData.Core.GetNeoForgeVersionsAsync(version.Id);
                        var first = rows.FirstOrDefault() ?? throw new Exception("该版本暂未提供 NeoForge 安装包。");
                        await AppData.Core.InstallNeoForgeAsync(first.Payload);
                        break;
                    }
                    case "optifine":
                    {
                        var rows = await AppData.Core.GetOptiFineVersionsAsync(version.Id);
                        var first = rows.FirstOrDefault() ?? throw new Exception("该版本暂未提供 OptiFine 安装包。");
                        var parts = first.Title.Split(' ');
                        var type = parts.Length > 2 ? string.Join('_', parts[1..^1]) : "HD_U";
                        var patch = parts.Length > 2 ? parts[^1] : "";
                        await AppData.Core.InstallOptiFineAsync(version.Id, type, patch, first.Payload);
                        break;
                    }
                }
                TxtStatus.Text = $"{version.Id}（{_inlineLoader}）安装完成";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "";
                AppData.Log("× 安装失败：" + ex.Message);
            }
            finally
            {
                _busy = false;
                SetDlEnabled(true, startDownload: true);
                SetProgress(0);
            }
        }

        // ================= 资源预览 / 安装 =================

        private void ListVersions_PointerPressed(object sender, PointerRoutedEventArgs e)
            => _rowButtonPressed = e.OriginalSource is Button;

        private void ListVersions_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (_rowButtonPressed || e.ClickedItem is not RowItem item) return;
            if (IsSearchMode || _mode == "favorites") OpenPreview(item);
        }

        private void BtnPreview_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is RowItem item) OpenPreview(item);
        }

        private void OpenPreview(RowItem item)
        {
            if (string.IsNullOrWhiteSpace(item.Payload)) return;
            if (item.Source == "curseforge")
            {
                _ = CurseForgeInstaller.ShowPreviewAsync(item, string.IsNullOrWhiteSpace(item.ItemType) ? "mod" : item.ItemType, XamlRoot);
                return;
            }
            AppData.Win.SelectNav("resourcedetail", item);
        }

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not RowItem item) return;
            if (_busy) return;
            if (!DownloadAllowed()) return;   // 远程开关：列表内「安装」按钮同样拦截
            _busy = true;
            SetDlEnabled(false);
            TxtStatus.Text = "正在准备安装 " + item.Title + " …";
            try
            {
                var mode = _mode == "favorites" ? item.ItemType : _mode;
                await InstallResourceSmartAsync(item, mode);
                TxtStatus.Text = item.Title + " 安装完成";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "";
                AppData.Log("× " + ex.Message);
            }
            finally
            {
                _busy = false;
                SetDlEnabled(true);
            }
        }

        // ================= 安装 =================

        private async Task InstallSelectedAsync()
        {
            if (_busy || ListVersions is null) return;
            if (!DownloadAllowed()) return;   // 远程开关：即使绕过按钮也能拦下并给出友好提示
            if (ListVersions.SelectedItem is not RowItem item)
            {
                AppData.Log("请先在列表中选择一个条目（双击可直接下载）。");
                return;
            }

            _busy = true;
            SetDlEnabled(false);
            SetProgress(null);
            TxtStatus.Text = "正在处理 " + item.Title + " …";
            try
            {
                switch (_mode)
                {
                    case "world":
                        if (item.Payload.StartsWith("http"))
                        {
                            OpenUrl(item.Payload);
                            TxtStatus.Text = "已在浏览器打开「" + item.Title + "」页面";
                        }
                        break;
                    case "favorites":
                    {
                        if (string.IsNullOrEmpty(item.ItemType))
                            throw new Exception("收藏数据缺少类型信息，请移除后重新收藏。");
                        await InstallResourceAsync(item, item.ItemType);
                        TxtStatus.Text = item.Title + " 下载完成";
                        break;
                    }
                    case "mc":
                    {
                        var v = _all.FirstOrDefault(x => x.Id == item.Title)
                                ?? throw new Exception("版本数据未找到，请刷新列表。");
                        await AppData.Core.InstallAsync(v);
                        TxtStatus.Text = v.Id + " 安装完成";
                        break;
                    }
                    case "fabric":
                        await AppData.Core.InstallFabricAsync(GameVer, item.Payload);
                        TxtStatus.Text = item.Title + " 安装完成";
                        break;
                    case "legacyfabric":
                        await AppData.Core.InstallFabricAsync(GameVer, item.Payload, legacy: true);
                        TxtStatus.Text = item.Title + " 安装完成";
                        break;
                    case "forge":
                    {
                        // GetForgeVersionsAsync：Title = "Forge {版本}"，Payload = installer SHA1
                        var ver = item.Title.StartsWith("Forge ") ? item.Title["Forge ".Length..] : item.Title;
                        await AppData.Core.InstallForgeAsync(GameVer, ver, item.Payload);
                        TxtStatus.Text = item.Title + " 安装完成";
                        break;
                    }
                    case "optifine":
                    {
                        // Title 形如 "OptiFine HD U I5" → type=HD_U，patch=I5
                        var parts = item.Title.Split(' ');
                        var type = parts.Length > 2 ? string.Join('_', parts[1..^1]) : "HD_U";
                        var patch = parts.Length > 2 ? parts[^1] : "";
                        await AppData.Core.InstallOptiFineAsync(GameVer, type, patch, item.Payload);
                        TxtStatus.Text = item.Title + " 安装器已下载";
                        break;
                    }
                    case "neoforge":
                        await AppData.Core.InstallNeoForgeAsync(item.Payload);
                        TxtStatus.Text = item.Title + " 安装完成";
                        break;
                    default:
                        await InstallResourceAsync(item);
                        TxtStatus.Text = item.Title + " 下载完成";
                        break;
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "";
                AppData.Log("× " + ex.Message);
            }
            finally
            {
                _busy = false;
                SetDlEnabled(true);
                SetProgress(0);
            }
        }

        private async Task InstallResourceAsync(RowItem item, string? modeOverride = null)
        {
            var mode = modeOverride ?? _mode;
            await InstallResourceSmartAsync(item, mode);
        }

        /// <summary>按来源分发：CurseForge 走 cfwidget/官方 API，其余走 Modrinth。</summary>
        private async Task InstallResourceSmartAsync(RowItem item, string mode)
        {
            var preferred = GameVer is "任意" or "" ? null : GameVer;
            if (item.Source == "curseforge")
            {
                await CurseForgeInstaller.InstallAsync(item, mode, XamlRoot, preferred, GetLoaderTag());
            }
            else
            {
                await ResourceInstaller.InstallAsync(item, mode, XamlRoot, preferred);
            }
        }
    }
}

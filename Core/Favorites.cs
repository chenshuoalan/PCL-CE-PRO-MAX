using System.Text.Json;

namespace PceCeProMax.Core
{
    /// <summary>收藏条目（Modrinth 资源）。</summary>
    public sealed class FavItem
    {
        public string ProjectId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public long Downloads { get; set; }
        public string ProjectType { get; set; } = "";
        public string IconUrl { get; set; } = "";
        /// <summary>资源来源：空/Modrinth 或 curseforge。</summary>
        public string Source { get; set; } = "";
        public string DateFavorited { get; set; } = "";
    }

    /// <summary>本地收藏夹：用户点过"收藏"的 Modrinth 资源，持久化到 favorites.json。</summary>
    public static class Favorites
    {
        private static List<FavItem>? _cache;
        private static readonly object _lock = new();

        private static string Path => System.IO.Path.Combine(AppSettings.AppDir, "favorites.json");

        public static List<FavItem> All
        {
            get
            {
                lock (_lock)
                {
                    if (_cache is null) Load();
                    return _cache!.ToList();
                }
            }
        }

        public static bool Contains(string projectId)
        {
            lock (_lock) { if (_cache is null) Load(); return _cache!.Any(f => f.ProjectId == projectId); }
        }

        public static bool Add(FavItem item)
        {
            lock (_lock)
            {
                if (_cache is null) Load();
                var cache = _cache ?? new List<FavItem>();
                if (cache.Any(f => f.ProjectId == item.ProjectId)) return false;
                item.DateFavorited = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                cache.Add(item);
                _cache = cache;
                Save();
                return true;
            }
        }

        public static bool Remove(string projectId)
        {
            lock (_lock)
            {
                if (_cache is null) Load();
                var n = _cache!.RemoveAll(f => f.ProjectId == projectId);
                if (n > 0) Save();
                return n > 0;
            }
        }

        /// <summary>切换收藏状态；返回 true 表示当前已收藏。</summary>
        public static bool Toggle(FavItem item)
        {
            lock (_lock)
            {
                if (_cache is null) Load();
                if (_cache!.Any(f => f.ProjectId == item.ProjectId))
                {
                    Remove(item.ProjectId);
                    return false;
                }
                return Add(item);
            }
        }

        private static void Load()
        {
            try
            {
                if (File.Exists(Path))
                {
                    _cache = JsonSerializer.Deserialize<List<FavItem>>(File.ReadAllText(Path)) ?? new();
                    return;
                }
            }
            catch { }
            _cache = new();
        }

        private static void Save()
        {
            try
            {
                File.WriteAllText(Path, JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}

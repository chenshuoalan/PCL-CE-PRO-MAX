using System.Text.Json;

namespace PceCeProMax.Core
{
    // ===== Minecraft 版本 JSON 数据模型（仅保留启动器需要的字段） =====

    public sealed class VersionJson
    {
        public string Id { get; set; } = "";
        public string? Type { get; set; }
        public string? MainClass { get; set; }
        public string? InheritsFrom { get; set; }
        public string? MinecraftArguments { get; set; }
        public ArgumentsInfo? Arguments { get; set; }
        public AssetIndexRef? AssetIndex { get; set; }
        public Dictionary<string, DownloadRef>? Downloads { get; set; }
        public List<LibraryInfo>? Libraries { get; set; }
        public JavaVersionInfo? JavaVersion { get; set; }
    }

    public sealed class ArgumentsInfo
    {
        public List<JsonElement>? Game { get; set; }
        public List<JsonElement>? Jvm { get; set; }
    }

    public sealed class AssetIndexRef
    {
        public string Id { get; set; } = "";
        public string Url { get; set; } = "";
        public long Size { get; set; }
    }

    public sealed class DownloadRef
    {
        public string Url { get; set; } = "";
        public string? Sha1 { get; set; }
        public long Size { get; set; }
        public string? Path { get; set; }
    }

    public sealed class LibraryInfo
    {
        public string? Name { get; set; }
        public string? Url { get; set; }
        public string? Sha1 { get; set; }
        /// <summary>原始 downloads 节点：可能是 artifact，也可能是旧版的 classifiers（natives）。</summary>
        public Dictionary<string, JsonElement>? Downloads { get; set; }
        public List<RuleInfo>? Rules { get; set; }
        public NativesInfo? Natives { get; set; }

        private static readonly JsonSerializerOptions _opt = new() { PropertyNameCaseInsensitive = true };

        /// <summary>downloads.artifact —— 普通库 jar。</summary>
        public DownloadRef? Artifact
        {
            get
            {
                if (Downloads is null || !Downloads.TryGetValue("artifact", out var e)) return null;
                if (e.ValueKind != JsonValueKind.Object) return null;
                try { return e.Deserialize<DownloadRef>(_opt); } catch { return null; }
            }
        }

        /// <summary>downloads.classifiers —— 旧版 natives 放在这里（如 natives-windows）。</summary>
        public Dictionary<string, DownloadRef>? Classifiers
        {
            get
            {
                if (Downloads is null || !Downloads.TryGetValue("classifiers", out var e)) return null;
                if (e.ValueKind != JsonValueKind.Object) return null;
                try { return e.Deserialize<Dictionary<string, DownloadRef>>(_opt); } catch { return null; }
            }
        }

        /// <summary>按 classifier 名称（如 natives-windows）取下载引用。</summary>
        public DownloadRef? GetClassifier(string? classifier)
        {
            if (string.IsNullOrEmpty(classifier)) return null;
            var cls = Classifiers;
            return cls is not null && cls.TryGetValue(classifier, out var r) ? r : null;
        }
    }

    public sealed class NativesInfo
    {
        public string? Windows { get; set; }
    }

    public sealed class RuleInfo
    {
        public string Action { get; set; } = "allow";
        public OsInfo? Os { get; set; }
        public Dictionary<string, JsonElement>? Features { get; set; }
    }

    public sealed class OsInfo
    {
        public string? Name { get; set; }
    }

    public sealed class JavaVersionInfo
    {
        public int MajorVersion { get; set; }
    }

    public sealed record McVersionInfo(string Id, string Type, string ReleaseTime, string Url);

    /// <summary>下载页统一行模型（版本 / Mod / 光影 / Fabric 等共用）。</summary>
    public sealed class RowItem
    {
        public string Title { get; set; } = "";
        public string Sub { get; set; } = "";
        public string Tag { get; set; } = "";   // 徽章文字
        public string Payload { get; set; } = ""; // 附带数据（URL / SHA1 / projectId 等）
        public string IconUrl { get; set; } = ""; // 官方图标 URL（Modrinth 项目等），为空时显示草方块占位
        public string ItemType { get; set; } = ""; // Modrinth project_type（mod/modpack/…，收藏安装用）
        public long DownloadsRaw { get; set; }     // 原始下载量（收藏用）
        /// <summary>资源来源：空/Modrinth 或 curseforge。</summary>
        public string Source { get; set; } = "";
    }

    /// <summary>Modrinth 搜索结果。</summary>
    public sealed class ModrinthHit
    {
        public string ProjectId { get; set; } = "";
        public string Slug { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public long Downloads { get; set; }
        public string ProjectType { get; set; } = "";
        public string IconUrl { get; set; } = "";  // 官方图标
    }

    /// <summary>Modrinth 某个项目的版本文件。</summary>
    public sealed class ModrinthFile
    {
        public string VersionId { get; set; } = "";
        public string VersionName { get; set; } = "";
        public string VersionNumber { get; set; } = "";
        public string FileName { get; set; } = "";
        public string Url { get; set; } = "";
        public string? Sha1 { get; set; }
        /// <summary>该版本支持的 Minecraft 版本（安装弹窗据此筛选）。</summary>
        public List<string> GameVersions { get; set; } = new();
        /// <summary>该版本适用的加载器（fabric / forge / neoforge …）。</summary>
        public List<string> Loaders { get; set; } = new();
        /// <summary>该版本声明的依赖（前置模组等），安装 mod 时用于自动补全。</summary>
        public List<ModrinthDependency> Dependencies { get; set; } = new();
    }

    /// <summary>Modrinth 版本依赖。只有 required 会在安装时自动补全。</summary>
    public sealed class ModrinthDependency
    {
        public string VersionId { get; set; } = "";
        public string ProjectId { get; set; } = "";
        public string FileName { get; set; } = "";
        public string DependencyType { get; set; } = ""; // required / optional / incompatible / embedded
        public bool IsRequired => DependencyType.Equals("required", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Modrinth 项目详情（预览页用）。</summary>
    public sealed class ModrinthProject
    {
        public string ProjectId { get; set; } = "";
        public string Slug { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>项目完整介绍（Markdown 原文）。</summary>
        public string Body { get; set; } = "";
        public string IconUrl { get; set; } = "";
        public long Downloads { get; set; }
        public string ProjectType { get; set; } = "";
        public string Author { get; set; } = "";
        public List<string> GameVersions { get; set; } = new();
        public string PageUrl => string.IsNullOrWhiteSpace(Slug)
            ? "https://modrinth.com/" + ProjectType + "/" + ProjectId
            : "https://modrinth.com/" + ProjectType + "/" + Slug;
    }
}

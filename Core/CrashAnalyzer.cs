using System.Text;

namespace PceCeProMax.Core
{
    /// <summary>一次崩溃分析的结果，供启动页弹窗展示。</summary>
    public sealed class CrashAnalysis
    {
        public bool IsCrash { get; set; }
        public string Title { get; set; } = "游戏异常退出";
        public string Summary { get; set; } = "";
        public List<string> Causes { get; set; } = new();
        public List<string> Suggestions { get; set; } = new();
        public string Excerpt { get; set; } = "";
        public int ExitCode { get; set; }
    }

    /// <summary>滚动保存游戏输出，最多保留 N 行，避免长时间运行占满内存。</summary>
    public sealed class CrashLogBuffer
    {
        private readonly object _lock = new();
        private readonly Queue<string> _lines;
        private readonly int _capacity;

        public CrashLogBuffer(int capacity = 4000)
        {
            _capacity = Math.Max(200, capacity);
            _lines = new Queue<string>(_capacity);
        }

        public void Add(string? line)
        {
            if (line is null) return;
            lock (_lock)
            {
                _lines.Enqueue(line);
                while (_lines.Count > _capacity) _lines.Dequeue();
            }
        }

        public string Text
        {
            get { lock (_lock) return string.Join(Environment.NewLine, _lines); }
        }

        public int Count
        {
            get { lock (_lock) return _lines.Count; }
        }
    }

    /// <summary>
    /// 游戏崩溃自动分析：综合启动日志、crash-reports 与退出码，给出可能原因与处理建议。
    /// 只做本地规则匹配，不上传任何日志。
    /// </summary>
    public static class CrashAnalyzer
    {
        public static CrashAnalysis Analyze(string? log, string gameRoot, int exitCode, DateTime launchTime)
        {
            var report = ReadLatestCrashReport(gameRoot, launchTime);
            var text = (log ?? "") + "\n" + report;
            bool hasReport = !string.IsNullOrWhiteSpace(report);
            bool isCrash = exitCode != 0 || hasReport || LooksFatal(text);

            var a = new CrashAnalysis
            {
                IsCrash = isCrash,
                ExitCode = exitCode,
                Excerpt = MakeExcerpt(text)
            };
            if (!isCrash)
            {
                a.Title = "游戏已退出";
                a.Summary = "游戏进程正常结束，没有检测到崩溃特征。";
                return a;
            }

            // ---- 按「最常见 + 最能指导修复」的顺序匹配 ----
            if (Has(text, "OutOfMemoryError") || Has(text, "Java heap space") ||
                Has(text, "GC overhead limit exceeded") || Has(text, "unable to create new native thread"))
            {
                a.Title = "内存不足";
                Add(a.Causes, "游戏分配到的内存不够，JVM 在加载世界或模组时耗尽了堆内存。");
                Add(a.Suggestions, "在「实例设置」或「设置」中把最大内存提高到 4096–8192 MB（不要超过物理内存的 60%）。");
                Add(a.Suggestions, "关闭浏览器、其他游戏等占内存的程序；大型整合包建议分配 6–8 GB。");
            }

            if (Has(text, "UnsupportedClassVersionError") || Has(text, "class file version") ||
                Has(text, "compiled by a more recent version of the Java Runtime") ||
                Has(text, "Unsupported major.minor version"))
            {
                a.Title = "Java 版本不匹配";
                Add(a.Causes, "当前 Java 版本低于游戏或模组要求的版本，JVM 无法加载 class 文件。");
                Add(a.Suggestions, "在「设置」中指定 Java 17 或 Java 21；1.20.5 及以上通常需要 Java 21。");
                Add(a.Suggestions, "如果装了多个 Java，请确认启动器实际使用的是正确的那一个。");
            }

            if (Has(text, "Missing or unsupported mandatory dependencies") ||
                Has(text, "ModResolutionException") ||
                (Has(text, "requires") && Has(text, "which is missing")) ||
                Has(text, "NoClassDefFoundError") || Has(text, "NoSuchMethodError") ||
                Has(text, "IllegalAccessError") || Has(text, "Incompatible mod set"))
            {
                a.Title = "模组前置缺失或版本不兼容";
                Add(a.Causes, "某个模组依赖的前置没有安装，或前置/模组与当前游戏、加载器版本不匹配。");
                Add(a.Suggestions, "重新安装该模组，启动器会自动补全 required 前置。");
                Add(a.Suggestions, "确认 Fabric API / Forge / NeoForge 等基础前置已安装，且没有混用不同加载器的模组。");
            }

            if (Has(text, "Mixin apply failed") || Has(text, "MixinTransformerError") ||
                (Has(text, "org.spongepowered.asm.mixin") && Has(text, "failed")))
            {
                a.Title = "模组冲突（Mixin 注入失败）";
                Add(a.Causes, "两个或多个模组修改了同一个类，或模组与当前加载器版本不兼容。");
                Add(a.Suggestions, "先禁用最近安装的模组，逐个排查；优先更新到支持当前 MC 版本的模组版本。");
                Add(a.Suggestions, "不要同时安装功能重复的模组（如两个优化模组、两个小地图）。");
            }

            if (Has(text, "Duplicate mods found") || Has(text, "duplicate mod") ||
                Has(text, "already registered") || Has(text, "Duplicate recipe"))
            {
                a.Title = "模组重复安装";
                Add(a.Causes, "mods 目录里存在同一个模组的多个版本或重复文件。");
                Add(a.Suggestions, "打开游戏目录的 mods 文件夹，删除旧版本，只保留一个。");
            }

            if (Has(text, "GLFW error") || Has(text, "Failed to create window") ||
                Has(text, "Pixel format not accelerated") || Has(text, "EXCEPTION_ACCESS_VIOLATION") ||
                Has(text, "ig8icd64") || Has(text, "nvoglv") || Has(text, "atio6axx") ||
                (Has(text, "OpenGL") && Has(text, "error")))
            {
                a.Title = "显卡驱动 / OpenGL 问题";
                Add(a.Causes, "显卡驱动不支持游戏需要的 OpenGL 版本，或驱动本身崩溃（常见于核显/双显卡笔记本）。");
                Add(a.Suggestions, "更新 Intel / NVIDIA / AMD 显卡驱动；笔记本在显卡控制面板里把 java.exe 设为独显运行。");
                Add(a.Suggestions, "先关闭光影、降低画质；远程桌面或虚拟机环境请改到本机运行。");
            }

            if (Has(text, "FileSystemException") || Has(text, "being used by another process") ||
                Has(text, "AccessDeniedException") || Has(text, "拒绝访问") ||
                Has(text, "另一个程序正在使用"))
            {
                a.Title = "游戏文件被占用";
                Add(a.Causes, "游戏文件被其他进程（另一个启动器、游戏实例或杀毒软件）占用，或当前账号没有写入权限。");
                Add(a.Suggestions, "关闭其他启动器/游戏实例；把游戏目录加入杀毒软件白名单；必要时以管理员身份运行。");
            }

            if (Has(text, "Invalid or corrupt jarfile") || Has(text, "zip END header not found") ||
                Has(text, "Unexpected end of ZLIB") || Has(text, "invalid LOC header"))
            {
                a.Title = "游戏文件损坏";
                Add(a.Causes, "版本 jar 或某个模组文件下载不完整/损坏。");
                Add(a.Suggestions, "在「下载」页重新安装该版本；删除 mods 里最近下载的文件后重试。");
            }

            if (Has(text, "AuthenticationException") || Has(text, "Invalid credentials") ||
                Has(text, "Failed to login") || Has(text, "401 Unauthorized"))
            {
                a.Title = "账号登录失效";
                Add(a.Causes, "正版或第三方账号的令牌过期，或被认证服务器拒绝。");
                Add(a.Suggestions, "到「账号设置」重新登录后再启动。");
            }

            if (Has(text, "UnknownHostException") || Has(text, "Connection timed out") ||
                Has(text, "ConnectException") || Has(text, "Failed to download"))
            {
                a.Title = "网络连接问题";
                Add(a.Causes, "启动时需要补全文件或验证账号，但网络请求失败。");
                Add(a.Suggestions, "检查网络或代理；国内下载建议保持 BMCLAPI 镜像开启；稍后重试。");
            }

            if (a.Causes.Count == 0)
            {
                a.Title = "游戏异常退出";
                Add(a.Causes, $"游戏进程异常退出（退出码 {exitCode}{DescribeExitCode(exitCode)}）。");
                Add(a.Suggestions, "查看下方日志片段或「工具」页完整日志，重点看最后一个 Caused by。");
                Add(a.Suggestions, "先禁用最近安装的模组/光影，再逐步排查；也可以在下载页重新安装该版本。");
            }

            a.Summary = $"检测到游戏异常退出（退出码 {exitCode}{DescribeExitCode(exitCode)}）。" +
                        $"最可能的原因：{a.Title}。";
            return a;
        }

        /// <summary>把分析结果追加写入 crash-analysis.log，方便用户反馈时附带。</summary>
        public static void WriteReport(CrashAnalysis a)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 崩溃分析 ====");
                sb.AppendLine("结论: " + a.Title);
                sb.AppendLine("摘要: " + a.Summary);
                sb.AppendLine("可能原因:");
                foreach (var c in a.Causes) sb.AppendLine("  - " + c);
                sb.AppendLine("建议:");
                foreach (var s in a.Suggestions) sb.AppendLine("  - " + s);
                sb.AppendLine("日志片段:");
                sb.AppendLine(a.Excerpt);
                sb.AppendLine();
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "crash-analysis.log"), sb.ToString());
            }
            catch { }
        }

        private static bool LooksFatal(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return Has(text, "The game crashed whilst") ||
                   Has(text, "A fatal error has been detected by the Java Runtime Environment") ||
                   Has(text, "Exception in thread \"main\"") ||
                   Has(text, "java.lang.OutOfMemoryError") ||
                   Has(text, "UnsupportedClassVersionError") ||
                   Has(text, "ModResolutionException") ||
                   Has(text, "Mixin apply failed") ||
                   Has(text, "Failed to create window") ||
                   Has(text, "EXCEPTION_ACCESS_VIOLATION");
        }

        private static string ReadLatestCrashReport(string gameRoot, DateTime launchTime)
        {
            try
            {
                var dir = Path.Combine(gameRoot, "crash-reports");
                if (!Directory.Exists(dir)) return "";
                var file = new DirectoryInfo(dir).GetFiles("crash-*.txt")
                    .OrderByDescending(f => f.LastWriteTime)
                    .FirstOrDefault();
                if (file is null) return "";
                // 只认本次启动之后（或启动前一分钟）产生的报告，避免拿旧报告误判
                if (file.LastWriteTime < launchTime.AddMinutes(-1)) return "";

                using var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs, Encoding.UTF8, true);
                var buf = new char[64 * 1024];
                int n = sr.ReadBlock(buf, 0, buf.Length);
                return new string(buf, 0, n);
            }
            catch { return ""; }
        }

        private static string MakeExcerpt(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "（没有捕获到游戏输出）";
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var tail = lines.Skip(Math.Max(0, lines.Length - 80));
            var s = string.Join("\n", tail).Trim();
            return s.Length > 8000 ? s[^8000..] : s;
        }

        private static string DescribeExitCode(int code) => code switch
        {
            0 => "，正常退出",
            1 => "，Java 未捕获异常",
            -1073741819 => "，0xC0000005 内存访问冲突（常见于显卡驱动或模组）",
            -1073741571 => "，0xC00000FD 栈溢出",
            -1073740791 => "，0xC0000409 栈缓冲区溢出",
            _ => ""
        };

        private static bool Has(string text, string value)
            => text.Contains(value, StringComparison.OrdinalIgnoreCase);

        private static void Add(List<string> list, string value)
        {
            if (!list.Contains(value)) list.Add(value);
        }
    }
}

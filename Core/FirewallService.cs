using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Principal;

namespace PceCeProMax.Core
{
    /// <summary>
    /// Windows 防火墙放行与端口监听检测。
    /// 开服只监听端口还不够：防火墙不放行的话，局域网好友一样连不进来。
    /// </summary>
    public static class FirewallService
    {
        private const string RulePrefix = "PCL2 Pro Max - MC ";

        public static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        public static bool IsPortListening(int port)
        {
            try
            {
                return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                    .Any(ep => ep.Port == port &&
                              (ep.Address.Equals(IPAddress.Any) || ep.Address.Equals(IPAddress.IPv6Any) ||
                               Equals(ep.Address.ToString(), MultiplayerService.LocalIPv4())));
            }
            catch { return false; }
        }

        /// <summary>查询是否已有该端口的放行规则。</summary>
        public static bool HasRule(int port)
        {
            try
            {
                var r = RunNetsh($"advfirewall firewall show rule name=\"{RulePrefix}{port}\"", false, 6000);
                return r.stdout.Contains(RulePrefix + port, StringComparison.OrdinalIgnoreCase) &&
                       !r.stdout.Contains("没有与指定条件匹配的规则", StringComparison.Ordinal) &&
                       !r.stdout.Contains("No rules match", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// 添加入站放行规则。非管理员时通过 UAC 提权运行，用户点「是」即可。
        /// 返回是否成功（用户取消 UAC 也算失败）。
        /// </summary>
        public static async Task<(bool ok, string message)> AllowAsync(int port)
        {
            if (port is < 1 or > 65535) return (false, "端口无效。");
            var name = RulePrefix + port;
            var args = $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow protocol=TCP localport={port} profile=any";

            if (IsAdmin())
            {
                var r = RunNetsh(args, false, 15000);
                return (r.exit == 0, r.exit == 0 ? "已放行防火墙入站规则：" + name : r.stderr.Trim());
            }

            // 非管理员：弹 UAC
            try
            {
                var psi = new ProcessStartInfo("cmd.exe")
                {
                    Arguments = "/c netsh " + args,
                    UseShellExecute = true,
                    Verb = "runas",
                    CreateNoWindow = false,
                    WindowStyle = ProcessWindowStyle.Normal
                };
                var p = Process.Start(psi) ?? throw new Exception("无法启动提权进程。");
                await p.WaitForExitAsync();
                // cmd 是 /c ... & pause，需要用户按键；这里无法可靠拿退出码，直接复查规则
                await Task.Delay(500);
                return HasRule(port) ? (true, "已放行防火墙（规则：" + name + "）")
                                     : (false, "未完成放行：请在弹出的窗口里按任意键，或手动允许 UAC 提示。");
            }
            catch (Exception ex)
            {
                return (false, "需要管理员权限才能放行防火墙：" + ex.Message +
                    "。可手动执行：netsh " + args);
            }
        }

        private static (int exit, string stdout, string stderr) RunNetsh(string args, bool runas, int timeoutMs)
        {
            var psi = new ProcessStartInfo("netsh")
            {
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi) ?? throw new Exception("无法启动 netsh。");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-1, "", "netsh 执行超时。");
            }
            return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }
    }
}

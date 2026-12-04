using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PceCeProMax.Core;
using Windows.Graphics;

namespace PceCeProMax.Pages
{
    /// <summary>内嵌 WebView2 的微软登录小窗口，显示设备码验证页。</summary>
    public sealed partial class MicrosoftLoginWindow : Window
    {
        private readonly AuthService.DeviceLogin _login;
        public event Action? Cancelled;

        public MicrosoftLoginWindow(AuthService.DeviceLogin login)
        {
            _login = login;
            InitializeComponent();
            Title = "微软正版登录 - PCL2 Pro Max";

            var appWindow = GetAppWindow();
            if (appWindow is not null)
            {
                appWindow.Resize(new SizeInt32(880, 760));
                try
                {
                    var iconPath = Path.Combine(AppContext.BaseDirectory, "PceCeProMax.ico");
                    if (File.Exists(iconPath))
                        appWindow.SetIcon(iconPath);
                }
                catch { }
            }

            TxtCode.Text = login.UserCode;
            LoginWebView.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess)
                    TxtHint.Text = "网页加载失败，可点击「在浏览器中打开」继续。";
            };
            try { LoginWebView.Source = new Uri(login.VerifyUrl); }
            catch (Exception ex) { TxtHint.Text = "网页地址无效：" + ex.Message; }
        }

        private AppWindow? GetAppWindow()
        {
            try
            {
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                return AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));
            }
            catch { return null; }
        }

        /// <summary>登录成功后由账号页调用，关闭窗口。</summary>
        public void CloseOnSuccess()
        {
            try { Close(); } catch { }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            Cancelled?.Invoke();
            try { Close(); } catch { }
        }

        private void BtnBrowser_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(_login.VerifyUrl) { UseShellExecute = true });
                TxtHint.Text = "已打开系统浏览器。";
            }
            catch (Exception ex) { TxtHint.Text = "打开浏览器失败：" + ex.Message; }
        }

        private void BtnCopyCode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SetClipboardText(_login.UserCode);
                TxtHint.Text = "已复制验证码。";
            }
            catch (Exception ex) { TxtHint.Text = "复制失败：" + ex.Message; }
        }

        // WinUI 3 无 UWP Clipboard.SetText，使用 Win32 剪贴板接口。
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool OpenClipboard(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool EmptyClipboard();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr hMem);
        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr hMem);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        private static void SetClipboardText(string text)
        {
            const uint CF_UNICODETEXT = 13, GMEM_MOVEABLE = 0x0002;
            if (!OpenClipboard(IntPtr.Zero)) throw new Exception("无法打开剪贴板。");
            try
            {
                if (!EmptyClipboard()) throw new Exception("无法清空剪贴板。");
                var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)((text.Length + 1) * 2));
                if (h == IntPtr.Zero) throw new Exception("无法分配剪贴板内存。");
                var p = GlobalLock(h);
                if (p == IntPtr.Zero) { GlobalFree(h); throw new Exception("无法锁定剪贴板内存。"); }
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, p, text.Length);
                    Marshal.WriteInt16(p, text.Length * 2, 0);
                }
                finally { GlobalUnlock(h); }
                if (SetClipboardData(CF_UNICODETEXT, h) == IntPtr.Zero)
                {
                    GlobalFree(h);
                    throw new Exception("无法写入剪贴板。");
                }
            }
            finally { CloseClipboard(); }
        }
    }
}

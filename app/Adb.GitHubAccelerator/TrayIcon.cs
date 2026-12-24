using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Adb.GitHubAccelerator
{
    // 托盘图标：只做三件事——把图标挂到通知区、把点击转成回调、退出时摘掉。
    // 走 Shell_NotifyIcon，不引入 WinForms，界面仍是自绘的 WPF 菜单。
    internal sealed class TrayIcon : IDisposable
    {
        const int WM_TRAYICON = 0x8000 + 21;

        const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
        const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_INFO = 0x10;

        const int WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NotifyIconData
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, int count);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyIcon(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint RegisterWindowMessage(string name);

        [DllImport("user32.dll")]
        static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

        readonly Action onShow;
        readonly Action onMenu;
        HwndSource source;
        IntPtr hIcon;
        bool ownsIcon;
        uint taskbarCreated;
        string tip;
        bool added;

        public TrayIcon(string tooltip, Action onShow, Action onMenu)
        {
            tip = tooltip;
            this.onShow = onShow;
            this.onMenu = onMenu;
            taskbarCreated = RegisterWindowMessage("TaskbarCreated");

            HwndSourceParameters p = new HwndSourceParameters("GitHubAccelerator.TraySink");
            p.Width = 0;
            p.Height = 0;
            p.WindowStyle = 0;
            p.ParentWindow = new IntPtr(-3); // HWND_MESSAGE：只收消息，不出现在任务栏
            source = new HwndSource(p);
            source.AddHook(WndProc);

            hIcon = LoadAppIcon();
            Add();
        }

        IntPtr LoadAppIcon()
        {
            IntPtr large = IntPtr.Zero, small = IntPtr.Zero;
            try
            {
                string exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe)) ExtractIconEx(exe, 0, out large, out small, 1);
            }
            catch { }

            // 优先用 32 px 大图，高 DPI 下比 16 px 清楚；用不上的那张立刻释放
            IntPtr use = large != IntPtr.Zero ? large : small;
            IntPtr drop = large != IntPtr.Zero ? small : large;
            if (drop != IntPtr.Zero) DestroyIcon(drop);
            if (use != IntPtr.Zero)
            {
                ownsIcon = true;
                return use;
            }
            ownsIcon = false;
            return LoadIcon(IntPtr.Zero, (IntPtr)32512); // IDI_APPLICATION 兜底，共享图标不能销毁
        }

        NotifyIconData Build(uint flags)
        {
            NotifyIconData d = new NotifyIconData();
            d.cbSize = Marshal.SizeOf(typeof(NotifyIconData));
            d.hWnd = source.Handle;
            d.uID = 1;
            d.uFlags = flags;
            d.uCallbackMessage = WM_TRAYICON;
            d.hIcon = hIcon;
            d.szTip = tip ?? "GitHub 加速器";
            return d;
        }

        void Add()
        {
            try
            {
                NotifyIconData d = Build(NIF_MESSAGE | NIF_ICON | NIF_TIP);
                added = Shell_NotifyIcon(NIM_ADD, ref d);
            }
            catch { added = false; }
        }

        // 挂载是否成功：失败时主界面会写日志，便于排查（比如资源管理器卡死）
        public bool Added { get { return added; } }

        public void SetTip(string text)
        {
            if (text == tip) return;
            tip = text;
            if (!added) return;
            try
            {
                NotifyIconData d = Build(NIF_TIP);
                Shell_NotifyIcon(NIM_MODIFY, ref d);
            }
            catch { }
        }

        // 缩进托盘时冒一次气泡，告诉用户程序没退出
        public void NotifyBalloon(string title, string text)
        {
            if (!added) return;
            try
            {
                NotifyIconData d = Build(NIF_INFO);
                d.szInfoTitle = title;
                d.szInfo = text;
                d.uTimeoutOrVersion = 6000;
                Shell_NotifyIcon(NIM_MODIFY, ref d);
            }
            catch { }
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (taskbarCreated != 0 && (uint)msg == taskbarCreated)
            {
                // 资源管理器重启后通知区图标会丢，重新挂一次
                added = false;
                Add();
                return IntPtr.Zero;
            }
            if (msg == WM_TRAYICON)
            {
                int evt = (int)lParam;
                switch (evt)
                {
                    case WM_LBUTTONUP:
                    case WM_LBUTTONDBLCLK:
                    case WM_CONTEXTMENU:
                        if (onShow != null) onShow();
                        handled = true;
                        break;
                    case WM_RBUTTONUP:
                        if (onMenu != null) onMenu();
                        handled = true;
                        break;
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            try
            {
                if (added)
                {
                    NotifyIconData d = Build(0);
                    Shell_NotifyIcon(NIM_DELETE, ref d);
                    added = false;
                }
            }
            catch { }
            try { if (source != null) source.RemoveHook(WndProc); } catch { }
            try { if (source != null) source.Dispose(); } catch { }
            source = null;
            try { if (ownsIcon && hIcon != IntPtr.Zero) DestroyIcon(hIcon); } catch { }
            hIcon = IntPtr.Zero;
        }
    }
}

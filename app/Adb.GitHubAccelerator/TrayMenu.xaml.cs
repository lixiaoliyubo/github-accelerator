using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Adb.GitHubAccelerator
{
    // 托盘右键菜单：跟主界面的「更多操作」同一套配色和圆角。
    // 通知区弹出的菜单不去抢前台（抢前台会跟资源管理器来回打架，刚弹出就被顶回去），
    // 改成不激活显示 + 定时看「鼠标在菜单外面按下」就收起，行为跟系统托盘菜单一致。
    public partial class TrayMenu : Window
    {
        readonly MainWindow owner;
        readonly DispatcherTimer watch = new DispatcherTimer();
        double scale = 1.0;

        public TrayMenu(MainWindow owner, string stateText, bool running)
        {
            InitializeComponent();
            this.owner = owner;
            TrayState.Text = "GitHub 加速器 · " + stateText;
            RowToggle.Content = running ? "停止加速" : "开始加速";

            try { uint dpi = GetDpiForSystem(); if (dpi > 0) scale = dpi / 96.0; } catch { }

            watch.Interval = TimeSpan.FromMilliseconds(80);
            watch.Tick += delegate
            {
                // 鼠标在外面按下就立刻收，或者在外面待了约 0.3 秒也收（跟系统托盘菜单的手感一致）
                bool pressed = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
                bool outside = CursorOutside();
                if (outside && pressed) { Close(); return; }
                away = outside ? away + 1 : 0;
                if (away >= 4) Close();
            };
            watch.Start();
            Closed += delegate { watch.Stop(); };
        }

        int away;

        bool CursorOutside()
        {
            POINT p;
            if (!GetCursorPos(out p)) return false;
            double x = p.x / scale, y = p.y / scale;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 0;
            if (w <= 0) return false;
            return x < Left || x > Left + w || y < Top || y > Top + h;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int x, y; }

        // 截图用：把窗口挪到屏幕外面显示一次，再按真实布局渲染成位图（不打扰桌面）
        public System.Windows.Media.Imaging.RenderTargetBitmap RenderToBitmap()
        {
            watch.Stop();
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -6000; Top = 0;
            Show();
            UpdateLayout();
            int w = (int)Math.Round(ActualWidth);
            int h = (int)Math.Round(ActualHeight);
            System.Windows.Media.Imaging.RenderTargetBitmap bmp =
                new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(this);
            Close();
            return bmp;
        }

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        static extern uint GetDpiForSystem();

        void RowShow_Click(object sender, RoutedEventArgs e)
        {
            Close();
            try { owner.ShowFromTray(); } catch { }
        }

        void RowToggle_Click(object sender, RoutedEventArgs e)
        {
            Close();
            try { owner.ToggleFromTray(); } catch { }
        }

        void RowExit_Click(object sender, RoutedEventArgs e)
        {
            Close();
            try { owner.ExitFromTray(); } catch { }
        }
    }
}

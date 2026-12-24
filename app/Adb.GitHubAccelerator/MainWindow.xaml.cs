using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Adb.GitHubAccelerator.Shared;

namespace Adb.GitHubAccelerator
{
    public partial class MainWindow : Window
    {
        readonly ProxyServer proxy = new ProxyServer();
        readonly DispatcherTimer stats = new DispatcherTimer();
        volatile bool busy;
        volatile bool previewing;
        readonly List<UIElement> particles = new List<UIElement>();
        BitmapImage spark;
        double currentBrightness = 0.14;

        // 星空 / 球内水体
        readonly DispatcherTimer meteorTimer = new DispatcherTimer();
        readonly List<UIElement> stars = new List<UIElement>();
        readonly Random rnd = new Random();
        readonly DispatcherTimer seaTimer = new DispatcherTimer();
        ImageBrush seaBrushA, seaBrushB;
        TranslateTransform seaTxA, seaTxB;
        double seaPhase;
        readonly List<Ellipse> seaFoam = new List<Ellipse>();
        readonly List<double> seaFoamX = new List<double>();
        readonly List<double> seaFoamW = new List<double>();
        readonly List<double> seaFoamH = new List<double>();
        readonly List<double> seaFoamSpd = new List<double>();
        readonly List<double> seaFoamDy = new List<double>();
        BitmapImage waterLight, waterDark, waterLightTeal, waterDarkTeal;
        bool seaStarted;
        Color seaTint = Color.FromRgb(0x4F, 0x6E, 0xF7);
        string currentMode = "idle";
        double starW, starH;

        public bool AutoStartOnLoad { get; set; }

        // 排障用：把指定图层收起来看剩下的东西（-peel ball,sea,glow,...）
        public void Peel(string csv)
        {
            if (string.IsNullOrEmpty(csv)) return;
            Dictionary<string, FrameworkElement> map = new Dictionary<string, FrameworkElement>
            {
                { "ball", BallFill }, { "neb", NebGlow }, { "rim", CoreRim }, { "stars", CoreStars },
                { "glow", CoreGlow }, { "sea", SeaCanvas }, { "halo", Halo }, { "halo2", Halo2 },
                { "decor", Decor }, { "wave", WaveLayer }
            };
            foreach (string raw in csv.Split(','))
            {
                string k = raw.Trim().ToLowerInvariant();
                if (map.ContainsKey(k) && map[k] != null) map[k].Visibility = Visibility.Collapsed;
            }
            AppendLog("排障：已隐藏 " + csv);
        }

        public MainWindow()
        {
            InitializeComponent();

            Core.Log = AppendLog;
            TglAuto.IsChecked = Core.GetAutoStart();
            TglGit.IsChecked = false;
            TglTray.IsChecked = Options.CloseToTray;
            themeSyncing = true;
            if (TglDark != null) TglDark.IsChecked = Theme.IsDark;
            themeSyncing = false;
            VersionText.Text = "v" + Const.Version;
            AboutVersion.Text = "v" + Const.Version;

            spark = new BitmapImage(new Uri("pack://application:,,,/Assets/spark.png"));

            stats.Interval = TimeSpan.FromSeconds(1);
            stats.Tick += delegate { RefreshStats(); };
            stats.Start();

            // 上次异常退出可能把系统代理留在失效状态，启动即还原
            try
            {
                if (Core.CleanStalePac()) AppendLog("检测到上次异常退出遗留的代理设置，已还原为直连");
            }
            catch { }

            AppendLog("GitHub 加速器 v" + Const.Version + " 已就绪");
            AppendLog(Options.CloseToTray
                ? "点「启动加速」即可；关闭窗口会收到右下角托盘继续加速，右键托盘图标可停止或退出。"
                : "点「启动加速」即可；关闭窗口会还原加速前的系统代理设置。");

            Loaded += delegate
            {
                ApplyOrb("idle");
                StartBackdrop();
                BuildParticles(0.14);
                BuildStarfield();
                StartSea();
                Theme.Changed += RefreshTheme;
                RefreshTheme();
                meteorTimer.Interval = TimeSpan.FromMilliseconds(2200);
                meteorTimer.Tick += delegate { SpawnMeteor(); };
                meteorTimer.Start();

                if (AutoStartOnLoad)
                {
                    AppendLog("检测到开机自启参数，3 秒后自动加速...");
                    Thread t = new Thread(delegate()
                    {
                        Thread.Sleep(3000);
                        RunAccelerate(false);
                    });
                    t.IsBackground = true;
                    t.Start();
                }
            };

            SizeChanged += delegate
            {
                BuildParticles(currentBrightness);
                // 星空随窗口尺寸重铺，但拖拽窗口时不能每次像素级变化都重建，差 60px 以上才重铺
                if (Math.Abs(ActualWidth - starW) > 60 || Math.Abs(ActualHeight - starH) > 60) BuildStarfield();
            };
            Closing += OnClosing;
            SourceInitialized += OnShellReady;
            StateChanged += OnStateChanged;
            HookResizeZones();
            WinShell.SizeChanged += delegate { ClipShell(); };
        }

        // ---------------- 窗体外壳：圆角、投影、八向缩放 ----------------

        const double CornerR = 12;

        void ClipShell()
        {
            if (WinShell == null) return;
            double w = WinShell.ActualWidth, h = WinShell.ActualHeight;
            if (w <= 0 || h <= 0) { WinShell.Clip = null; return; }
            double r = WindowState == WindowState.Maximized ? 0 : CornerR;
            WinShell.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
        }

        // 最大化时去掉外边距与圆角，窗口正好铺满工作区
        void OnStateChanged(object sender, EventArgs e)
        {
            bool max = WindowState == WindowState.Maximized;
            ShellHost.Margin = new Thickness(max ? 0 : 18);
            ShadowHost.Visibility = max ? Visibility.Collapsed : Visibility.Visible;
            WinShell.CornerRadius = new CornerRadius(max ? 0 : CornerR);
            ClipShell();
        }

        // 无边框 + 透明窗口：自己算尺寸，八向都能拖
        string resizeDir;
        Point resizeStart;
        Rect resizeFrom;
        FrameworkElement resizeHolder;

        void HookResizeZones()
        {
            if (ResizeZones == null) return;
            foreach (FrameworkElement el in ResizeZones.Children.OfType<FrameworkElement>())
            {
                el.MouseLeftButtonDown += ResizeDown;
                el.MouseMove += ResizeMove;
                el.MouseLeftButtonUp += ResizeUp;
            }
        }

        void ResizeDown(object sender, MouseButtonEventArgs e)
        {
            if (WindowState == WindowState.Maximized) return;
            FrameworkElement el = sender as FrameworkElement;
            if (el == null) return;
            resizeDir = el.Tag as string;
            if (resizeDir == null) return;
            resizeStart = e.GetPosition(this);
            resizeFrom = new Rect(Left, Top, ActualWidth, ActualHeight);
            resizeHolder = el;
            el.CaptureMouse();
            e.Handled = true;
        }

        void ResizeMove(object sender, MouseEventArgs e)
        {
            if (resizeDir == null || e.LeftButton != MouseButtonState.Pressed) return;
            Point p = e.GetPosition(this);
            double dx = p.X - resizeStart.X;
            double dy = p.Y - resizeStart.Y;
            double l = resizeFrom.X, t = resizeFrom.Y, w = resizeFrom.Width, h = resizeFrom.Height;

            if (resizeDir.IndexOf('W') >= 0) { l += dx; w -= dx; }
            if (resizeDir.IndexOf('E') >= 0) { w += dx; }
            if (resizeDir.IndexOf('N') >= 0) { t += dy; h -= dy; }
            if (resizeDir.IndexOf('S') >= 0) { h += dy; }

            if (w < MinWidth) { if (resizeDir.IndexOf('W') >= 0) l = resizeFrom.Right - MinWidth; w = MinWidth; }
            if (h < MinHeight) { if (resizeDir.IndexOf('N') >= 0) t = resizeFrom.Bottom - MinHeight; h = MinHeight; }

            Left = l; Top = t; Width = w; Height = h;
        }

        void ResizeUp(object sender, MouseButtonEventArgs e)
        {
            releaseResize();
        }

        void releaseResize()
        {
            if (resizeHolder != null) resizeHolder.ReleaseMouseCapture();
            resizeHolder = null;
            resizeDir = null;
        }

        // Win11 让系统再给窗口加一层圆角；Win10 无效，圆角由壳 Border 自己画
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT p);

        [DllImport("user32.dll")]
        static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        struct RECTW { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public int cbSize;
            public RECTW rcMonitor;
            public RECTW rcWork;
            public int dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        void OnShellReady(object sender, EventArgs e)
        {
            try
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                if (h == IntPtr.Zero) return;
                // DWMWA_WINDOW_CORNER_PREFERENCE = 33，1 表示 DONOTROUND：
                // 圆角由自绘外壳 ClipShell 控制，关掉系统圆角以免 Win11 附带绘制系统边框
                int round = 1;
                DwmSetWindowAttribute(h, 33, ref round, sizeof(int));
                // DWMWA_BORDER_COLOR = 34，DWMWA_COLOR_NONE = 0xFFFFFFFF：隐藏 Win11 系统可见边框
                int noBorder = -1;
                DwmSetWindowAttribute(h, 34, ref noBorder, sizeof(int));
                HwndSource src = HwndSource.FromHwnd(h);
                if (src != null) src.AddHook(ShellProc);
            }
            catch { }
        }

        // 无边框窗口最大化会盖住任务栏，这里按显示器工作区给系统一个上限
        IntPtr ShellProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_NCCALCSIZE = 0x0083;
            // 整个窗口都作为客户区，彻底去掉 Win11 给 WS_THICKFRAME 窗口画的系统边框
            if (msg == WM_NCCALCSIZE && wParam != IntPtr.Zero)
            {
                handled = true;
                return IntPtr.Zero;
            }

            const int WM_GETMINMAXINFO = 0x0024;
            if (msg == WM_GETMINMAXINFO)
            {
                MONITORINFO mi = new MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                IntPtr mon = MonitorFromWindow(hwnd, 2);
                if (GetMonitorInfo(mon, ref mi))
                {
                    MINMAXINFO mmi = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO));
                    mmi.ptMaxPosition.x = mi.rcWork.left - mi.rcMonitor.left;
                    mmi.ptMaxPosition.y = mi.rcWork.top - mi.rcMonitor.top;
                    mmi.ptMaxSize.x = mi.rcWork.right - mi.rcWork.left;
                    mmi.ptMaxSize.y = mi.rcWork.bottom - mi.rcWork.top;
                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        // ---------------- 标题栏 ----------------

        void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (FindButton(e.OriginalSource as DependencyObject) != null) return;
            if (e.ClickCount == 2) { Max_Click(null, null); return; }
            try { DragMove(); } catch { }
        }

        static ButtonBase FindButton(DependencyObject d)
        {
            while (d != null && !(d is ButtonBase)) d = VisualTreeHelper.GetParent(d);
            return d as ButtonBase;
        }

        void Min_Click(object sender, RoutedEventArgs e) { WindowState = WindowState.Minimized; }

        void Max_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        void Close_Click(object sender, RoutedEventArgs e) { Close(); }

        // 设置页：同窗口切页，淡入淡出
        void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            MoreMenu.IsOpen = false;
            RefreshStats();
            SettingsPage.Visibility = Visibility.Visible;
            SettingsPage.Opacity = 0;
            SettingsPage.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }

        void CloseSettings_Click(object sender, RoutedEventArgs e)
        {
            SettingsPage.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120)));
            SettingsPage.Visibility = Visibility.Collapsed;
            SettingsPage.BeginAnimation(OpacityProperty, null);
        }

        void MoreBtn_Click(object sender, RoutedEventArgs e) { MoreMenu.IsOpen = !MoreMenu.IsOpen; }

        void OpenDataDir_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(Const.DataDir) { UseShellExecute = true }); }
            catch (Exception ex) { AppendLog("打开目录失败：" + ex.Message); }
        }

        void OpenRepoGh_Click(object sender, RoutedEventArgs e)
        {
            Launch("https://github.com/" + Const.RepoOwner + "/" + Const.RepoName);
        }

        void OpenRepoGitee_Click(object sender, RoutedEventArgs e)
        {
            Launch("https://gitee.com/" + Const.RepoOwner + "/" + Const.RepoName);
        }

        void Launch(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { AppendLog("打开浏览器失败：" + ex.Message); }
        }

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // 默认「关闭即收到托盘」：不还原代理、不停代理，程序在托盘里继续加速；
            // 只有托盘菜单退出、或者关掉了这个选项，才真正退出并还原加速前的系统代理
            if (!exiting && Options.CloseToTray)
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(new Action(HideToTray));
                return;
            }
            ShutdownApp();
        }

        void ShutdownApp()
        {
            try { if (trayMenu != null) { trayMenu.Close(); trayMenu = null; } } catch { }
            try { if (tray != null) { tray.Dispose(); tray = null; } } catch { }
            // 关闭窗口即还原加速前的系统代理，避免浏览器被指向已关闭的本地端口
            try { proxy.Stop(); } catch { }
            try { Core.RestoreProxy(); } catch { }
            try { seaTimer.Stop(); meteorTimer.Stop(); stats.Stop(); } catch { }
            try { Theme.Changed -= RefreshTheme; } catch { }

            // ShutdownMode 是 OnExplicitShutdown（为 -serve 无界面模式），关窗必须显式退出
            Dispatcher.BeginInvoke(new Action(delegate
            {
                try { Application.Current.Shutdown(); } catch { }
                Thread watchdog = new Thread(delegate ()
                {
                    Thread.Sleep(1200);
                    Environment.Exit(0);
                });
                watchdog.IsBackground = true;
                watchdog.Start();
            }));
        }

        // ---------------- 托盘 ----------------

        TrayIcon tray;
        TrayMenu trayMenu;
        bool exiting;

        void EnsureTray()
        {
            if (tray != null) return;
            tray = new TrayIcon("GitHub 加速器 · " + StateText.Text, ShowFromTray, ShowTrayMenu);
        }

        void HideToTray()
        {
            if (!IsVisible) return;
            EnsureTray();
            Hide();
            tray.SetTip("GitHub 加速器 · " + StateText.Text);
            tray.NotifyBalloon("GitHub 加速器仍在运行", "关闭窗口不会退出：右键右下角的托盘图标可以停止加速或退出程序。");
            AppendLog(tray.Added
                ? "窗口已收到右下角托盘，加速继续；要退出请右键托盘图标"
                : "托盘图标没能挂到通知区（资源管理器可能异常），请从托盘或任务管理器找回窗口");
        }

        public void ShowFromTray()
        {
            if (trayMenu != null) { try { trayMenu.Close(); } catch { } trayMenu = null; }
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            // 从托盘拉起来有时会被别的窗口压住，顶一下再放开
            try { Topmost = true; Topmost = false; } catch { }
        }

        public void ToggleFromTray()
        {
            ShowTrayMenuClose();
            Toggle_Click(null, null);
        }

        public void ExitFromTray()
        {
            exiting = true;
            Close();
        }

        void ShowTrayMenuClose()
        {
            if (trayMenu != null) { try { trayMenu.Close(); } catch { } trayMenu = null; }
        }

        void ShowTrayMenu()
        {
            if (trayMenu != null) { ShowTrayMenuClose(); return; } // 再点一次就收起
            TrayMenu menu = new TrayMenu(this, StateText.Text, IsRunning());
            menu.Closed += delegate { trayMenu = null; };
            double scale = 1.0;
            try { uint dpi = GetDpiForSystem(); if (dpi > 0) scale = dpi / 96.0; } catch { }
            POINT p = new POINT();
            bool hasCursor = GetCursorPos(out p);
            double x = p.x / scale, y = p.y / scale;

            trayMenu = menu;
            menu.Opacity = 0;   // 先摆位置再显示，避免在左上角闪一下
            menu.Show();
            menu.UpdateLayout();
            double w = menu.ActualWidth > 0 ? menu.ActualWidth : menu.Width;
            double h = menu.ActualHeight;
            if (h <= 0) h = 160;
            Rect work = SystemParameters.WorkArea;

            // 贴着鼠标往上弹，超出工作区就往里挪（别压到任务栏）
            double left = hasCursor ? x - w : work.Right - w - 12;
            double top = hasCursor ? y - h - 6 : work.Bottom - h - 12;
            menu.Left = Math.Min(Math.Max(left, work.Left + 8), work.Right - w - 8);
            menu.Top = Math.Min(Math.Max(top, work.Top + 8), work.Bottom - h - 8);
            menu.Opacity = 1;
        }

        // ---------------- 日志 ----------------

        public void AppendLog(string s)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(AppendLog), s);
                return;
            }

            Color c; string tag;
            if (s.Contains("失败") || s.Contains("错误") || s.Contains("不可用"))
            {
                c = Theme.IsDark ? Color.FromRgb(0xFF, 0x7B, 0x72) : Color.FromRgb(0xC1, 0x27, 0x2D);
                tag = "fail";
            }
            else if (s.Contains("已生效") || s.Contains("已就绪") || s.Contains("完成"))
            {
                c = Theme.IsDark ? Color.FromRgb(0x7E, 0xE7, 0x87) : Color.FromRgb(0x1F, 0x8A, 0x45);
                tag = "ok";
            }
            else
            {
                c = Theme.IsDark ? Color.FromRgb(0x9A, 0xA7, 0xB4) : Color.FromRgb(0x3A, 0x5B, 0x77);
                tag = "body";
            }

            TextBlock line = new TextBlock();
            line.TextWrapping = TextWrapping.Wrap;
            line.Margin = new Thickness(0, 0, 0, 1);

            Run stamp = new Run("[" + DateTime.Now.ToString("HH:mm:ss") + "] ")
            {
                Foreground = new SolidColorBrush(Theme.IsDark ? Color.FromRgb(0x60, 0x6E, 0x7C) : Color.FromRgb(0x7B, 0x90, 0xA6)),
                Tag = "ts"
            };
            Run text = new Run(s)
            {
                Foreground = new SolidColorBrush(c),
                Tag = tag
            };
            line.Inlines.Add(stamp);
            line.Inlines.Add(text);

            if (LogStack.Children.Count > 300) LogStack.Children.RemoveAt(0);
            LogStack.Children.Add(line);
            LogScroll.ScrollToEnd();
        }

        // 已写入的日志行没有走资源绑定，切主题时按 Tag 重新着色
        void RecolorLog()
        {
            if (LogStack == null) return;
            foreach (UIElement el in LogStack.Children)
            {
                TextBlock line = el as TextBlock;
                if (line == null) continue;
                foreach (Inline inl in line.Inlines)
                {
                    Run run = inl as Run;
                    if (run == null) continue;
                    string tag = run.Tag as string;
                    Color c;
                    if (tag == "ts") c = Theme.IsDark ? Color.FromRgb(0x60, 0x6E, 0x7C) : Color.FromRgb(0x7B, 0x90, 0xA6);
                    else if (tag == "fail") c = Theme.IsDark ? Color.FromRgb(0xFF, 0x7B, 0x72) : Color.FromRgb(0xC1, 0x27, 0x2D);
                    else if (tag == "ok") c = Theme.IsDark ? Color.FromRgb(0x7E, 0xE7, 0x87) : Color.FromRgb(0x1F, 0x8A, 0x45);
                    else c = Theme.IsDark ? Color.FromRgb(0x9A, 0xA7, 0xB4) : Color.FromRgb(0x3A, 0x5B, 0x77);
                    run.Foreground = new SolidColorBrush(c);
                }
            }
        }

        // ---------------- 视觉状态 ----------------

        // mode: idle / busy / run / error
        void ApplyOrb(string mode)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(ApplyOrb), mode);
                return;
            }

            Color text; Color glowColor; double brightness;
            switch (mode)
            {
                case "run":
                    // 加速中：薄荷青，和未启动的靛蓝在同一体系里靠色相区分
                    RingC1.Color = Color.FromRgb(0x0E, 0x7A, 0x6E);
                    RingC2.Color = Color.FromRgb(0x2F, 0xE0, 0xC6);
                    RingC3.Color = Color.FromRgb(0x7C, 0xF0, 0xDC);
                    RingC4.Color = Color.FromRgb(0x10, 0xBF, 0xA6);
                    ArcC1.Color = Color.FromRgb(0xB4, 0xFB, 0xF0);
                    ArcC2.Color = Color.FromRgb(0x46, 0xE2, 0xCE);
                    OutC1.Color = Color.FromArgb(0x66, 0x00, 0xC2, 0xA8);
                    OutC2.Color = Color.FromArgb(0x66, 0x35, 0xE0, 0xC4);
                    CoreRim.Stroke = new SolidColorBrush(Color.FromRgb(0x2F, 0x6B, 0x63));
                    HaloC1.Color = Color.FromArgb(0x2C, 0x00, 0xC2, 0xA8);
                    CoreGlowC.Color = Color.FromArgb(0x66, 0x00, 0xC2, 0xA8);
                    CoreGlow.Opacity = 0.55;
                    text = Theme.IsDark ? Color.FromRgb(0x7F, 0xF0, 0xDC) : Color.FromRgb(0x07, 0x56, 0x4C);
                    glowColor = Color.FromRgb(0x00, 0xC2, 0xA8);
                    brightness = 0.30;
                    break;
                case "busy":
                    RingC1.Color = Color.FromRgb(0x8A, 0x6A, 0x1F);
                    RingC2.Color = Color.FromRgb(0xE3, 0xB3, 0x41);
                    RingC3.Color = Color.FromRgb(0xF2, 0xD0, 0x6B);
                    RingC4.Color = Color.FromRgb(0x2F, 0x81, 0xF7);
                    ArcC1.Color = Color.FromRgb(0xF7, 0xDF, 0x8E);
                    ArcC2.Color = Color.FromRgb(0x8F, 0xC4, 0xFF);
                    CoreRim.Stroke = new SolidColorBrush(Color.FromRgb(0x6B, 0x55, 0x24));
                    HaloC1.Color = Color.FromArgb(0x28, 0xE3, 0xB3, 0x41);
                    CoreGlowC.Color = Color.FromArgb(0x55, 0xE3, 0xB3, 0x41);
                    CoreGlow.Opacity = 0.45;
                    text = Theme.IsDark ? Color.FromRgb(0xF0, 0xC4, 0x5A) : Color.FromRgb(0x9C, 0x62, 0x08);
                    glowColor = Color.FromRgb(0xE3, 0xB3, 0x41);
                    brightness = 0.26;
                    break;
                case "auth":
                    RingC1.Color = Color.FromRgb(0x7A, 0x5A, 0x18);
                    RingC2.Color = Color.FromRgb(0xF2, 0xC5, 0x4B);
                    RingC3.Color = Color.FromRgb(0xF7, 0xDF, 0x8E);
                    RingC4.Color = Color.FromRgb(0x8A, 0x6A, 0x1F);
                    ArcC1.Color = Color.FromRgb(0xFF, 0xE4, 0x9B);
                    ArcC2.Color = Color.FromRgb(0xF0, 0xC4, 0x5A);
                    OutC1.Color = Color.FromArgb(0x66, 0xF2, 0xC5, 0x4B);
                    OutC2.Color = Color.FromArgb(0x66, 0xE3, 0xA0, 0x41);
                    CoreRim.Stroke = new SolidColorBrush(Color.FromRgb(0x6B, 0x55, 0x24));
                    HaloC1.Color = Color.FromArgb(0x22, 0xF2, 0xC5, 0x4B);
                    CoreGlowC.Color = Color.FromArgb(0x4A, 0xF2, 0xC5, 0x4B);
                    CoreGlow.Opacity = 0.40;
                    text = Theme.IsDark ? Color.FromRgb(0xF5, 0xD6, 0x7E) : Color.FromRgb(0x86, 0x5C, 0x0E);
                    glowColor = Color.FromRgb(0xF2, 0xC5, 0x4B);
                    brightness = 0.24;
                    break;
                case "error":
                    RingC1.Color = Color.FromRgb(0x6E, 0x21, 0x26);
                    RingC2.Color = Color.FromRgb(0xE5, 0x6B, 0x73);
                    RingC3.Color = Color.FromRgb(0xFF, 0x9A, 0x93);
                    RingC4.Color = Color.FromRgb(0x8B, 0x3A, 0x45);
                    ArcC1.Color = Color.FromRgb(0xFF, 0xC0, 0xB8);
                    ArcC2.Color = Color.FromRgb(0xC9, 0x6A, 0x74);
                    CoreRim.Stroke = new SolidColorBrush(Color.FromRgb(0x5A, 0x27, 0x2C));
                    HaloC1.Color = Color.FromArgb(0x22, 0xE5, 0x6B, 0x73);
                    CoreGlowC.Color = Color.FromArgb(0x44, 0xE5, 0x6B, 0x73);
                    CoreGlow.Opacity = 0.35;
                    text = Theme.IsDark ? Color.FromRgb(0xFF, 0x9A, 0x93) : Color.FromRgb(0xC1, 0x27, 0x2D);
                    glowColor = Color.FromRgb(0xE5, 0x6B, 0x73);
                    brightness = 0.18;
                    break;
                default: // idle
                    // 未启动：靛蓝玻璃球，整套环光、球核、水体都从这个色相里取
                    RingC1.Color = Color.FromRgb(0x2E, 0x4F, 0xA8);
                    RingC2.Color = Color.FromRgb(0x7F, 0xA6, 0xFF);
                    RingC3.Color = Color.FromRgb(0x4A, 0x74, 0xE8);
                    RingC4.Color = Color.FromRgb(0xA9, 0xC2, 0xFF);
                    ArcC1.Color = Color.FromRgb(0xC4, 0xD5, 0xFF);
                    ArcC2.Color = Color.FromRgb(0x8F, 0xB2, 0xFF);
                    OutC1.Color = Color.FromArgb(0x33, 0x4F, 0x6E, 0xF7);
                    OutC2.Color = Color.FromArgb(0x33, 0x6C, 0x87, 0xFF);
                    CoreRim.Stroke = new SolidColorBrush(Color.FromRgb(0x45, 0x6B, 0xA8));
                    HaloC1.Color = Color.FromArgb(0x1E, 0x4F, 0x6E, 0xF7);
                    CoreGlowC.Color = Color.FromArgb(0x2A, 0x4F, 0x6E, 0xF7);
                    CoreGlow.Opacity = 0.26;
                    if (Theme.IsDark)
                    {
                        text = Color.FromRgb(0xB9, 0xC7, 0xF2);
                        glowColor = Color.FromRgb(0x4F, 0x6E, 0xF7);
                    }
                    else
                    {
                        // 明色主题：顶栏文字压在浅底上，要用深色才看得清
                        text = Color.FromRgb(0x22, 0x35, 0x5C);
                        glowColor = Color.FromRgb(0x4F, 0x6E, 0xF7);
                    }
                    brightness = 0.14;
                    break;
            }

            StateGlow.Color = glowColor;
            StateGlow.Opacity = mode == "run" ? 0.7 : 0.45;
            StateText.Foreground = new SolidColorBrush(text);
            if (RimC1 != null) RimC1.Color = Color.FromArgb(0x66, glowColor.R, glowColor.G, glowColor.B);
            if (CoreB1 != null) CoreB1.Color = Color.FromArgb(0xFF,
                (byte)Math.Min(255, glowColor.R / 3 + 0x14),
                (byte)Math.Min(255, glowColor.G / 3 + 0x1A),
                (byte)Math.Min(255, glowColor.B / 3 + 0x1C));
            if (CoreB2 != null) CoreB2.Color = Color.FromArgb(0xFF,
                (byte)(glowColor.R / 6 + 0x08),
                (byte)(glowColor.G / 6 + 0x0C),
                (byte)(glowColor.B / 6 + 0x10));
            // 球壳最外一档：暗色必须是压到近黑的状态色，明色再往浅玻璃改；两套都要写在同一条路径里，
            // 否则「明色改过、切回暗色没还原」就会在球壳外沿留一圈浅色带
            if (CoreB3 != null) CoreB3.Color = Color.FromArgb(0xFF,
                (byte)(glowColor.R / 12 + 0x04),
                (byte)(glowColor.G / 12 + 0x08),
                (byte)(glowColor.B / 12 + 0x0A));
            // 球内星云：暗色用状态色淡淡一层，明色压到极低透明度
            if (NebC1 != null) NebC1.Color = Color.FromArgb(0x2E,
                (byte)Math.Min(255, glowColor.R / 4 + 0x24),
                (byte)Math.Min(255, glowColor.G / 4 + 0x2E),
                (byte)Math.Min(255, glowColor.B / 4 + 0x36));
            if (NebC2 != null) NebC2.Color = Color.FromArgb(0x18,
                (byte)(glowColor.R / 8 + 0x10),
                (byte)(glowColor.G / 8 + 0x1A),
                (byte)(glowColor.B / 8 + 0x22));
            if (NebC3 != null) NebC3.Color = Color.FromArgb(0x0A, glowColor.R, glowColor.G, glowColor.B);

            // 盘心按钮跟随状态换底色：顶部亮、底部暗，描边取状态色半透明，文字提亮保证可读
            ApplyDiscColors(glowColor);
            ApplySeaColor(glowColor);
            ApplyOuterColors(glowColor);
            PaintDecor(glowColor);

            // 明色主题：球体也做浅色玻璃，不能留一层黑底
            if (!Theme.IsDark)
            {
                if (CoreB1 != null) CoreB1.Color = Mix(Color.FromRgb(0xFB, 0xFD, 0xFF), glowColor, 0.10);
                if (CoreB2 != null) CoreB2.Color = Mix(Color.FromRgb(0xE6, 0xF1, 0xFA), glowColor, 0.18);
                if (CoreB3 != null) CoreB3.Color = Mix(Color.FromRgb(0xC4, 0xDB, 0xEB), glowColor, 0.14);
                // 球内星云雾在浅底上要淡下来，不然整颗球偏灰
                if (NebC1 != null) NebC1.Color = Color.FromArgb(0x1A, 0x4F, 0x6E, 0xF7);
                if (NebC2 != null) NebC2.Color = Color.FromArgb(0x0C, 0x4A, 0x74, 0xE8);
                if (NebC3 != null) NebC3.Color = Color.FromArgb(0x06, 0x6C, 0x87, 0xFF);
                // 主环在浅底上不能是深色粗环，整体提亮成浅玻璃环
                if (RingC1 != null) RingC1.Color = Lighten(glowColor, 0.42);
                if (RingC2 != null) RingC2.Color = Lighten(glowColor, 0.68);
                if (RingC3 != null) RingC3.Color = Lighten(glowColor, 0.55);
                if (RingC4 != null) RingC4.Color = Lighten(glowColor, 0.30);
                // 球体描边要淡，深色描边会把玻璃球变成塑料球
                if (CoreRim != null) CoreRim.Stroke = new SolidColorBrush(Mix(glowColor, Color.FromRgb(0xFF, 0xFF, 0xFF), 0.45));
                if (RimC1 != null) RimC1.Color = Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF);
                if (CoreGlowC != null) CoreGlowC.Color = Color.FromArgb(0x3F, glowColor.R, glowColor.G, glowColor.B);
            }
            currentMode = mode;
            AnimateLayers(mode);
            BuildParticles(brightness);
        }

        // ---------------- 外层装饰层（程序生成） ----------------

        sealed class DecorArc
        {
            public Ellipse Ring;
            public RotateTransform Spin;
            public GradientStop A, B, C;
            public double Idle, Run;
            public bool Reverse;
            public double Bright;
            public double BaseOpacity;  // 建环时的原始透明度，重绘一律从这里推导，不在现值上累乘
            public bool Tick;          // 刻度环（用 TickBrush 而不是渐变）
        }

        sealed class DecorOrbit
        {
            public Grid Host;
            public RotateTransform Spin;
            public FrameworkElement Sprite;
            public double Idle, Run;
            public bool Reverse;
        }

        readonly List<DecorArc> decorArcs = new List<DecorArc>();
        readonly List<DecorOrbit> decorOrbits = new List<DecorOrbit>();
        static BitmapImage sparkBitmap;

        // 直径、粗细、透明度、占位长、空隙长、空闲一圈秒数、加速一圈秒数、方向(+1/-1)、取色亮度
        static readonly double[][] DecorSpec =
        {
            new[] { 288.0, 2.4, 0.42,  40.0, 220.0, 30.0,  9.0,  -1.0, 0.66 },
            new[] { 306.0, 1.4, 0.34,  16.0, 240.0, 44.0, 13.0,   1.0, 0.72 },
            new[] { 322.0, 1.8, 0.30, 120.0, 420.0, 58.0, 17.0,  -1.0, 0.60 },
            new[] { 270.0, 1.2, 0.30,   2.0,  14.0, 62.0, 20.0,   1.0, 0.40 },
            new[] { 244.0, 1.6, 0.34,  62.0, 200.0, 34.0, 11.0,  -1.0, 0.52 },
            new[] { 334.0, 1.0, 0.22,   8.0,  30.0, 74.0, 22.0,   1.0, 0.35 },
        };

        void BuildDecor()
        {
            if (Decor == null || decorArcs.Count > 0) return;
            Decor.Children.Clear();
            sparkBitmap = new BitmapImage(new Uri("pack://application:,,,/Assets/spark.png"));

            // 弧光：从里到外一道一道铺，粗细、虚线节奏、转速与方向都不一样
            foreach (double[] spec in DecorSpec)
            {
                Ellipse ring = new Ellipse
                {
                    Width = spec[0],
                    Height = spec[0],
                    StrokeThickness = spec[1],
                    Opacity = spec[2],
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    StrokeDashArray = new DoubleCollection(new[] { spec[3], spec[4] }),
                    CacheMode = new BitmapCache()
                };
                LinearGradientBrush lb = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                    RelativeTransform = new RotateTransform(0, 0.5, 0.5)
                };
                GradientStop a = new GradientStop(Colors.Transparent, 0.0);
                GradientStop b = new GradientStop(Color.FromArgb(0xC0, 0x00, 0xC2, 0xA8), 0.22);
                GradientStop c = new GradientStop(Color.FromArgb(0xA0, 0x00, 0xC2, 0xA8), 1.0);
                lb.GradientStops.Add(a);
                lb.GradientStops.Add(b);
                lb.GradientStops.Add(c);
                ring.Stroke = lb;

                RotateTransform spin = new RotateTransform(0);
                ring.RenderTransform = spin;

                DecorArc arc = new DecorArc
                {
                    Ring = ring,
                    Spin = spin,
                    A = a,
                    B = b,
                    C = c,
                    Idle = spec[5],
                    Run = spec[6],
                    Reverse = spec[7] < 0,
                    Bright = spec[8],
                    BaseOpacity = spec[2]
                };
                decorArcs.Add(arc);
                Decor.Children.Add(ring);
            }

            // 两道新的刻度环：一密一更密，反向慢转，把外圈做成三层刻度盘
            foreach (double[] spec in new[] { new[] { 318.0, 0.8, 0.26, 0.7, 7.0, 88.0, 26.0, 1.0 },
                                              new[] { 236.0, 1.0, 0.30, 1.2, 8.0, 66.0, 20.0, -1.0 } })
            {
                Ellipse ring = new Ellipse
                {
                    Width = spec[0],
                    Height = spec[0],
                    StrokeThickness = spec[1],
                    Opacity = spec[2],
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    StrokeDashArray = new DoubleCollection(new[] { spec[3], spec[4] }),
                    Stroke = (Brush)FindResource("TickBrush"),
                    CacheMode = new BitmapCache()
                };
                RotateTransform spin = new RotateTransform(0);
                ring.RenderTransform = spin;
                decorArcs.Add(new DecorArc
                {
                    Ring = ring,
                    Spin = spin,
                    Idle = spec[5],
                    Run = spec[6],
                    Reverse = spec[7] < 0,
                    BaseOpacity = spec[2],
                    Tick = true
                });
                Decor.Children.Add(ring);
            }

            // 轨道光点：内圈再补一颗贴球跑的小火花，外圈补两颗大一点的
            foreach (double[] spec in new[]
            {
                new[] { 196.0, 7.0,   0.55,  22.0, 6.0,  -1.0 },
                new[] { 300.0, 14.0,  0.72,  28.0, 8.5,  -1.0 },
                new[] { 330.0, 22.0,  0.80,  40.0, 12.0,  1.0 }
            })
            {
                Grid host = new Grid
                {
                    Width = spec[0],
                    Height = spec[0],
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5)
                };
                RotateTransform spin = new RotateTransform(0);
                host.RenderTransform = spin;

                Image sprite = new Image
                {
                    Source = sparkBitmap,
                    Width = spec[1],
                    Height = spec[1],
                    Opacity = spec[2],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -spec[1] / 2, 0, 0)
                };
                host.Children.Add(sprite);
                decorOrbits.Add(new DecorOrbit { Host = host, Spin = spin, Sprite = sprite, Idle = spec[3], Run = spec[4], Reverse = spec[5] < 0 });
                Decor.Children.Add(host);
            }

        }

        // 装饰层跟着状态色与主题走：暗色提亮、明色压饱和并降透明度，浅底上才看得见又不刺眼
        void PaintDecor(Color glow)
        {
            BuildDecor();
            bool dark = Theme.IsDark;
            Color w = Color.FromRgb(0xFF, 0xFF, 0xFF);

            foreach (DecorArc arc in decorArcs)
            {
                if (arc.Tick) continue; // 刻度环走 TickBrush，随主题字典换
                if (arc.A == null) continue;
                arc.A.Color = Colors.Transparent;
                // 暗底提亮就够；浅底必须先压回状态色再给一点透明，纯白弧在浅背景上等于没画
                Color main = dark ? Lighten(glow, arc.Bright) : Mix(glow, w, 0.12 + arc.Bright * 0.14);
                byte alpha = (byte)(dark ? 0xD8 : 0xF0);
                arc.B.Color = Color.FromArgb(alpha, main.R, main.G, main.B);
                arc.C.Color = Color.FromArgb((byte)(alpha * 0.72), main.R, main.G, main.B);
                arc.Ring.Opacity = dark ? arc.BaseOpacity : Math.Min(0.85, arc.BaseOpacity * 1.3);
            }
        }

        void SpinDecor(string mode)
        {
            BuildDecor();
            double k = mode == "run" ? 1.0 : mode == "busy" ? 0.62 : 0.0; // 0 表示用空闲速度
            foreach (DecorArc arc in decorArcs)
            {
                double sec = k > 0 ? arc.Run + (arc.Idle - arc.Run) * (1 - k) : arc.Idle;
                arc.Spin.BeginAnimation(RotateTransform.AngleProperty, Spin(sec, arc.Reverse));
            }
            foreach (DecorOrbit orbit in decorOrbits)
            {
                double sec = k > 0 ? orbit.Run + (orbit.Idle - orbit.Run) * (1 - k) : orbit.Idle;
                orbit.Spin.BeginAnimation(RotateTransform.AngleProperty, Spin(sec, orbit.Reverse));
            }
        }

        // 外层新增的几道弧光也跟状态色走，不然只有老环换色、新环永远是冷蓝，一眼看出是两套东西。
        // 暗色在深底上要提亮，明色在浅底上要压饱和，否则浅底上等于隐形。
        void ApplyOuterColors(Color glow)
        {
            bool dark = Theme.IsDark;
            Color w = Color.FromRgb(0xFF, 0xFF, 0xFF);

            if (dark)
            {
                if (Arc2C1 != null) Arc2C1.Color = Lighten(glow, 0.58);
                if (Arc2C2 != null) Arc2C2.Color = Lighten(glow, 0.30);
                if (Arc3C1 != null) Arc3C1.Color = Lighten(glow, 0.62);
                if (Arc3C2 != null) Arc3C2.Color = Lighten(glow, 0.34);
                if (Arc4C1 != null)
                {
                    Color c = Lighten(glow, 0.52);
                    Arc4C1.Color = Color.FromArgb(0x8C, c.R, c.G, c.B);
                }
            }
            else
            {
                if (Arc2C1 != null) Arc2C1.Color = Alpha(Mix(glow, w, 0.46), 0xE0);
                if (Arc2C2 != null) Arc2C2.Color = Alpha(Mix(glow, w, 0.20), 0xC0);
                if (Arc3C1 != null) Arc3C1.Color = Alpha(Mix(glow, w, 0.54), 0xE0);
                if (Arc3C2 != null) Arc3C2.Color = Alpha(Mix(glow, w, 0.26), 0xC0);
                if (Arc4C1 != null) Arc4C1.Color = Alpha(Mix(glow, w, 0.38), 0xC0);
                // 主弧光在浅底上也要压饱和，状态色本身是给深底调的
                if (ArcC1 != null) ArcC1.Color = Mix(glow, w, 0.44);
                if (ArcC2 != null) ArcC2.Color = Mix(glow, w, 0.16);
            }
        }

        static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

        void ApplyDiscColors(Color glowColor)
        {
            if (BtnG1 == null) return;
            if (Theme.IsDark)
            {
                BtnG1.Color = Color.FromArgb(0xFF,
                    (byte)Math.Min(255, glowColor.R / 3 + 0x1E),
                    (byte)Math.Min(255, glowColor.G / 3 + 0x22),
                    (byte)Math.Min(255, glowColor.B / 3 + 0x24));
                BtnG2.Color = Color.FromArgb(0xE8,
                    (byte)(glowColor.R / 9 + 0x06),
                    (byte)(glowColor.G / 9 + 0x0B),
                    (byte)(glowColor.B / 9 + 0x10));
            }
            else
            {
                // 明色主题：盘面是浅色玻璃，只带一点状态色，顶部更白、底部略深，做出厚度
                BtnG1.Color = Mix(Color.FromRgb(0xFD, 0xFE, 0xFF), glowColor, 0.14);
                BtnG2.Color = Mix(Color.FromRgb(0xDC, 0xEB, 0xF7), glowColor, 0.26);
            }

            if (ToggleText != null)
            {
                // 暗底用提亮字，浅底用压深字
                ToggleText.Foreground = new SolidColorBrush(Theme.IsDark
                    ? Color.FromArgb(0xFF,
                        (byte)((glowColor.R + 0xFF * 2) / 3),
                        (byte)((glowColor.G + 0xFF * 2) / 3),
                        (byte)((glowColor.B + 0xFF * 2) / 3))
                    : Darken(glowColor, 0.78));
            }
            if (ToggleSub != null)
            {
                // 盘里现在有翻涌的海浪，副标签要比盘面更亮/更深才压得住
                Color subC = Theme.IsDark ? Lighten(glowColor, 0.55) : Darken(glowColor, 0.52);
                ToggleSub.Foreground = new SolidColorBrush(Color.FromArgb(0xE6, subC.R, subC.G, subC.B));
            }
        }

        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromArgb(0xFF,
                (byte)(a.R * (1 - t) + b.R * t),
                (byte)(a.G * (1 - t) + b.G * t),
                (byte)(a.B * (1 - t) + b.B * t));
        }

        static Color Darken(Color c, double t)
        {
            return Color.FromArgb(0xFF,
                (byte)(c.R * (1 - t)),
                (byte)(c.G * (1 - t)),
                (byte)(c.B * (1 - t)));
        }

        void AnimateLayers(string mode)
        {
            double ring = mode == "run" ? 9 : mode == "busy" ? 5.5 : 28;
            double arc = mode == "run" ? 8 : mode == "busy" ? 4.5 : 24;
            double arc2 = mode == "run" ? 13 : mode == "busy" ? 8 : 32;
            double orbit1 = mode == "run" ? 6 : mode == "busy" ? 4 : 18;
            double orbit2 = mode == "run" ? 9.5 : mode == "busy" ? 6.5 : 26;
            double orbit3 = mode == "run" ? 13 : mode == "busy" ? 9 : 36;
            double orbit4 = mode == "run" ? 15 : mode == "busy" ? 10 : 40;
            double orbit5 = mode == "run" ? 7.5 : mode == "busy" ? 5.5 : 22;
            double orbit6 = mode == "run" ? 11 : mode == "busy" ? 8 : 30;

            RingSpin.BeginAnimation(RotateTransform.AngleProperty, Spin(ring, false));
            BrushSpin.BeginAnimation(RotateTransform.AngleProperty, Spin(ring * 1.9, true));
            ArcSpin.BeginAnimation(RotateTransform.AngleProperty, Spin(arc, false));
            ArcSpin2.BeginAnimation(RotateTransform.AngleProperty, Spin(arc2, true));
            ArcSpin3.BeginAnimation(RotateTransform.AngleProperty, Spin(arc * 1.7, true));
            ArcSpin4.BeginAnimation(RotateTransform.AngleProperty, Spin(ring * 2.6, false));
            TickSpin.BeginAnimation(RotateTransform.AngleProperty, Spin(mode == "run" ? 42 : 70, true));
            TickSpin2.BeginAnimation(RotateTransform.AngleProperty, Spin(mode == "run" ? 58 : 96, false));

            OrbitSpin1.BeginAnimation(RotateTransform.AngleProperty, Spin(orbit1, false));
            OrbitSpin2.BeginAnimation(RotateTransform.AngleProperty, Spin(orbit2, false));
            OrbitSpin3.BeginAnimation(RotateTransform.AngleProperty, Spin(orbit3, true));
            OrbitSpin4.BeginAnimation(RotateTransform.AngleProperty, Spin(orbit4, false));
            OrbitSpin5.BeginAnimation(RotateTransform.AngleProperty, Spin(orbit5, true));
            OrbitSpin6.BeginAnimation(RotateTransform.AngleProperty, Spin(orbit6, false));

            // 光环呼吸 + 内核脉动：幅度收窄，避免峰值时在球壳外糊出一圈亮边
            double lo = mode == "run" ? 0.20 : 0.09;
            double hi = mode == "run" ? 0.46 : 0.24;
            double sec = mode == "run" ? 2.2 : 4.0;
            Halo.BeginAnimation(OpacityProperty, new DoubleAnimation(lo, hi, TimeSpan.FromSeconds(sec))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            CoreGlow.Opacity = mode == "run" ? 0.5 : mode == "busy" ? 0.4 : 0.2;
            CoreGlowScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.92, 1.12, TimeSpan.FromSeconds(sec)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            CoreGlowScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.92, 1.12, TimeSpan.FromSeconds(sec)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

            SpinDecor(mode);
        }

        static DoubleAnimation Spin(double seconds, bool reverse)
        {
            DoubleAnimation a = reverse
                ? new DoubleAnimation(360, 0, TimeSpan.FromSeconds(seconds))
                : new DoubleAnimation(0, 360, TimeSpan.FromSeconds(seconds));
            a.RepeatBehavior = RepeatBehavior.Forever;
            return a;
        }

        // ---------------- 主题 ----------------

        void Theme_Click(object sender, RoutedEventArgs e) { Theme.Toggle(); }

        BitmapImage logoLight, logoDark;

        BitmapImage LogoFor(bool dark)
        {
            if (dark)
            {
                if (logoDark == null) logoDark = new BitmapImage(new Uri("pack://application:,,,/Assets/github-mark-dark.png"));
                return logoDark;
            }
            if (logoLight == null) logoLight = new BitmapImage(new Uri("pack://application:,,,/Assets/github-mark.png"));
            return logoLight;
        }

        // 设置页的深色开关：只在用户真的拨动时切主题，程序回写开关时不能反过来再切一次
        bool themeSyncing;

        void TglTray_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool on = TglTray.IsChecked == true;
            if (on == Options.CloseToTray) return;
            Options.CloseToTray = on;
            AppendLog(on
                ? "已在设置里开启「关闭窗口时收到托盘」：关窗不退出，加速继续"
                : "已在设置里关闭「关闭窗口时收到托盘」：下次关窗会退出并还原系统代理");
        }

        void TglDark_Changed(object sender, RoutedEventArgs e)
        {
            if (themeSyncing) return;
            bool dark = TglDark.IsChecked == true;
            if (dark != Theme.IsDark) Theme.Toggle();
        }

        // 背景底图：明暗各一张，整窗一张铺满（含标题栏区域）
        BitmapImage bgDark, bgLight;
        BitmapImage BackgroundFor(bool dark)
        {
            if (dark)
            {
                if (bgDark == null) bgDark = new BitmapImage(new Uri("pack://application:,,,/Assets/bg-deepspace.jpg"));
                return bgDark;
            }
            if (bgLight == null) bgLight = new BitmapImage(new Uri("pack://application:,,,/Assets/bg-light.jpg"));
            return bgLight;
        }

        // 主题只换资源字典，这里补上不随资源走的部分：贴图显隐、光晕强弱、日志配色、球的文字色
        void RefreshTheme()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(RefreshTheme));
                return;
            }
            if (ThemeBtn != null) ThemeBtn.Content = Theme.IsDark ? "\u263E" : "\u263C";
            // 窗外投影跟着主题走：暗色压黑更重，明色用淡蓝灰
            if (ShellShadow != null)
            {
                ShellShadow.Color = Theme.IsDark ? Color.FromRgb(0, 0, 0) : Color.FromRgb(0x0B, 0x22, 0x37);
                ShellShadow.Opacity = Theme.IsDark ? 0.32 : 0.14;
            }
            // 顶栏图标两套：明色白底黑猫，暗色深底白猫（就是常见的那张反色版）
            if (LogoImage != null)
                LogoImage.Source = LogoFor(Theme.IsDark);
            themeSyncing = true;
            if (TglDark != null) TglDark.IsChecked = Theme.IsDark;
            themeSyncing = false;
            if (BgImage != null)
            {
                BgImage.Source = BackgroundFor(Theme.IsDark);
                BgImage.Visibility = Visibility.Visible;
                BgImage.Opacity = Theme.IsDark ? 0.76 : 0.92;
            }
            if (AtmoLayer != null) AtmoLayer.Opacity = Theme.IsDark ? 0.30 : 0.55;
            if (CenterGlow != null) CenterGlow.Opacity = Theme.IsDark ? 1.0 : 0.7;
            if (Halo2 != null) Halo2.Opacity = Theme.IsDark ? 0.18 : 0.12;
            RecolorLog();
            BuildStarfield();
            BuildCoreStars();
            ApplyOrb(currentMode);
        }

        // ---------------- 动态星空 ----------------

        // 全窗口铺一层星点：位置随机、极慢漂移、各自节奏闪烁，另加几颗十字光芒星和偶发流星
        void BuildStarfield()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(BuildStarfield));
                return;
            }
            if (StarCanvas == null) return;
            StarCanvas.Children.Clear();
            stars.Clear();

            double w = StarCanvas.ActualWidth > 0 ? StarCanvas.ActualWidth : ActualWidth;
            double h = StarCanvas.ActualHeight > 0 ? StarCanvas.ActualHeight : ActualHeight;
            if (w <= 0 || h <= 0) return;

            Random r = new Random(20261224);
            starW = w; starH = h;
            // 底图自带星点，程序星点只留一半，两层叠一起才不会糊成一片
            int count = Theme.IsDark ? 78 : 96;
            for (int i = 0; i < count; i++)
            {
                double size = (i % 11 == 0) ? (Theme.IsDark ? 2.2 : 2.6) + r.NextDouble() * 1.8 : (Theme.IsDark ? 0.9 : 1.6) + r.NextDouble() * 1.6;
                Ellipse dot = new Ellipse { Width = size, Height = size, IsHitTestVisible = false, Opacity = 0 };
                dot.SetResourceReference(Shape.FillProperty, "StarBrush");
                Canvas.SetLeft(dot, r.NextDouble() * w);
                Canvas.SetTop(dot, r.NextDouble() * h);

                TranslateTransform tt = new TranslateTransform();
                dot.RenderTransform = tt;
                double drift = 50 + r.NextDouble() * 110;
                tt.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, (r.NextDouble() - 0.5) * 80, TimeSpan.FromSeconds(drift))
                    { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
                tt.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, -18 - r.NextDouble() * 46, TimeSpan.FromSeconds(drift * 1.3))
                    { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

                double lo = Theme.IsDark ? 0.12 : 0.20;
                double hi = Theme.IsDark ? 0.55 + r.NextDouble() * 0.45 : 0.52 + r.NextDouble() * 0.33;
                dot.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(lo, hi, TimeSpan.FromSeconds(1.4 + r.NextDouble() * 3.2))
                    { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(r.NextDouble() * 4) });

                StarCanvas.Children.Add(dot);
                stars.Add(dot);
            }

            // 十字光芒星：一横一竖两条极细光带交叉
            for (int i = 0; i < 5; i++)
            {
                double cx = 40 + r.NextDouble() * (w - 80);
                double cy = 30 + r.NextDouble() * (h - 60);
                double arm = 9 + r.NextDouble() * 8;
                Rectangle barH = new Rectangle { Width = arm * 2, Height = 1.1, IsHitTestVisible = false, Opacity = 0, RadiusX = 0.5, RadiusY = 0.5 };
                Rectangle barV = new Rectangle { Width = 1.1, Height = arm * 2, IsHitTestVisible = false, Opacity = 0, RadiusX = 0.5, RadiusY = 0.5 };
                barH.SetResourceReference(Shape.FillProperty, "StarBrush");
                barV.SetResourceReference(Shape.FillProperty, "StarBrush");
                Canvas.SetLeft(barH, cx - arm);
                Canvas.SetTop(barH, cy);
                Canvas.SetLeft(barV, cx);
                Canvas.SetTop(barV, cy - arm);
                double peak = Theme.IsDark ? 0.5 : 0.34;
                DoubleAnimation tw = new DoubleAnimation(0.08, peak, TimeSpan.FromSeconds(2.2 + r.NextDouble() * 2))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(r.NextDouble() * 3) };
                barH.BeginAnimation(OpacityProperty, tw);
                barV.BeginAnimation(OpacityProperty, tw.Clone());
                StarCanvas.Children.Add(barH);
                StarCanvas.Children.Add(barV);
            }
        }

        // 流星：从右上斜划向左下，尾巴指回起点，跑完自动移除
        void SpawnMeteor()
        {
            if (StarCanvas == null) return;
            if (rnd.NextDouble() > 0.6) return;
            double w = StarCanvas.ActualWidth, h = StarCanvas.ActualHeight;
            if (w <= 20 || h <= 20) return;

            Line ln = new Line
            {
                X1 = 0, Y1 = 0, X2 = 120 + rnd.NextDouble() * 70, Y2 = -(80 + rnd.NextDouble() * 50),
                StrokeThickness = 1.2 + rnd.NextDouble() * 0.8,
                Opacity = 0,
                IsHitTestVisible = false
            };
            ln.SetResourceReference(Shape.StrokeProperty, "StarTrailBrush");
            Canvas.SetLeft(ln, w * (0.25 + rnd.NextDouble() * 0.7));
            Canvas.SetTop(ln, h * (0.02 + rnd.NextDouble() * 0.4));

            TranslateTransform tt = new TranslateTransform();
            ln.RenderTransform = tt;
            StarCanvas.Children.Add(ln);

            double dur = 1.0 + rnd.NextDouble() * 0.6;
            tt.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, -(w * 0.55 + 200), TimeSpan.FromSeconds(dur)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, h * 0.55 + 160, TimeSpan.FromSeconds(dur)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });

            DoubleAnimationUsingKeyFrames fade = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromSeconds(dur)) };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(Theme.IsDark ? 0.9 : 0.6, KeyTime.FromPercent(0.25)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            fade.Completed += delegate { StarCanvas.Children.Remove(ln); };
            ln.BeginAnimation(OpacityProperty, fade);
        }

        // ---------------- 盘内水体 ----------------

        // 真实水面纹理：明色两版（浅蓝 / 浅薄荷）、暗色两版（深蓝 / 深薄荷），按主题与状态取
        BitmapImage WaterImage(bool dark, bool teal)
        {
            if (dark)
            {
                if (teal)
                {
                    if (waterDarkTeal == null) waterDarkTeal = new BitmapImage(new Uri("pack://application:,,,/Assets/water-dark-teal.jpg"));
                    return waterDarkTeal;
                }
                if (waterDark == null) waterDark = new BitmapImage(new Uri("pack://application:,,,/Assets/water-dark.jpg"));
                return waterDark;
            }
            if (teal)
            {
                if (waterLightTeal == null) waterLightTeal = new BitmapImage(new Uri("pack://application:,,,/Assets/water-light-teal.jpg"));
                return waterLightTeal;
            }
            if (waterLight == null) waterLight = new BitmapImage(new Uri("pack://application:,,,/Assets/water-light.jpg"));
            return waterLight;
        }

        ImageBrush MakeSeaBrush(double tile, bool teal, out TranslateTransform tx)
        {
            tx = new TranslateTransform();
            return new ImageBrush(WaterImage(Theme.IsDark, teal))
            {
                TileMode = TileMode.FlipXY,   // 镜像拼接，纹理接缝不会在水里拉出一条亮线
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, tile, tile),
                Stretch = Stretch.Fill,
                Transform = tx
            };
        }

        void StartSea()
        {
            if (SeaBody == null || seaStarted) return;
            seaStarted = true;
            seaBrushA = MakeSeaBrush(208, false, out seaTxA);
            seaBrushB = MakeSeaBrush(208, false, out seaTxB);
            SeaTexFront.Fill = seaBrushA;
            SeaTexBack.Fill = seaBrushB;
            BuildSeaFoam();
            ApplySeaColor(seaTint);
            StepSea();

            seaTimer.Interval = TimeSpan.FromMilliseconds(40);
            seaTimer.Tick += delegate { StepSea(); };
            seaTimer.Start();
        }

        // 浪尖泡沫：几团模糊白斑贴着水线漂，位置逐帧跟着水面走
        void BuildSeaFoam()
        {
            if (SeaFoam == null || seaFoam.Count > 0) return;
            double[] xs = { 6, 30, 54, 78, 104, 130, 154, 178, 202 };
            Random br = new Random(20261224);
            for (int i = 0; i < xs.Length; i++)
            {
                double w = 20 + br.NextDouble() * 22;
                double h = 4.5 + br.NextDouble() * 4.5;
                Ellipse el = new Ellipse
                {
                    Width = w,
                    Height = h,
                    Fill = new SolidColorBrush(Colors.White),
                    IsHitTestVisible = false
                };
                BlurEffect blur = new BlurEffect { Radius = 6.5 };
                blur.Freeze();
                el.Effect = blur;
                SeaFoam.Children.Add(el);
                seaFoam.Add(el);
                seaFoamX.Add(xs[i]);
                seaFoamW.Add(w);
                seaFoamH.Add(h);
                seaFoamSpd.Add(0.12 + br.NextDouble() * 0.2);
                seaFoamDy.Add(0.5 + br.NextDouble() * 5.5);
            }
        }

        double SeaSurfaceY(double x)
        {
            double tide = 2.4 * Math.Sin(seaPhase * 0.55);
            double y = 131 + tide
                + 3.4 * Math.Sin(x * 0.075 + seaPhase * 1.15)
                + 1.6 * Math.Sin(x * 0.155 - seaPhase * 1.6 + 1.2);
            double ed = Math.Abs(x - 104) / 104.0;
            if (ed > 0) y += Math.Pow(ed, 6) * 18;   // 两端抬起，贴合球弧
            return y;
        }

        // 水体 = 真实水面纹理（两层错向滚动）+ 体积渐变 + 折射亮边 + 浪尖泡沫；水面形状逐帧重算
        void StepSea()
        {
            if (!seaStarted || SeaBody == null) return;
            seaPhase += 0.14;

            List<Point> top = new List<Point>(100);
            for (double x = -15; x <= 225; x += 2) top.Add(new Point(x, SeaSurfaceY(x)));

            StreamGeometry body = new StreamGeometry();
            using (StreamGeometryContext ctx = body.Open())
            {
                ctx.BeginFigure(top[0], true, true);
                for (int i = 1; i < top.Count; i++) ctx.LineTo(top[i], true, false);
                ctx.LineTo(new Point(225, 214), true, false);
                ctx.LineTo(new Point(-15, 214), true, false);
            }
            body.Freeze();
            SeaBody.Clip = body;

            PathGeometry edge = new PathGeometry();
            PathFigure fig = new PathFigure { StartPoint = top[0], IsClosed = false, IsFilled = false };
            fig.Segments.Add(new PolyLineSegment(new PointCollection(top), true));
            edge.Figures.Add(fig);
            edge.Freeze();
            SeaEdge.Data = edge;
            SeaEdgeSoft.Data = edge;

            // 一层贴图铺满盘面（不做平铺，就没有拼接缝），只在水里轻微漂移；翻涌靠水面形状与泡沫
            seaTxA.X = 3.5 * Math.Sin(seaPhase * 0.42);
            seaTxA.Y = 4.5 * Math.Sin(seaPhase * 1.05);
            seaTxB.X = 2.5 * Math.Sin(seaPhase * 0.33 + 2.1);
            seaTxB.Y = -3.5 * Math.Sin(seaPhase * 0.8 + 1.4);
            if (SeaBob != null) SeaBob.Y = 1.6 * Math.Sin(seaPhase * 0.62);

            for (int i = 0; i < seaFoam.Count; i++)
            {
                double fx = seaFoamX[i] - seaFoamSpd[i];
                if (fx < -22) fx += 240;
                seaFoamX[i] = fx;
                double fy = SeaSurfaceY(Math.Max(0, Math.Min(208, fx))) + seaFoamDy[i];
                Canvas.SetLeft(seaFoam[i], fx - seaFoamW[i] * 0.5);
                Canvas.SetTop(seaFoam[i], fy - seaFoamH[i] * 0.5);
            }
        }

        void ApplySeaColor(Color glow)
        {
            seaTint = glow;
            if (!seaStarted || SeaTintRect == null) return;

            bool dark = Theme.IsDark;
            // 加速中是薄荷青，水也换薄荷版贴图，不然一整块蓝水跟环光打架
            bool teal = seaTint.R < 0x60 && seaTint.G > 0x90 && seaTint.B > 0x80;
            BitmapImage img = WaterImage(dark, teal);
            if (seaBrushA != null && !ReferenceEquals(seaBrushA.ImageSource, img))
            {
                seaBrushA.ImageSource = img;
                seaBrushB.ImageSource = img;
            }
            SeaTexBack.Opacity = dark ? 0.30 : 0.26;
            // 纹理只当细节层，露出太多会变成碎闪；水体的主体由下面的体积渐变和泡沫承担
            SeaTexFront.Opacity = dark ? 0.62 : 0.44;

            // 水色：明色浅水、暗色深水，都往状态色偏一点
            Color baseC = dark ? Mix(Color.FromRgb(0x0C, 0x24, 0x46), glow, 0.42)
                               : Mix(Color.FromRgb(0xEA, 0xF2, 0xFF), glow, 0.30);
            SeaTintRect.Fill = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x24 : (byte)0x24, baseC.R, baseC.G, baseC.B));

            // 体积：水面清亮，越往下越深；明色这一版压得很轻，不然浅水会被压成石头灰
            Color deep = dark ? Mix(Color.FromRgb(0x02, 0x08, 0x12), glow, 0.22)
                              : Mix(Color.FromRgb(0x6E, 0x8A, 0xBE), glow, 0.18);
            LinearGradientBrush depth = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1)
            };
            depth.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, deep.R, deep.G, deep.B), 0.0));
            depth.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x24 : (byte)0x12, deep.R, deep.G, deep.B), 0.55));
            depth.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)0x44 : (byte)0x26, deep.R, deep.G, deep.B), 1.0));
            SeaDepthRect.Fill = depth;

            // 浪尖泡沫：明色几乎纯白一片压在水线上，暗色收一点，免得糊成一块灰
            for (int i = 0; i < seaFoam.Count; i++)
                seaFoam[i].Opacity = dark ? 0.34 + (i % 3) * 0.10 : 0.72 + (i % 3) * 0.07;

            // 水面折射亮边（不是浪花本身，浪花在纹理里）
            Color edgeC = Mix(Color.FromRgb(0xFF, 0xFF, 0xFF), glow, dark ? 0.35 : 0.22);
            SeaEdge.Stroke = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x8C : (byte)0x84, edgeC.R, edgeC.G, edgeC.B));
            SeaEdgeSoft.Stroke = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x3E : (byte)0x44, edgeC.R, edgeC.G, edgeC.B));
        }

        static Color Lighten(Color c, double t)
        {
            return Color.FromArgb(0xFF,
                (byte)(c.R + (255 - c.R) * t),
                (byte)(c.G + (255 - c.G) * t),
                (byte)(c.B + (255 - c.B) * t));
        }

        void StartBackdrop()
        {
            if (BgZoom == null) return;
            BgZoom.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(1.02, 1.16, TimeSpan.FromSeconds(28)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            BgZoom.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(1.02, 1.16, TimeSpan.FromSeconds(28)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            // 贴图本身的明暗交给 RefreshTheme 定死，这里不再叠一层透明度动画，免得换主题后亮度对不上
            if (Halo2 != null)
                Halo2.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.18, 0.34, TimeSpan.FromSeconds(7.5)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            BuildCoreStars();
        }

        // 球内星点：几十颗极小的光点，原地闪烁
        void BuildCoreStars()
        {
            if (CoreStars == null) return;
            CoreStars.Children.Clear();
            Random rnd = new Random(20261223);
            double radius = 88;
            for (int i = 0; i < 16; i++)
            {
                double angle = rnd.NextDouble() * Math.PI * 2;
                double dist = Math.Sqrt(rnd.NextDouble()) * radius;
                double size = 2 + rnd.NextDouble() * 3.6;
                UIElement el;
                // 暗底用白色光斑贴图，浅底换成深蓝实心点，否则明色里一片看不见
                if (Theme.IsDark && spark != null)
                    el = new Image { Source = spark, Width = size, Height = size };
                else
                    el = new Ellipse
                    {
                        Width = size,
                        Height = size,
                        Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0x3C, 0x6C, 0x99))
                    };
                el.IsHitTestVisible = false;
                el.Opacity = 0;
                Canvas.SetLeft(el, 98 + Math.Cos(angle) * dist - size / 2);
                Canvas.SetTop(el, 98 + Math.Sin(angle) * dist - size / 2);
                DoubleAnimation tw = new DoubleAnimation(0.06, 0.34 + rnd.NextDouble() * 0.3, TimeSpan.FromSeconds(1.6 + rnd.NextDouble() * 2))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromSeconds(rnd.NextDouble() * 3)
                };
                el.BeginAnimation(OpacityProperty, tw);
                CoreStars.Children.Add(el);
            }
        }

        // 背景漂浮粒子：位置随机、上浮 + 横向漂移 + 明暗闪烁
        void BuildParticles(double brightness)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<double>(BuildParticles), brightness);
                return;
            }
            if (ParticleCanvas == null) return;
            currentBrightness = brightness;

            ParticleCanvas.Children.Clear();
            particles.Clear();

            double w = ParticleCanvas.ActualWidth > 0 ? ParticleCanvas.ActualWidth : ActualWidth;
            double h = ParticleCanvas.ActualHeight > 0 ? ParticleCanvas.ActualHeight : ActualHeight;
            if (w <= 0 || h <= 0) return;

            Random rnd = new Random(20261223);
            int count = 40;
            for (int i = 0; i < count; i++)
            {
                double size = 2 + rnd.NextDouble() * 7;
                FrameworkElement img;
                if (Theme.IsDark)
                {
                    img = new Image { Source = spark, Width = size, Height = size, Opacity = 0, IsHitTestVisible = false };
                }
                else
                {
                    // 明色底上白色贴图看不见，换成深蓝灰实心点
                    Ellipse dot = new Ellipse { Width = size * 0.75, Height = size * 0.75, Opacity = 0, IsHitTestVisible = false };
                    dot.SetResourceReference(Shape.FillProperty, "StarBrush");
                    img = dot;
                }
                double x = rnd.NextDouble() * w;
                double y = rnd.NextDouble() * h;
                Canvas.SetLeft(img, x);
                Canvas.SetTop(img, y);

                TranslateTransform tt = new TranslateTransform();
                img.RenderTransform = tt;

                double dur = 6 + rnd.NextDouble() * 10;
                double rise = -(120 + rnd.NextDouble() * 220);
                DoubleAnimation up = new DoubleAnimation(0, rise, TimeSpan.FromSeconds(dur))
                { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(rnd.NextDouble() * dur) };
                DoubleAnimation drift = new DoubleAnimation(0, -30 + rnd.NextDouble() * 60, TimeSpan.FromSeconds(dur * 1.4))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
                tt.BeginAnimation(TranslateTransform.YProperty, up);
                tt.BeginAnimation(TranslateTransform.XProperty, drift);

                double peak = brightness * (0.5 + rnd.NextDouble() * 0.9);
                DoubleAnimationUsingKeyFrames fade = new DoubleAnimationUsingKeyFrames
                {
                    Duration = new Duration(TimeSpan.FromSeconds(dur)),
                    RepeatBehavior = RepeatBehavior.Forever,
                    BeginTime = TimeSpan.FromSeconds(rnd.NextDouble() * dur)
                };
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(peak, KeyTime.FromPercent(0.45)));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
                img.BeginAnimation(OpacityProperty, fade);

                ParticleCanvas.Children.Add(img);
                particles.Add(img);
            }
        }

        // 状态切换时的扩散涟漪
        void PlayRipples(Color color)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<Color>(PlayRipples), color);
                return;
            }
            if (WaveLayer == null) return;

            for (int i = 0; i < 3; i++)
            {
                Ellipse ring = new Ellipse
                {
                    Width = 208,
                    Height = 208,
                    StrokeThickness = 1.6,
                    Stroke = new SolidColorBrush(color),
                    Opacity = 0,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(ring, 75);
                Canvas.SetTop(ring, 75);
                WaveLayer.Children.Add(ring);

                double delay = i * 0.28;
                DoubleAnimation growX = new DoubleAnimation(186, 336, TimeSpan.FromSeconds(1.6)) { BeginTime = TimeSpan.FromSeconds(delay) };
                DoubleAnimation growY = new DoubleAnimation(186, 336, TimeSpan.FromSeconds(1.6)) { BeginTime = TimeSpan.FromSeconds(delay) };
                DoubleAnimation fade = new DoubleAnimation(0.55, 0, TimeSpan.FromSeconds(1.5)) { BeginTime = TimeSpan.FromSeconds(delay) };
                DoubleAnimation moveL = new DoubleAnimation(75, 0, TimeSpan.FromSeconds(1.6)) { BeginTime = TimeSpan.FromSeconds(delay) };
                DoubleAnimation moveT = new DoubleAnimation(75, 0, TimeSpan.FromSeconds(1.6)) { BeginTime = TimeSpan.FromSeconds(delay) };

                Ellipse captured = ring;
                fade.Completed += delegate { WaveLayer.Children.Remove(captured); };

                ring.BeginAnimation(WidthProperty, growX);
                ring.BeginAnimation(HeightProperty, growY);
                ring.BeginAnimation(OpacityProperty, fade);
                ring.BeginAnimation(Canvas.LeftProperty, moveL);
                ring.BeginAnimation(Canvas.TopProperty, moveT);
            }
        }

        void SetState(string state, string sub, string mode, Color ripple)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { SetState(state, sub, mode, ripple); }));
                return;
            }
            StateText.Text = state;
            StateSub.Text = sub;
            ApplyOrb(mode);
            if (ripple.A > 0) PlayRipples(ripple);
            UpdateToggleButton();
            if (tray != null) tray.SetTip("GitHub 加速器 · " + state);
            // 在托盘里静默点的加速，要是走到需要授权/失败，就把窗口拉起来让人看见
            if ((mode == "auth" || mode == "error") && IsVisible == false) ShowFromTray();
        }

        bool IsRunning()
        {
            return StateText.Text == "加速中" || StateText.Text == "启动中";
        }

        // 盘心按钮：未加速显示「启动」，加速中显示「停止」；忙碌 / 待授权 / 失败各有自己的文案
        void UpdateToggleButton()
        {
            if (busy)
            {
                ToggleText.Text = "启动中";
                ToggleSub.Text = "正在测速选 IP";
                BtnToggle.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "启动中");
                return;
            }
            string state = StateText.Text;
            if (state == "待授权")
            {
                ToggleText.Text = "授权";
                ToggleSub.Text = "再点一次重试";
                BtnToggle.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "授权");
                return;
            }
            if (state == "失败")
            {
                ToggleText.Text = "重试";
                ToggleSub.Text = "看日志排错";
                BtnToggle.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "重试");
                return;
            }
            bool running = IsRunning();
            ToggleText.Text = running ? "停止" : "启动";
            ToggleSub.Text = running ? "点一下结束" : "点一下开始";
            BtnToggle.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, running ? "停止加速" : "启动加速");
        }

        void SetBusy(bool b)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { SetBusy(b); }));
                return;
            }
            busy = b;
            BtnToggle.IsEnabled = !b;
            UpdateToggleButton();
        }

        void RefreshStats()
        {
            if (previewing) return;
            if (IsRunning())
            {
                string ip = Core.PickIp("github.com");
                StateIp.Text = (ip.Length > 0 ? ip : "—") + " · " + proxy.Port;
                double mb = ProxyServer.TotalBytes / 1048576.0;
                StatLine.Text = "本次已转发 " + mb.ToString("0.0") + " MB · 本地代理 127.0.0.1:" + proxy.Port;
                TxtPort.Text = "127.0.0.1:" + proxy.Port;
                TxtIp.Text = (ip.Length > 0 ? ip : "—");
                TxtBytes.Text = mb.ToString("0.0") + " MB";
            }
            else
            {
                StateIp.Text = "—";
                StatLine.Text = "尚未接管流量，系统代理为直连";
                TxtPort.Text = "—";
                TxtIp.Text = "—";
                TxtBytes.Text = "0.0 MB";
            }
        }

        // ---------------- 动作 ----------------

        void Toggle_Click(object sender, RoutedEventArgs e)
        {
            if (IsRunning()) { StopFlow(); return; }
            if (busy) return;
            Thread t = new Thread(delegate() { RunAccelerate(true); });
            t.IsBackground = true;
            t.Start();
        }

        void Open_Click(object sender, RoutedEventArgs e)
        {
            Thread t = new Thread(delegate()
            {
                RunAccelerate(false);
                Launch("https://github.com/");
            });
            t.IsBackground = true;
            t.Start();
        }

        void RunAccelerate(bool openAfter)
        {
            // 程序以 asInvoker 运行，双击即可打开；只有「首次装根证书」这一步需要管理员。
            // 装过证书的机器，普通账户点启动不会再弹 UAC。
            if (Core.NeedsElevation())
            {
                AppendLog("首次使用需要把根证书装进系统信任列表，这一步需要管理员：正在以管理员身份重新启动，请在弹窗里点「是」");
                SetState("等待授权", "请在弹窗中点「是」完成首次配置", "busy", Color.FromArgb(0x99, 0xE3, 0xB3, 0x41));
                App.ReleaseSingleInstance();
                if (Core.TryRelaunchElevated("-auto"))
                {
                    AppendLog("已拉起管理员实例，本窗口关闭；授权完成后会自动开始加速");
                    Dispatcher.BeginInvoke(new Action(delegate { exiting = true; Close(); }));
                    return;
                }
                App.ReacquireSingleInstance();
                AppendLog("已取消管理员授权，未安装根证书，加速无法生效；下次点启动会再弹一次");
                SetState("待授权", "需要授权一次才能完成首次配置", "auth", Color.FromArgb(0x99, 0xE3, 0xB3, 0x41));
                SetBusy(false);
                return;
            }

            SetBusy(true);
            SetState("启动中", "正在测速选择最优 IP", "busy", Color.FromArgb(0x99, 0xE3, 0xB3, 0x41));
            try
            {
                Core.SnapshotProxy();
                AppendLog("开始加速：载入证书 → 测速 → 启动本地代理 → 下发系统代理");

                X509Certificate2 cert = Core.LoadProxyCert();
                if (cert == null)
                {
                    AppendLog("证书不可用，已终止");
                    SetState("失败", "证书不可用", "error", Color.FromArgb(0x99, 0xE5, 0x6B, 0x73));
                    SetBusy(false);
                    return;
                }

                Core.RunSpeedTest(delegate(int done, int total)
                {
                    SetProgress("测速 " + done + " / " + total);
                });
                SetProgress("");

                int rm = Core.RemoveHostsBlock();
                if (rm > 0) AppendLog("已清理旧版 hosts 记录 " + rm + " 条");

                proxy.Stop();
                Thread.Sleep(200);
                try { proxy.Start(cert); }
                catch (Exception ex)
                {
                    AppendLog("本地端口启动失败：" + ex.Message);
                    SetState("失败", "本地端口被占用", "error", Color.FromArgb(0x99, 0xE5, 0x6B, 0x73));
                    SetBusy(false);
                    return;
                }

                Core.EnablePac(proxy.Port);
                Core.FlushDns();

                ProxyServer.TotalBytes = 0;
                SetState("加速中", "github.com 已连通", "run", Color.FromArgb(0x99, 0x3F, 0xB9, 0x50));
                AppendLog("加速已生效：浏览器直接访问 github.com 即可（首次请重开浏览器）");
                AppendLog("本地代理入口：http://127.0.0.1:" + proxy.Port + "/");

                if (openAfter)
                {
                    Thread.Sleep(600);
                    Launch("https://github.com/");
                }
            }
            catch (Exception ex)
            {
                AppendLog("加速失败：" + ex.Message);
                SetState("失败", "加速过程中出现异常", "error", Color.FromArgb(0x99, 0xE5, 0x6B, 0x73));
            }
            finally
            {
                SetBusy(false);
                SetProgress("");
            }
        }

        void StopFlow()
        {
            proxy.Stop();
            Core.RestoreProxy();
            SetState("已停止", "系统代理已还原", "idle", Color.FromArgb(0x66, 0x8B, 0x97, 0xA6));
            AppendLog("已停止：代理进程关闭，系统代理已还原为加速前的设置");
        }

        void Test_Click(object sender, RoutedEventArgs e)
        {
            MoreMenu.IsOpen = false;
            if (busy) return;
            Thread t = new Thread(delegate()
            {
                SetBusy(true);
                AppendLog("开始重新测速...");
                Core.RunSpeedTest(delegate(int done, int total) { SetProgress("测速 " + done + " / " + total); });
                SetProgress("");
                AppendLog("测速完成，新 IP 已用于后续请求");
                SetBusy(false);
            });
            t.IsBackground = true;
            t.Start();
        }

        void Reset_Click(object sender, RoutedEventArgs e)
        {
            MoreMenu.IsOpen = false;
            proxy.Stop();
            Core.DisablePac();
            Core.ForgetProxySnapshot();
            int n = Core.RemoveHostsBlock();
            Core.FlushDns();
            Core.SetGitMirror(false);
            Core.SetAutoStart(false, Environment.ProcessPath);
            TglAuto.IsChecked = false;
            TglGit.IsChecked = false;
            SetState("已恢复", "系统代理为直连", "idle", Color.FromArgb(0x66, 0x8B, 0x97, 0xA6));
            AppendLog("已恢复默认：代理关闭、系统代理清除、hosts 清理 " + n + " 条、git 镜像与开机自启移除");
        }

        void Mirror_Click(object sender, RoutedEventArgs e)
        {
            MoreMenu.IsOpen = false;
            string repo = Const.RepoOwner + "/" + Const.RepoName;
            string cmd =
                "git clone https://" + Const.MirrorHost + "/https://github.com/" + repo + ".git\r\n" +
                "curl -L -o app.exe https://" + Const.MirrorHost + "/https://github.com/" + repo +
                "/releases/download/v" + Const.Version + "/GitHubAccelerator.exe";
            try
            {
                Clipboard.SetText(cmd);
                AppendLog("镜像命令已复制到剪贴板");
            }
            catch { AppendLog("写入剪贴板失败"); }
        }

        void Update_Click(object sender, RoutedEventArgs e)
        {
            MoreMenu.IsOpen = false;
            Thread t = new Thread(delegate()
            {
                AppendLog("正在检查更新...");
                Core.UpdateInfo info = Core.CheckUpdate();
                if (info == null) { AppendLog("检查更新失败（网络不可用）"); return; }
                AppendLog("最新版本：" + info.Tag);

                if (info.Tag.TrimStart('v', 'V') == Const.Version)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        MessageBox.Show(this, "已是最新版本 " + info.Tag, "检查更新");
                    }));
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (MessageBox.Show(this, "发现新版本 " + info.Tag + "，是否打开下载页？", "检查更新",
                            MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                        {
                            Launch(info.Url);
                        }
                    }));
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        void Help_Click(object sender, RoutedEventArgs e)
        {
            MoreMenu.IsOpen = false;
            string msg =
                "使用说明\n\n" +
                "1. 点「启动加速」：载入本机证书 → 测速选最优 IP → 启动本地代理 → 下发系统代理。\n" +
                "2. 首次使用后请完全关闭浏览器再打开（让浏览器加载新证书与代理设置）。\n" +
                "3. 同一个按钮再点一次就是「停止加速」，关闭窗口也会还原加速前的系统代理。\n" +
                "4. 「恢复默认」会额外清掉 hosts 残留、git 镜像与开机自启。\n" +
                "5. git 克隆/拉取不稳时，到设置页打开「git 走镜像克隆 / 拉取」。\n" +
                "6. 只转发 github.com 及 GitHub 相关域名，其它网站直连，不影响正常上网。\n\n" +
                "原理：本机对 github.com 的 TLS 握手按 SNI 拦截，代理改为与本机建立 TLS、\n" +
                "再以不带 SNI 的方式连接最优 IP，因此页面能正常打开。";
            MessageBox.Show(this, msg, "使用说明");
        }

        void ClearLog_Click(object sender, RoutedEventArgs e)
        {
            LogStack.Children.Clear();
        }

        void CopyLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (TextBlock tb in LogStack.Children)
                {
                    sb.AppendLine(tb.Text);
                }
                Clipboard.SetText(sb.ToString());
                AppendLog("日志已复制到剪贴板");
            }
            catch { AppendLog("写入剪贴板失败"); }
        }

        void TglAuto_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            Core.SetAutoStart(TglAuto.IsChecked == true, Environment.ProcessPath);
        }

        void TglGit_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            Core.SetGitMirror(TglGit.IsChecked == true);
        }

        void SetProgress(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(SetProgress), text);
                return;
            }
            ProgressText.Text = text;
        }

        // ---------------- 截图用 ----------------

        // 预设一个外观状态（不触发任何网络动作），只用于出图
        public void PreviewState(string mode)
        {
            previewing = true;
            if (mode == "auth")
            {
                // 首次使用、当前账户非管理员且根证书未装：点启动后停在「等待授权」
                busy = false; BtnToggle.IsEnabled = true;
                StateText.Text = "待授权";
                StateSub.Text = "需要授权一次才能完成首次配置";
                StateIp.Text = "—";
                StatLine.Text = "已在弹窗请求管理员权限，点「是」即可完成安装";
                ApplyOrb("auth");
                UpdateToggleButton();
            }
            else if (mode == "run")
            {
                busy = false; BtnToggle.IsEnabled = true;
                StateText.Text = "加速中";
                StateSub.Text = "github.com 已连通";
                StateIp.Text = "20.205.243.166 · 8848";
                StatLine.Text = "本次已转发 12.6 MB · 本地代理 127.0.0.1:8848";
                proxy.Port = 8848;
                ApplyOrb("run");
                UpdateToggleButton();
            }
            else if (mode == "busy")
            {
                busy = true; BtnToggle.IsEnabled = false;
                StateText.Text = "启动中";
                StateSub.Text = "正在测速选择最优 IP";
                StateIp.Text = "20.205.243.166 · 8848";
                StatLine.Text = "正在接管流量，约需 10–30 秒";
                ApplyOrb("busy");
                UpdateToggleButton();
            }
            else
            {
                busy = false; BtnToggle.IsEnabled = true;
                StateText.Text = "未启动";
                StateSub.Text = "等待启动";
                StateIp.Text = "—";
                StatLine.Text = "尚未接管流量，系统代理为直连";
                ApplyOrb("idle");
                UpdateToggleButton();
            }
        }

        // 截图用：切到设置页 / 展示更多菜单（不弹独立 Popup，改成同窗口内嵌以便渲染）
        public void PreviewPage(string page)
        {
            if (string.IsNullOrEmpty(page)) return;
            previewing = true;
            if (page == "settings")
            {
                SettingsPage.Visibility = Visibility.Visible;
                SettingsPage.Opacity = 1;
            }
            else if (page == "menu")
            {
                Border menu = MoreMenu.Child as Border;
                MoreMenu.IsOpen = false;
                MoreMenu.Child = null;
                if (menu != null)
                {
                    Grid root = Content as Grid;
                    if (root != null)
                    {
                        menu.HorizontalAlignment = HorizontalAlignment.Right;
                        menu.VerticalAlignment = VerticalAlignment.Top;
                        menu.Margin = new Thickness(0, 50, 28, 0);
                        root.Children.Add(menu);
                        Grid.SetRowSpan(menu, 4);
                    }
                }
            }
        }

        // 截图用：托盘右键菜单（不弹真窗口，只在内存里排好版渲染）
        public bool ShotTrayMenu(string path)
        {
            TrayMenu menu = new TrayMenu(this, StateText.Text, IsRunning());
            System.Windows.Media.Imaging.RenderTargetBitmap bmp = menu.RenderToBitmap();
            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (FileStream fs = new FileStream(path, FileMode.Create))
            {
                enc.Save(fs);
            }
            return true;
        }

        // 把窗口内容自己渲染成 PNG（不依赖桌面是否可见 / 是否锁屏）
        // 返回 false 表示窗口还没完成布局（尺寸为 0），由调用方重试
        public bool ShotSave(string path)
        {
            // 渲染整窗（根 Grid 无偏移），再按 ShellHost 的 Margin 裁出卡片区域。
            // 直接 Render(ShellHost) 会带上 18px 视觉偏移，导致左上留白、右下被裁一截。
            FrameworkElement shell = ShellHost;
            FrameworkElement root = this;
            if (root == null) return false;
            root.UpdateLayout();
            int winW = (int)Math.Round(root.ActualWidth);
            int winH = (int)Math.Round(root.ActualHeight);
            if (winW <= 0 || winH <= 0) return false;

            Thickness m = shell != null ? shell.Margin : new Thickness(0);
            int px = (int)Math.Round(m.Left);
            int py = (int)Math.Round(m.Top);
            int w = (int)Math.Max(1, winW - px - Math.Round(m.Right));
            int h = (int)Math.Max(1, winH - py - Math.Round(m.Bottom));

            RenderTargetBitmap full = new RenderTargetBitmap(winW, winH, 96, 96, PixelFormats.Pbgra32);
            full.Render(root);
            CroppedBitmap bmp = new CroppedBitmap(full, new Int32Rect(px, py, w, h));

            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (FileStream fs = new FileStream(path, FileMode.Create))
            {
                enc.Save(fs);
            }
            return true;
        }
    }
}










using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Adb.GitHubAccelerator.Shared;

namespace Adb.GitHubAccelerator
{
    public partial class App : Application
    {
        static Mutex single;

        // 已经在托盘里跑的时候，再双击一次 exe 不应该只弹一句「已经在运行」，而是把原来那扇窗拉出来
        const string ActivateEventName = "GitHubAccelerator.Activate";
        static EventWaitHandle activateEvent;
        static RegisteredWaitHandle activateWait;
        static MainWindow winRef;

        static void InstallActivateWait()
        {
            if (activateEvent == null || winRef == null || activateWait != null) return;
            activateWait = ThreadPool.RegisterWaitForSingleObject(activateEvent, delegate
            {
                MainWindow w = winRef;
                if (w != null) w.Dispatcher.BeginInvoke(new Action(delegate { w.ShowFromTray(); }));
            }, null, Timeout.Infinite, false);
        }

        // 提权重启前必须先放掉单实例锁，否则新实例会被判成「已在运行」而直接退出
        public static bool ReleaseSingleInstance()
        {
            try { if (activateWait != null) { activateWait.Unregister(null); activateWait = null; } } catch { }
            try { if (single != null) { single.ReleaseMutex(); return true; } } catch { }
            return false;
        }

        // 用户取消 UAC 时把锁重新拿回来，当前窗口继续可用，叫醒监听也重新挂上
        public static void ReacquireSingleInstance()
        {
            try { if (single != null) single.WaitOne(0); } catch { }
            InstallActivateWait();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            bool auto = false;
            bool headless = false;
            string shotPath = null;
            string shotState = null;
            string shotPage = null;
            string themeArg = null;
            string peelArg = null;
            for (int i = 0; i < e.Args.Length; i++)
            {
                string a = e.Args[i];
                if (string.Equals(a, "-selftest", StringComparison.OrdinalIgnoreCase)) { SelfTest(); Shutdown(); return; }
                if (string.Equals(a, "-update", StringComparison.OrdinalIgnoreCase)) { UpdateCheck(); Shutdown(); return; }
                if (string.Equals(a, "-serve", StringComparison.OrdinalIgnoreCase)) { headless = true; break; }
                if (string.Equals(a, "-auto", StringComparison.OrdinalIgnoreCase)) auto = true;
                if (string.Equals(a, "-shot", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length) shotPath = e.Args[++i];
                if (string.Equals(a, "-state", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length) shotState = e.Args[++i];
                if (string.Equals(a, "-page", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length) shotPage = e.Args[++i];
                if (string.Equals(a, "-theme", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length) themeArg = e.Args[++i];
                if (string.Equals(a, "-peel", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length) peelArg = e.Args[++i];
            }

            // 单实例：重复启动会争抢同一个端口，GUI 启动时提示已有一个在跑；
            // 截图排障模式使用独立互斥量，避免与主实例冲突导致无法截图
            bool created;
            single = new Mutex(true, shotPath == null ? "GitHubAccelerator.SingleInstance"
                                                     : "GitHubAccelerator.SingleInstance.Shot", out created);
            if (!created)
            {
                if (!headless && shotPath == null)
                {
                    // 先试着叫醒已有实例：隐藏到托盘时双击 exe 应该直接把窗口顶出来
                    bool woke = false;
                    try
                    {
                        EventWaitHandle existing = EventWaitHandle.OpenExisting(ActivateEventName);
                        existing.Set();
                        existing.Dispose();
                        woke = true;
                    }
                    catch { }
                    if (!woke)
                        MessageBox.Show("GitHub 加速器已经在运行了，直接切到那个窗口即可。", "GitHub 加速器",
                            MessageBoxButton.OK, MessageBoxImage.Information);
                }
                Shutdown();
                return;
            }

            if (headless) { Serve(); return; }

            // 主题：默认明色，只有存过 dark 或显式传 -theme dark 才用暗色
            bool dark = string.Equals(themeArg, "dark", StringComparison.OrdinalIgnoreCase);
            if (themeArg == null) dark = Theme.LoadSaved();
            Theme.Apply(dark);

            MainWindow win = new MainWindow();
            win.AutoStartOnLoad = auto;
            if (peelArg != null) win.Dispatcher.BeginInvoke(new Action(delegate { win.Peel(peelArg); }));
            win.Show();

            // 监听「叫醒」事件：别的实例双击启动时会 Set 一下，这里把窗口从托盘拉回来
            try
            {
                winRef = win;
                activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName, out created);
                InstallActivateWait();
            }
            catch { }

            // 截图模式：界面自己渲染成 PNG，不依赖桌面是否可见
            if (shotPath != null)
            {
                win.PreviewState(shotState ?? "idle");
                win.PreviewPage(shotPage);
                int tries = 0;
                DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                timer.Tick += delegate
                {
                    tries++;
                    // 布局要等窗口真正完成测量，前面几帧尺寸可能是 0，最多等 10 秒
                    if (tries < 40)
                    {
                        try
                        {
                            if (shotPage == "tray") { win.ShotTrayMenu(shotPath); }
                            else if (!win.ShotSave(shotPath)) return;
                        }
                        catch (Exception ex)
                        {
                            File.WriteAllText(Path.Combine(Const.DataDir, "shot-error.txt"), ex.ToString());
                        }
                    }
                    else
                    {
                        File.WriteAllText(Path.Combine(Const.DataDir, "shot-error.txt"), "窗口 10 秒内未完成布局，截图未生成");
                    }
                    timer.Stop();
                    Shutdown();
                };
                timer.Start();
            }
        }

        // 无界面常驻：起代理 + 下发 PAC，供脚本与自动化验证使用
        void Serve()
        {
            string logFile = Path.Combine(Const.DataDir, "serve.log");
            Core.Log = delegate(string s)
            {
                try { File.AppendAllText(logFile, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + "\r\n", new UTF8Encoding(false)); }
                catch { }
            };

            try
            {
                // 普通账户 + 根证书未装：装证书这一步必须要管理员，脚本场景直接报错退出
                if (Core.NeedsElevation())
                {
                    Core.Log("serve 模式需要管理员权限（首次要安装根证书）：当前账户不是管理员，已退出");
                    Shutdown();
                    return;
                }
                X509Certificate2 cert = Core.LoadProxyCert();
                if (cert == null) { Core.Log("证书不可用"); Shutdown(); return; }
                Core.SnapshotProxy();
                Core.RunSpeedTest(delegate(int done, int total) { });
                ProxyServer proxy = new ProxyServer();
                proxy.Start(cert);
                Core.EnablePac(proxy.Port);
                Core.FlushDns();
                Core.Log("serve 就绪：127.0.0.1:" + proxy.Port + "  PAC 已下发");
            }
            catch (Exception ex) { Core.Log("serve 启动失败：" + ex.Message); Shutdown(); return; }

            while (true) Thread.Sleep(1000);
        }

        // 命令行自测：只验证证书与代理链路能否建立，结果写文件
        void SelfTest()
        {
            string outFile = Path.Combine(Const.DataDir, "selftest.txt");
            StringBuilder sb = new StringBuilder();
            try
            {
                Core.Log = delegate(string s) { sb.AppendLine(s); };
                sb.AppendLine("版本 " + Const.Version);
                X509Certificate2 cert = Core.LoadProxyCert();
                sb.AppendLine("证书：" + (cert == null ? "不可用" : cert.Subject + " / " + cert.Thumbprint));
                Core.SnapshotProxy();
                sb.AppendLine("系统代理快照：" + Core.SnapshotFile);
                ProxyServer proxy = new ProxyServer();
                proxy.Start(cert);
                sb.AppendLine("代理端口：" + proxy.Port);
                proxy.Stop();
                sb.AppendLine("自检完成");
            }
            catch (Exception ex) { sb.AppendLine("自检异常：" + ex.Message); }
            try { File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false)); } catch { }
        }

        // 命令行检查更新：结果写文件，供脚本读取
        void UpdateCheck()
        {
            Core.UpdateInfo info = Core.CheckUpdate();
            string text = info == null ? "null" : (info.Tag + " " + info.Url);
            try { File.WriteAllText(Path.Combine(Const.DataDir, "update.txt"), text, new UTF8Encoding(false)); } catch { }
        }
    }
}

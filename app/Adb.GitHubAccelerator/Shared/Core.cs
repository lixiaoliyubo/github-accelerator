// 核心逻辑：测速选 IP、证书签发、本地代理、PAC 下发、系统代理快照与还原、更新检查
// 与界面解耦：图形界面与 -serve 命令行模式共用
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Adb.GitHubAccelerator.Shared;

    // 版本号常量由 Adb.GitHubAccelerator.csproj 的 GenerateAppVersion 目标生成（源自 Directory.Build.props）
    static partial class Const
    {
        public const int ProxyPort = 8848;
        public const string MirrorHost = "gh-proxy.com";
        public const string MarkStart = "# ==== GitHub Accelerator START ====";
        public const string MarkEnd = "# ==== GitHub Accelerator END ====";
        public const string CaSubject = "CN=GitHubAccelerator Local CA";
        public const string LeafSubject = "CN=GitHubAccelerator Proxy";
        public const string RepoOwner = "lixiaoliyubo";
        public const string RepoName = "github-accelerator";

        public static readonly string[] Hosts = new string[] {
            "github.com", "www.github.com", "api.github.com", "codeload.github.com",
            "raw.githubusercontent.com", "objects.githubusercontent.com", "gist.githubusercontent.com",
            "gist.github.com", "avatars.githubusercontent.com", "user-images.githubusercontent.com",
            "private-user-images.githubusercontent.com", "camo.githubusercontent.com",
            "media.githubusercontent.com", "release-assets.githubusercontent.com",
            "github.githubassets.com"
        };

        public static string DataDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitHubAccelerator");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string HostsFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts"); }
        }

        public static bool IsGithubHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            host = host.ToLowerInvariant();
            for (int i = 0; i < Hosts.Length; i++) if (host == Hosts[i]) return true;
            if (host.EndsWith(".githubusercontent.com")) return true;
            return false;
        }
    }

    static class Core
    {
        public static Dictionary<string, string> BestIp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static Dictionary<string, List<string>> Candidates = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        public static Action<string> Log = delegate { };

        // ---------------- 权限 / 提权 ----------------
        // 程序本身以 asInvoker 运行：双击就能开界面，只有「首次装根证书」需要管理员
        public static bool IsElevated()
        {
            try
            {
                WindowsPrincipal p = new WindowsPrincipal(WindowsIdentity.GetCurrent());
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // 根证书是否已在「受信任的根证书颁发机构」里且仍在有效期内（普通账户可只读检查）
        public static bool CaTrustedInRoot()
        {
            try
            {
                X509Store root = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
                root.Open(OpenFlags.ReadOnly);
                try
                {
                    X509Certificate2Collection found = root.Certificates.Find(
                        X509FindType.FindBySubjectDistinguishedName, Const.CaSubject, false);
                    foreach (X509Certificate2 c in found)
                        if (c.NotBefore <= DateTime.Now && c.NotAfter > DateTime.Now) return true;
                    return false;
                }
                finally { root.Close(); }
            }
            catch { return false; }
        }

        // 纯判断，便于单测：唯一需要提权的场景是「不是管理员，且根证书还没装上」
        public static bool ShouldRequestElevation(bool elevated, bool caTrusted)
        {
            return !elevated && !caTrusted;
        }

        public static bool NeedsElevation()
        {
            return ShouldRequestElevation(IsElevated(), CaTrustedInRoot());
        }

        // 用 runas 重新拉起自身；用户点了「否」返回 false（不抛异常）
        public static bool TryRelaunchElevated(string arguments)
        {
            try
            {
                string exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) exe = Process.GetCurrentProcess().MainModule.FileName;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = arguments ?? "";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                return true;
            }
            catch { return false; }
        }

        // ---------------- 证书 ----------------
        public static X509Certificate2 LoadProxyCert()
        {
            return CertManager.GetProxyCert(Log);
        }

        static string EnsureCertDeprecated() { return ""; }


        // ---------------- DNS ----------------
        static readonly HttpClient DoHClient = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };

        static string DoHQuery(string url)
        {
            try
            {
                HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
                req.Headers.TryAddWithoutValidation("User-Agent", "GitHubAccelerator/" + Const.Version);
                using (HttpResponseMessage resp = DoHClient.Send(req))
                {
                    if (resp.StatusCode != HttpStatusCode.OK) return "";
                    return resp.Content.ReadAsStringAsync().Result;
                }
            }
            catch { return ""; }
        }

        static List<string> ParseIps(string json)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrEmpty(json)) return list;
            MatchCollection ms = Regex.Matches(json, "\"data\"\\s*:\\s*\"([0-9]{1,3}\\.[0-9]{1,3}\\.[0-9]{1,3}\\.[0-9]{1,3})\"");
            foreach (Match m in ms)
            {
                string ip = m.Groups[1].Value;
                if (!list.Contains(ip)) list.Add(ip);
            }
            return list;
        }

        public static List<string> DefaultPool(string host)
        {
            List<string> l = new List<string>();
            if (host == "github.com" || host == "www.github.com")
            {
                l.Add("20.205.243.166"); l.Add("140.82.113.3"); l.Add("20.27.177.113");
                l.Add("140.82.112.3"); l.Add("20.175.192.147"); l.Add("4.237.22.38"); l.Add("20.200.245.247");
            }
            else if (host == "api.github.com")
            {
                l.Add("20.205.243.168"); l.Add("20.200.245.245"); l.Add("20.27.177.113"); l.Add("140.82.112.6");
            }
            else if (host == "codeload.github.com")
            {
                l.Add("20.247.166.65"); l.Add("20.205.243.165"); l.Add("140.82.112.9");
            }
            else if (host == "github.githubassets.com")
            {
                l.Add("185.199.108.215"); l.Add("185.199.109.215"); l.Add("185.199.110.215"); l.Add("185.199.111.215");
            }
            else if (host.EndsWith("githubusercontent.com") || host == "gist.github.com")
            {
                l.Add("185.199.108.133"); l.Add("185.199.109.133"); l.Add("185.199.110.133"); l.Add("185.199.111.133");
            }
            return l;
        }

        // ---------------- 测速 ----------------
        public class ProbeResult
        {
            public string Host;
            public string Ip;
            public double Kbps;
            public bool Ok;
            public string Note;
        }

        public static ProbeResult Probe(string host, string ip, int connectMs, int readMs)
        {
            ProbeResult r = new ProbeResult();
            r.Host = host; r.Ip = ip; r.Note = "";
            TcpClient tc = new TcpClient();
            try
            {
                IAsyncResult ar = tc.BeginConnect(ip, 443, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(connectMs, false)) { r.Note = "连接超时"; try { tc.Close(); } catch { } return r; }
                tc.EndConnect(ar);
            }
            catch { r.Note = "连接被拒绝"; try { tc.Close(); } catch { } return r; }

            try
            {
                SslStream ssl = new SslStream(tc.GetStream(), false,
                    new RemoteCertificateValidationCallback(delegate(object s, X509Certificate c, X509Chain ch, SslPolicyErrors e) { return true; }));
                ssl.AuthenticateAsClient(ip, null, SslProtocols.Tls12, false);
                string req = "GET / HTTP/1.1\r\nHost: " + host + "\r\nUser-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64)\r\nAccept: */*\r\nConnection: close\r\n\r\n";
                ssl.Write(Encoding.ASCII.GetBytes(req));
                ssl.ReadTimeout = 1500;
                byte[] buf = new byte[16384];
                long total = 0;
                bool got = false;
                string status = "";
                DateTime start = DateTime.Now;
                while (true)
                {
                    int n;
                    try { n = ssl.Read(buf, 0, buf.Length); }
                    catch { break; }
                    if (n <= 0) break;
                    if (!got)
                    {
                        string s0 = Encoding.ASCII.GetString(buf, 0, Math.Min(n, 64));
                        status = s0.Substring(0, Math.Min(12, s0.Length));
                        got = true;
                    }
                    total += n;
                    if ((DateTime.Now - start).TotalMilliseconds > readMs) break;
                }
                double sec = Math.Max(0.05, (DateTime.Now - start).TotalMilliseconds / 1000.0);
                r.Kbps = total / 1024.0 / sec;
                r.Note = status.Trim();
                r.Ok = got && (status.IndexOf("200") >= 0 || status.IndexOf("30") >= 0);
            }
            catch (Exception ex) { r.Note = "TLS失败: " + ex.Message; }
            finally { try { tc.Close(); } catch { } }
            return r;
        }

        public static void RunSpeedTest(Action<int, int> progress)
        {
            BestIp.Clear();
            Candidates.Clear();
            Log("解析各域名的官方 IP（DoH）...");

            List<string> allHosts = new List<string>();
            for (int i = 0; i < Const.Hosts.Length; i++)
            {
                string h = Const.Hosts[i];
                if (h == "www.github.com") continue;   // 与 github.com 共用
                allHosts.Add(h);
            }

            // 1) DoH 并发解析
            Dictionary<string, List<string>> doh = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            List<Thread> dnsThreads = new List<Thread>();
            object dnsLock = new object();
            foreach (string h in allHosts)
            {
                string host = h;
                Thread t = new Thread(delegate()
                {
                    List<string> ips = new List<string>();
                    string[] urls = new string[] {
                        "https://223.5.5.5/resolve?name=" + host + "&type=A",
                        "https://doh.pub/dns-query?name=" + host + "&type=A"
                    };
                    foreach (string u in urls)
                    {
                        List<string> got = ParseIps(DoHQuery(u));
                        foreach (string ip in got) if (!ips.Contains(ip)) ips.Add(ip);
                        if (ips.Count >= 3) break;
                    }
                    lock (dnsLock) { doh[host] = ips; }
                });
                t.IsBackground = true;
                t.Start();
                dnsThreads.Add(t);
            }
            foreach (Thread t in dnsThreads) t.Join(7000);

            // 2) 组装候选
            List<KeyValuePair<string, string>> queue = new List<KeyValuePair<string, string>>();
            foreach (string h in allHosts)
            {
                List<string> cand = new List<string>();
                if (doh.ContainsKey(h)) foreach (string ip in doh[h]) if (!cand.Contains(ip)) cand.Add(ip);
                foreach (string ip in DefaultPool(h)) if (!cand.Contains(ip)) cand.Add(ip);
                Candidates[h] = cand;
                foreach (string ip in cand) queue.Add(new KeyValuePair<string, string>(h, ip));
            }
            Log("候选 IP 共 " + queue.Count + " 个，开始并行测速...");

            // 3) 并行测速
            List<ProbeResult> results = new List<ProbeResult>();
            object resLock = new object();
            int index = 0;
            int done = 0;
            int total = queue.Count;
            int workerCount = Math.Min(24, Math.Max(4, total));
            List<Thread> workers = new List<Thread>();
            for (int w = 0; w < workerCount; w++)
            {
                Thread t = new Thread(delegate()
                {
                    while (true)
                    {
                        KeyValuePair<string, string> item;
                        int my;
                        lock (resLock)
                        {
                            if (index >= queue.Count) return;
                            my = index;
                            item = queue[index];
                            index++;
                        }
                        ProbeResult pr = Probe(item.Key, item.Value, 3000, 1200);
                        lock (resLock)
                        {
                            results.Add(pr);
                            done++;
                        }
                        if (progress != null) progress(done, total);
                    }
                });
                t.IsBackground = true;
                t.Start();
                workers.Add(t);
            }
            foreach (Thread t in workers) t.Join(40000);

            // 4) 汇总
            Dictionary<string, ProbeResult> best = new Dictionary<string, ProbeResult>(StringComparer.OrdinalIgnoreCase);
            foreach (ProbeResult pr in results)
            {
                if (!pr.Ok || pr.Kbps < 3) continue;
                if (!best.ContainsKey(pr.Host) || pr.Kbps > best[pr.Host].Kbps) best[pr.Host] = pr;
            }
            int okCount = 0;
            foreach (string h in allHosts)
            {
                if (best.ContainsKey(h))
                {
                    BestIp[h] = best[h].Ip;
                    okCount++;
                    Log(string.Format("  {0,-38} {1,-16} {2,6:0.0} KB/s  {3}", h, best[h].Ip, best[h].Kbps, best[h].Note));
                }
                else
                {
                    string last = LastKnownIp(h);
                    if (last.Length > 0)
                    {
                        BestIp[h] = last;
                        Log(string.Format("  {0,-38} {1,-16} {2}", h, last, "沿用上次可用 IP"));
                    }
                    else
                    {
                        Log(string.Format("  {0,-38} {1}", h, "本轮不可用，将走上游兜底"));
                    }
                }
            }
            if (!BestIp.ContainsKey("www.github.com") && BestIp.ContainsKey("github.com")) BestIp["www.github.com"] = BestIp["github.com"];
            Log("测速完成：可用 " + okCount + " / " + allHosts.Count + " 个域名");
            SaveLastKnown();
        }

        static string CacheFile { get { return Path.Combine(Const.DataDir, "bestip.txt"); } }

        static string LastKnownIp(string host)
        {
            if (!File.Exists(CacheFile)) return "";
            foreach (string line in File.ReadAllLines(CacheFile))
            {
                int idx = line.IndexOf(' ');
                if (idx > 0 && string.Equals(line.Substring(0, idx), host, StringComparison.OrdinalIgnoreCase))
                    return line.Substring(idx + 1).Trim();
            }
            return "";
        }

        static void SaveLastKnown()
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in BestIp) sb.AppendLine(kv.Key + " " + kv.Value);
            File.WriteAllText(CacheFile, sb.ToString(), new UTF8Encoding(false));
        }

        public static string PickIp(string host)
        {
            if (BestIp.ContainsKey(host)) return BestIp[host];
            string last = LastKnownIp(host);
            if (last.Length > 0) return last;
            List<string> pool = DefaultPool(host);
            if (pool.Count > 0) return pool[0];
            return "";
        }

        // ---------------- 系统代理（PAC） ----------------
        public static string PacScript(int port)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("function FindProxyForURL(url, host) {");
            sb.AppendLine("  host = host.toLowerCase();");
            sb.AppendLine("  var list = ['github.com','www.github.com','api.github.com','codeload.github.com','gist.github.com','github.githubassets.com'];");
            sb.AppendLine("  for (var i=0;i<list.length;i++) { if (host == list[i]) return 'PROXY 127.0.0.1:" + port + "'; }");
            sb.AppendLine("  if (host.length > 21 && host.substring(host.length-21) == '.githubusercontent.com') return 'PROXY 127.0.0.1:" + port + "';");
            sb.AppendLine("  return 'DIRECT';");
            sb.AppendLine("}");
            return sb.ToString();
        }

        const string RegPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        // ---------------- 加速前的系统代理快照 ----------------
        // 目的：加速时改了系统代理，停止 / 关闭 / 异常退出后都能精确还原成原样
        public static string SnapshotFile
        {
            get { return Path.Combine(Const.DataDir, "proxy-original.txt"); }
        }

        const string NoValue = "<none>";

        static string ReadReg(string name)
        {
            try
            {
                RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, false);
                if (k == null) return NoValue;
                object v = k.GetValue(name, null);
                k.Close();
                if (v == null) return NoValue;
                return Convert.ToString(v);
            }
            catch { return NoValue; }
        }

        static bool SnapshotExists
        {
            get { try { return File.Exists(SnapshotFile); } catch { return false; } }
        }

        // 只在第一次加速时记录，之后不再覆盖（保证记录的是用户原本的状态）
        public static void SnapshotProxy()
        {
            try
            {
                if (SnapshotExists) return;
                string acu = ReadReg("AutoConfigURL");
                // 若当前 AutoConfigURL 就是本程序的 PAC（说明是上次异常退出遗留），不写入基线
                if (acu.IndexOf("/pac.js", StringComparison.OrdinalIgnoreCase) >= 0
                    && acu.IndexOf("127.0.0.1", StringComparison.Ordinal) >= 0) acu = NoValue;
                string pe = ReadReg("ProxyEnable");
                string ps = ReadReg("ProxyServer");
                File.WriteAllText(SnapshotFile, acu + "\r\n" + pe + "\r\n" + ps + "\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        public static void ForgetProxySnapshot()
        {
            try { if (SnapshotExists) File.Delete(SnapshotFile); } catch { }
        }

        // 还原到快照里的状态；没有快照时按「直连」处理
        public static void RestoreProxy()
        {
            try
            {
                string acu = NoValue, pe = NoValue, ps = NoValue;
                if (SnapshotExists)
                {
                    string[] lines = File.ReadAllLines(SnapshotFile, Encoding.UTF8);
                    if (lines.Length > 0) acu = lines[0];
                    if (lines.Length > 1) pe = lines[1];
                    if (lines.Length > 2) ps = lines[2];
                }

                RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, true);
                if (k == null) return;
                RestoreValue(k, "AutoConfigURL", acu, RegistryValueKind.String);
                RestoreValue(k, "ProxyServer", ps, RegistryValueKind.String);
                RestoreValue(k, "ProxyEnable", pe, RegistryValueKind.DWord);
                k.Close();
                RefreshWinInet();
            }
            catch { }
        }

        static void RestoreValue(RegistryKey k, string name, string raw, RegistryValueKind kind)
        {
            try
            {
                if (raw == NoValue || string.IsNullOrEmpty(raw))
                {
                    k.DeleteValue(name, false);
                    return;
                }
                if (kind == RegistryValueKind.DWord)
                {
                    int n = 0;
                    int.TryParse(raw, out n);
                    k.SetValue(name, n, RegistryValueKind.DWord);
                }
                else k.SetValue(name, raw, RegistryValueKind.String);
            }
            catch { }
        }

        // 启动时清理：上次被强杀 / 断电留下的 PAC 指向一个已经不存在的本地端口
        public static bool CleanStalePac()
        {
            try
            {
                string acu = ReadReg("AutoConfigURL");
                if (acu == NoValue || acu.IndexOf("/pac.js", StringComparison.OrdinalIgnoreCase) < 0) return false;
                if (acu.IndexOf("127.0.0.1", StringComparison.Ordinal) < 0) return false;

                int port = 0;
                string num = Regex.Match(acu, @":(\d+)/pac\.js").Groups[1].Value;
                if (!int.TryParse(num, out port) || port <= 0) return false;

                // 端口上还有服务在跑 → 说明另一份实例正在加速，别动
                try
                {
                    using (System.Net.Sockets.TcpClient c = new System.Net.Sockets.TcpClient())
                    {
                        c.Connect("127.0.0.1", port);
                        if (c.Connected) return false;
                    }
                }
                catch { }

                RestoreProxy();
                RefreshWinInet();
                return true;
            }
            catch { return false; }
        }

        public static void EnablePac(int port)
        {
            SnapshotProxy();
            RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, true);
            k.SetValue("AutoConfigURL", "http://127.0.0.1:" + port + "/pac.js", RegistryValueKind.String);
            k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            k.Close();
            RefreshWinInet();
        }

        public static void DisablePac()
        {
            RegistryKey k = Registry.CurrentUser.OpenSubKey(RegPath, true);
            try { k.DeleteValue("AutoConfigURL", false); } catch { }
            k.Close();
            RefreshWinInet();
        }

        [System.Runtime.InteropServices.DllImport("wininet.dll", SetLastError = true)]
        static extern bool InternetSetOption(IntPtr hInternet, int option, IntPtr buffer, int bufferLength);

        static void RefreshWinInet()
        {
            try
            {
                InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); // INTERNET_OPTION_SETTINGS_CHANGED
                InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); // INTERNET_OPTION_REFRESH
            }
            catch { }
        }

        // ---------------- hosts 清理 ----------------
        public static int RemoveHostsBlock()
        {
            try
            {
                if (!File.Exists(Const.HostsFile)) return 0;
                string[] lines = File.ReadAllLines(Const.HostsFile);
                List<string> keep = new List<string>();
                bool inside = false;
                int removed = 0;
                foreach (string line in lines)
                {
                    if (line.IndexOf(Const.MarkStart, StringComparison.OrdinalIgnoreCase) >= 0) { inside = true; continue; }
                    if (line.IndexOf(Const.MarkEnd, StringComparison.OrdinalIgnoreCase) >= 0) { inside = false; continue; }
                    if (inside) { removed++; continue; }
                    keep.Add(line);
                }
                if (removed > 0)
                {
                    File.WriteAllText(Const.HostsFile, string.Join("\r\n", keep.ToArray()) + "\r\n", new UTF8Encoding(false));
                    FlushDns();
                }
                return removed;
            }
            catch (Exception ex) { Log("清理 hosts 失败：" + ex.Message); return 0; }
        }

        public static void FlushDns()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("ipconfig.exe", "/flushdns");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                Process p = Process.Start(psi);
                p.WaitForExit();
            }
            catch { }
        }

        // ---------------- git 镜像 ----------------
        public static void SetGitMirror(bool on)
        {
            string git = FindGit();
            if (git.Length == 0) { Log("未找到 git，跳过 git 镜像配置"); return; }
            string mirror = "https://" + Const.MirrorHost + "/https://github.com/";
            if (on)
            {
                RunGit(git, "config --global url.\"" + mirror + "\".insteadOf \"https://github.com/\"");
                RunGit(git, "config --global --add url.\"" + mirror + "\".insteadOf \"git@github.com:\"");
                Log("git 已配置为经镜像克隆/拉取");
            }
            else
            {
                RunGit(git, "config --global --unset url.\"" + mirror + "\".insteadOf");
                Log("git 镜像配置已移除");
            }
        }

        static string FindGit()
        {
            string[] paths = new string[] {
                @"C:\Program Files\Git\cmd\git.exe",
                @"C:\Program Files (x86)\Git\cmd\git.exe"
            };
            foreach (string p in paths) if (File.Exists(p)) return p;
            return "";
        }

        static void RunGit(string git, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(git, args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                Process p = Process.Start(psi);
                p.WaitForExit(10000);
            }
            catch (Exception ex) { Log("git 配置失败：" + ex.Message); }
        }

        // ---------------- 开机自启 ----------------
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool GetAutoStart()
        {
            RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false);
            if (k == null) return false;
            object v = k.GetValue("GitHubAccelerator");
            k.Close();
            return v != null;
        }

        public static void SetAutoStart(bool on, string exePath)
        {
            RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (on) k.SetValue("GitHubAccelerator", "\"" + exePath + "\" -auto", RegistryValueKind.String);
            else { try { k.DeleteValue("GitHubAccelerator", false); } catch { } }
            k.Close();
        }

        // ---------------- 更新检查 ----------------
        public class UpdateInfo { public string Tag; public string Url; public string Notes; }

        public static UpdateInfo CheckUpdate()
        {
            string[] urls = new string[] {
                "https://api.github.com/repos/" + Const.RepoOwner + "/" + Const.RepoName + "/releases/latest",
                "https://" + Const.MirrorHost + "/https://api.github.com/repos/" + Const.RepoOwner + "/" + Const.RepoName + "/releases/latest"
            };
            // 先进程内直连，再试本机加速器端口（github 被墙时靠它）
            int[] ports = new int[] { 0, 8848, 8849, 8850, 8851, 8852 };
            foreach (int port in ports)
            {
                foreach (string u in urls)
                {
                    try
                    {
                        HttpClientHandler handler = new HttpClientHandler();
                        if (port == 0) handler.UseProxy = false;
                        else handler.Proxy = new WebProxy("http://127.0.0.1:" + port);
                        using (HttpClient client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) })
                        {
                            HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, u);
                            req.Headers.TryAddWithoutValidation("User-Agent", "GitHubAccelerator/" + Const.Version);
                            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                            using (HttpResponseMessage resp = client.Send(req))
                            {
                                if (resp.StatusCode != HttpStatusCode.OK) continue;
                                string json = resp.Content.ReadAsStringAsync().Result;
                                string tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                                string url = Regex.Match(json, "\"html_url\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                                string notes = Regex.Match(json, "\"body\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"").Groups[1].Value;
                                if (tag.Length > 0)
                                {
                                    UpdateInfo info = new UpdateInfo();
                                    info.Tag = tag;
                                    info.Url = url;
                                    info.Notes = notes.Replace("\\r\\n", "\n").Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");
                                    return info;
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            return null;
        }
    }

    // 证书管理：用框架自带 CertificateRequest 签发自签证书，不依赖 PowerShell / 智能卡
    static class CertManager
    {
        static string Pwd { get { return "gap-" + Environment.MachineName; } }
        static string CaFile { get { return Path.Combine(Const.DataDir, "ca.pfx"); } }
        static string LeafFile { get { return Path.Combine(Const.DataDir, "proxy.pfx"); } }
        static string SigFile { get { return Path.Combine(Const.DataDir, "cert.sig"); } }

        public static X509Certificate2 GetProxyCert(Action<string> log)
        {
            X509Certificate2 cached = LoadPfx(LeafFile);
            if (cached != null && Usable(cached) && SignatureMatch()) return cached;

            log("准备本地证书（仅本机生效，不会修改系统其它设置）...");
            X509Certificate2 ca = LoadOrCreateCa(log);
            if (ca == null) { log("CA 证书不可用"); return null; }
            X509Certificate2 leaf = CreateLeaf(ca, log);
            if (leaf == null) return null;
            try { File.WriteAllBytes(LeafFile, leaf.Export(X509ContentType.Pfx, Pwd)); } catch { }
            try { File.WriteAllText(SigFile, Signature(), new UTF8Encoding(false)); } catch { }
            log("证书就绪：" + leaf.Thumbprint);
            return leaf;
        }

        static string Signature()
        {
            return string.Join(",", Const.Hosts) + "|v2";
        }

        static bool SignatureMatch()
        {
            try
            {
                if (!File.Exists(SigFile)) return false;
                return File.ReadAllText(SigFile).Trim() == Signature();
            }
            catch { return false; }
        }

        static X509Certificate2 LoadPfx(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return new X509Certificate2(File.ReadAllBytes(path), Pwd,
                    X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
            }
            catch { return null; }
        }

        static bool Usable(X509Certificate2 c)
        {
            if (c == null || !c.HasPrivateKey) return false;
            if (c.NotAfter < DateTime.Now.AddDays(7)) return false;
            return true;
        }

        static X509Certificate2 LoadOrCreateCa(Action<string> log)
        {
            X509Certificate2 ca = LoadPfx(CaFile);
            if (ca == null)
            {
                // 复用系统里已有的同名 CA
                try
                {
                    X509Store my = new X509Store(StoreName.My, StoreLocation.LocalMachine);
                    my.Open(OpenFlags.ReadOnly);
                    X509Certificate2Collection found = my.Certificates.Find(X509FindType.FindBySubjectDistinguishedName, Const.CaSubject, false);
                    foreach (X509Certificate2 c in found) if (c.HasPrivateKey) { ca = c; break; }
                    my.Close();
                }
                catch { }
            }
            if (ca == null)
            {
                try
                {
                    log("生成本地根证书 CA...");
                    RSA key = RSA.Create();
                    key.KeySize = 2048;
                    CertificateRequest req = new CertificateRequest(Const.CaSubject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
                    req.CertificateExtensions.Add(new X509KeyUsageExtension(
                        X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
                    ca = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
                }
                catch (Exception ex) { log("生成 CA 失败：" + ex.Message); return null; }
            }
            try
            {
                X509Certificate2 disk = LoadPfx(CaFile);
                if (disk == null || disk.Thumbprint != ca.Thumbprint)
                    File.WriteAllBytes(CaFile, ca.Export(X509ContentType.Pfx, Pwd));
            }
            catch { }
            TrustRoot(ca);
            return ca;
        }

        static bool TrustRoot(X509Certificate2 ca)
        {
            try
            {
                X509Certificate2 pub = new X509Certificate2(ca.Export(X509ContentType.Cert));
                X509Store root = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
                root.Open(OpenFlags.ReadWrite);
                bool exist = false;
                foreach (X509Certificate2 c in root.Certificates) if (c.Thumbprint == pub.Thumbprint) { exist = true; break; }
                if (!exist) root.Add(pub);
                root.Close();
                return true;
            }
            catch (Exception ex)
            {
                Core.Log("根证书写入失败：" + ex.Message + "（当前账户不是管理员时属正常，装过证书后无需再提权）");
                return false;
            }
        }

        static X509Certificate2 CreateLeaf(X509Certificate2 ca, Action<string> log)
        {
            try
            {
                RSA key = RSA.Create();
                key.KeySize = 2048;
                CertificateRequest req = new CertificateRequest(Const.LeafSubject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
                req.CertificateExtensions.Add(new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                OidCollection eku = new OidCollection();
                eku.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));
                SubjectAlternativeNameBuilder san = new SubjectAlternativeNameBuilder();
                for (int i = 0; i < Const.Hosts.Length; i++) san.AddDnsName(Const.Hosts[i]);
                req.CertificateExtensions.Add(san.Build());

                byte[] serial = new byte[16];
                new Random().NextBytes(serial);
                serial[0] = 1;

                DateTime nb = DateTime.Now;
                if (nb < ca.NotBefore) nb = ca.NotBefore;
                X509Certificate2 raw = req.Create(ca, new DateTimeOffset(nb), DateTimeOffset.Now.AddYears(5), serial);
                X509Certificate2 withKey = raw.CopyWithPrivateKey(key);
                return new X509Certificate2(withKey.Export(X509ContentType.Pfx, Pwd), Pwd,
                    X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
            }
            catch (Exception ex) { log("签发代理证书失败：" + ex.Message); return null; }
        }
    }

    class ProxyServer
    {
        TcpListener _listener;
        volatile bool _running;
        X509Certificate2 _cert;

        public int Port = Const.ProxyPort;

        public void Start(X509Certificate2 cert)
        {
            _cert = cert;
            Exception last = null;
            for (int p = Const.ProxyPort; p < Const.ProxyPort + 20; p++)
            {
                try
                {
                    _listener = new TcpListener(IPAddress.Loopback, p);
                    _listener.Start();
                    Port = p;
                    _running = true;
                    Thread t = new Thread(AcceptLoop);
                    t.IsBackground = true;
                    t.Start();
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    try { _listener.Stop(); } catch { }
                }
            }
            throw new Exception("本地端口全部被占用：" + (last == null ? "" : last.Message));
        }

        public void Stop()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
        }

        // 累计转发字节数，供界面显示「本次已转发」
        public static long TotalBytes;

        void AcceptLoop()
        {
            while (_running)
            {
                Socket s;
                try { s = _listener.AcceptSocket(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(delegate(object o)
                {
                    Socket sk = (Socket)o;
                    try { Handle(sk); }
                    catch (Exception ex) { Core.Log("代理异常：" + Detail(ex)); }
                    finally { try { sk.Close(); } catch { } }
                }, s);
            }
        }

        static string Detail(Exception ex)
        {
            StringBuilder sb = new StringBuilder();
            Exception e = ex;
            int depth = 0;
            while (e != null && depth < 4)
            {
                if (depth > 0) sb.Append(" <- ");
                sb.Append(e.Message.Trim());
                e = e.InnerException;
                depth++;
            }
            return sb.ToString();
        }

        void Handle(Socket sock)        {
            sock.NoDelay = true;
            NetworkStream ns = new NetworkStream(sock, true);
            string head = ReadHead(ns);
            if (head == null) return;

            string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
            string[] parts = lines[0].Split(' ');
            string method = parts.Length > 0 ? parts[0] : "GET";
            string target = parts.Length > 1 ? parts[1] : "/";

            if (method == "CONNECT")
            {
                string host = target;
                int port = 443;
                int idx = host.LastIndexOf(':');
                if (idx > 0)
                {
                    try { port = int.Parse(host.Substring(idx + 1)); } catch { }
                    host = host.Substring(0, idx);
                }
                if (Const.IsGithubHost(host) && port == 443) Mitm(ns, host);
                else Tunnel(ns, host, port);
                return;
            }

            if (target == "/pac.js" || target.StartsWith("/pac.js?"))
            {
                byte[] body = Encoding.ASCII.GetBytes(Core.PacScript(Port));
                string hdr = "HTTP/1.1 200 OK\r\nContent-Type: application/x-ns-proxy-autoconfig\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                ns.Write(Encoding.ASCII.GetBytes(hdr), 0, hdr.Length);
                ns.Write(body, 0, body.Length);
                return;
            }

            if (target == "/" || target.StartsWith("/index"))
            {
                byte[] body = Encoding.UTF8.GetBytes(StatusPage());
                string hdr = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                ns.Write(Encoding.ASCII.GetBytes(hdr), 0, hdr.Length);
                ns.Write(body, 0, body.Length);
                return;
            }

            byte[] nf = Encoding.UTF8.GetBytes("本地代理正在运行，只有 GitHub 相关域名走这里。");
            string h2 = "HTTP/1.1 404 Not Found\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: " + nf.Length + "\r\nConnection: close\r\n\r\n";
            ns.Write(Encoding.ASCII.GetBytes(h2), 0, h2.Length);
            ns.Write(nf, 0, nf.Length);
        }

        string StatusPage()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<!doctype html><html><head><meta charset='utf-8'><title>GitHub 加速器</title>");
            sb.AppendLine("<style>body{font-family:'Microsoft YaHei UI',sans-serif;background:#0d1117;color:#c9d1d9;margin:0;padding:32px}a{color:#58a6ff;text-decoration:none}.box{max-width:640px;margin:0 auto}h1{font-size:22px}</style></head><body><div class='box'>");
            sb.AppendLine("<h1>GitHub 加速器 v" + Const.Version + " 正在运行</h1>");
            sb.AppendLine("<p>本地代理端口 127.0.0.1:" + Port + "，已接管：" + string.Join("、", Const.Hosts) + "</p>");
            sb.AppendLine("<p>直接用浏览器打开 <a href='https://github.com/'>https://github.com/</a> 即可。</p>");
            sb.AppendLine("</div></body></html>");
            return sb.ToString();
        }

        static string ReadHead(Stream s)
        {
            byte[] buf = new byte[1];
            StringBuilder sb = new StringBuilder();
            int state = 0;
            while (true)
            {
                int n;
                try { n = s.Read(buf, 0, 1); }
                catch { return null; }
                if (n <= 0) return sb.Length > 0 ? sb.ToString() : null;
                char c = (char)buf[0];
                sb.Append(c);
                if (c == '\r' && (state == 0 || state == 2)) state++;
                else if (c == '\n' && (state == 1 || state == 3)) { state++; if (state == 4) return sb.ToString(); }
                else state = 0;
                if (sb.Length > 65536) return null;
            }
        }

        static Dictionary<string, string> ParseHeaders(string[] lines)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0) continue;
                int idx = line.IndexOf(':');
                if (idx <= 0) continue;
                d[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
            }
            return d;
        }

        void Mitm(NetworkStream ns, string host)
        {
            byte[] ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
            ns.Write(ok, 0, ok.Length);
            ns.Flush();
            SslStream ssl = new SslStream(ns, false);
            ssl.AuthenticateAsServer(_cert, false, SslProtocols.Tls12, false);
            ssl.ReadTimeout = 20000;
            for (int i = 0; i < 40; i++)
            {
                string head = ReadHead(ssl);
                if (head == null) break;
                string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                string[] parts = lines[0].Split(' ');
                if (parts.Length < 2) break;
                string method = parts[0];
                string target = parts[1];
                Dictionary<string, string> hdrs = ParseHeaders(lines);
                int clen = 0;
                if (hdrs.ContainsKey("Content-Length")) int.TryParse(hdrs["Content-Length"], out clen);
                bool chunked = hdrs.ContainsKey("Transfer-Encoding") &&
                    hdrs["Transfer-Encoding"].IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;
                if (hdrs.ContainsKey("Expect") && hdrs["Expect"].IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    ssl.Write(cont, 0, cont.Length);
                    ssl.Flush();
                }
                byte[] body = new byte[0];
                if (chunked) body = ReadChunked(ssl);
                else if (clen > 0) body = ReadFixed(ssl, clen);
                Forward(ssl, method, target, hdrs, body, host);
            }
            try { ssl.Close(); } catch { }
        }

        static string ReadLine(Stream s)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                int n;
                try { n = s.Read(one, 0, 1); }
                catch { return sb.Length > 0 ? sb.ToString() : null; }
                if (n <= 0) return sb.Length > 0 ? sb.ToString() : null;
                char c = (char)one[0];
                if (c == '\n')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] == '\r') sb.Length--;
                    return sb.ToString();
                }
                sb.Append(c);
                if (sb.Length > 4096) return sb.ToString();
            }
        }

        static byte[] ReadFixed(Stream s, int count)
        {
            byte[] buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n;
                try { n = s.Read(buf, off, count - off); }
                catch { break; }
                if (n <= 0) break;
                off += n;
            }
            if (off == count) return buf;
            byte[] part = new byte[off];
            Array.Copy(buf, part, off);
            return part;
        }

        static byte[] ReadChunked(Stream s)
        {
            MemoryStream ms = new MemoryStream();
            byte[] buf = new byte[8192];
            while (true)
            {
                string line = ReadLine(s);
                if (line == null) break;
                int semi = line.IndexOf(';');
                if (semi > 0) line = line.Substring(0, semi);
                int size;
                if (!int.TryParse(line.Trim(), System.Globalization.NumberStyles.HexNumber, null, out size)) break;
                if (size <= 0) { ReadLine(s); break; }
                int left = size;
                while (left > 0)
                {
                    int n;
                    try { n = s.Read(buf, 0, Math.Min(buf.Length, left)); }
                    catch { break; }
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                    left -= n;
                }
                ReadLine(s);
            }
            return ms.ToArray();
        }

        void Forward(Stream browser, string method, string target, Dictionary<string, string> hdrs, byte[] body, string host)
        {
            List<string> ips = new List<string>();
            string best = Core.PickIp(host);
            if (best.Length > 0) ips.Add(best);
            if (Core.Candidates.ContainsKey(host))
                foreach (string ip in Core.Candidates[host]) if (!ips.Contains(ip)) ips.Add(ip);
            if (ips.Count == 0) { WriteError(browser, "没有可用 IP"); return; }

            Exception last = null;
            foreach (string ip in ips)
            {
                TcpClient tc = new TcpClient();
                try
                {
                    IAsyncResult ar = tc.BeginConnect(ip, 443, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(5000, false)) { tc.Close(); last = new Exception("连接超时 " + ip); continue; }
                    tc.EndConnect(ar);
                    SslStream up = new SslStream(tc.GetStream(), false,
                        new RemoteCertificateValidationCallback(delegate(object s, X509Certificate c, X509Chain ch, SslPolicyErrors e) { return true; }));
                    up.AuthenticateAsClient(ip, null, SslProtocols.Tls12, false);

                    StringBuilder sb = new StringBuilder();
                    sb.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
                    sb.Append("Host: ").Append(host).Append("\r\n");
                    foreach (KeyValuePair<string, string> kv in hdrs)
                    {
                        string name = kv.Key.ToLowerInvariant();
                        if (name == "host" || name == "proxy-connection" || name == "connection" ||
                            name == "proxy-authorization" || name == "content-length" ||
                            name == "transfer-encoding" || name == "expect") continue;
                        sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
                    }
                    if (body.Length > 0) sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
                    sb.Append("Connection: close\r\n\r\n");
                    up.Write(Encoding.ASCII.GetBytes(sb.ToString()));
                    if (body.Length > 0) up.Write(body, 0, body.Length);

                    up.ReadTimeout = 30000;
                    byte[] buf = new byte[16384];
                    int first;
                    try { first = up.Read(buf, 0, buf.Length); }
                    catch (Exception ex) { tc.Close(); last = ex; continue; }
                    if (first <= 0) { tc.Close(); last = new Exception("上游无响应"); continue; }
                    DateTime t0 = DateTime.Now;
                    long total = first;
                    string statusLine = Encoding.ASCII.GetString(buf, 0, Math.Min(first, 32)).Replace("\r", " ").Replace("\n", " ");
                    browser.Write(buf, 0, first);
                    while (true)
                    {
                        int n;
                        try { n = up.Read(buf, 0, buf.Length); }
                        catch { break; }
                        if (n <= 0) break;
                        browser.Write(buf, 0, n);
                        total += n;
                        TotalBytes += n;
                    }
                    browser.Flush();
                    up.Close();
                    tc.Close();
                    Core.Log(string.Format("转发 {0}{1} {2} {3} {4:0.0}KB {5:0.0}s",
                        host, target, method, ip, total / 1024.0, (DateTime.Now - t0).TotalSeconds));
                    return;
                }
                catch (Exception ex) { last = ex; try { tc.Close(); } catch { } }
            }
            WriteError(browser, last != null ? last.Message : "未知错误");
        }

        static void WriteError(Stream s, string msg)
        {
            string body = "<html><body style='font-family:sans-serif'><h3>加速通道暂时不可用</h3><p>" + msg + "</p><p>请回到工具点「重新测速」或「停止/恢复默认」。</p></body></html>";
            byte[] b = Encoding.UTF8.GetBytes(body);
            string h = "HTTP/1.1 502 Bad Gateway\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + b.Length + "\r\nConnection: close\r\n\r\n";
            try { s.Write(Encoding.ASCII.GetBytes(h), 0, h.Length); s.Write(b, 0, b.Length); s.Flush(); }
            catch { }
        }

        void Tunnel(NetworkStream ns, string host, int port)
        {
            TcpClient tc = new TcpClient();
            try
            {
                IAsyncResult ar = tc.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(8000, false)) { tc.Close(); WriteError(ns, "目标不可达"); return; }
                tc.EndConnect(ar);
            }
            catch (Exception ex) { WriteError(ns, ex.Message); return; }
            byte[] ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
            ns.Write(ok, 0, ok.Length);
            ns.Flush();
            NetworkStream up = new NetworkStream(tc.Client, true);
            Thread t = new Thread(delegate()
            {
                try { CopyTo(up, ns); } catch { }
                try { tc.Close(); } catch { }
            });
            t.IsBackground = true;
            t.Start();
            try { CopyTo(ns, up); } catch { }
            try { tc.Close(); } catch { }
        }

        static void CopyTo(Stream from, Stream to)
        {
            byte[] buf = new byte[8192];
            while (true)
            {
                int n;
                try { n = from.Read(buf, 0, buf.Length); }
                catch { break; }
                if (n <= 0) break;
                to.Write(buf, 0, n);
                to.Flush();
                TotalBytes += n;
            }
        }
    }

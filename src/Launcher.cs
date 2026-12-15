using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("GitHub 加速器")]
[assembly: AssemblyProduct("GitHub 加速器")]
[assembly: AssemblyDescription("GitHub 一键加速工具：DoH 解析 + 多线路测速 + hosts 落地")]
[assembly: AssemblyCompany("源动力")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace GitHubAccelerator
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                // 脚本内嵌在 exe 里，运行时释放到本地目录，方便直接双击使用
                string workDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "GitHubAccelerator");
                Directory.CreateDirectory(workDir);

                string scriptPath = Path.Combine(workDir, "GitHubAccelerator.ps1");
                using (Stream res = Assembly.GetExecutingAssembly()
                           .GetManifestResourceStream("GitHubAccelerator.ps1"))
                {
                    if (res == null)
                    {
                        MessageBox.Show("内置脚本缺失，请重新下载完整版本。", "GitHub 加速器",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    using (FileStream fs = new FileStream(scriptPath, FileMode.Create, FileAccess.Write))
                    {
                        res.CopyTo(fs);
                    }
                }

                // 把 exe 自身路径传给脚本，供自动升级时替换本体
                string arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + scriptPath + "\" -ExePath \""
                    + Application.ExecutablePath + "\"";
                foreach (string a in args)
                {
                    arguments += " " + (a.IndexOf(' ') >= 0 ? "\"" + a + "\"" : a);
                }

                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", arguments);
                psi.UseShellExecute = true;
                psi.WorkingDirectory = workDir;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动失败：" + ex.Message, "GitHub 加速器",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

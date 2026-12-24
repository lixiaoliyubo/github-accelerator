using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Adb.GitHubAccelerator.Shared;

namespace Adb.GitHubAccelerator
{
    // 本机选项：和 theme.txt 一样走数据目录，一行一个 Key=Value，缺文件就按默认值来
    internal static class Options
    {
        static Dictionary<string, string> cache;

        static string FilePath { get { return Path.Combine(Const.DataDir, "options.ini"); } }

        static Dictionary<string, string> Map()
        {
            if (cache != null) return cache;
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (System.IO.File.Exists(FilePath))
                {
                    foreach (string line in System.IO.File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        string s = line.Trim();
                        if (s.Length == 0 || s.StartsWith("#", StringComparison.Ordinal)) continue;
                        int eq = s.IndexOf('=');
                        if (eq <= 0) continue;
                        map[s.Substring(0, eq).Trim()] = s.Substring(eq + 1).Trim();
                    }
                }
            }
            catch { }
            cache = map;
            return cache;
        }

        static bool GetBool(string key, bool def)
        {
            string v = null;
            Map().TryGetValue(key, out v);
            if (v == null) return def;
            return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        static void Set(string key, string value)
        {
            try
            {
                Dictionary<string, string> map = Map();
                map[key] = value;
                Directory.CreateDirectory(Const.DataDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# GitHub 加速器本机选项，删掉这一行任意键即回到默认值");
                foreach (KeyValuePair<string, string> kv in map) sb.AppendLine(kv.Key + "=" + kv.Value);
                System.IO.File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        // 关窗口是否收到托盘继续跑（默认开启）：关掉后关窗就等于退出并还原代理
        public static bool CloseToTray
        {
            get { return GetBool("CloseToTray", true); }
            set { Set("CloseToTray", value ? "1" : "0"); }
        }
    }
}

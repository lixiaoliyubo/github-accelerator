using System;
using System.IO;
using System.Windows;
using Adb.GitHubAccelerator.Shared;

namespace Adb.GitHubAccelerator
{
    // 明暗主题：只换主题字典，界面里所有颜色都是 DynamicResource，切换即时生效
    internal static class Theme
    {
        static Uri light = new Uri("pack://application:,,,/Themes/Light.xaml");
        static Uri dark = new Uri("pack://application:,,,/Themes/Dark.xaml");

        public static bool IsDark { get; private set; }

        // 主题切换后需要重绘的地方（球的文字色、日志配色、背景贴图显隐）挂在这里
        public static event Action Changed;

        public static void Apply(bool isDark)
        {
            IsDark = isDark;
            var md = Application.Current.Resources.MergedDictionaries;
            md.Clear();
            md.Add(new ResourceDictionary { Source = isDark ? dark : light });
            Action handler = Changed;
            if (handler != null) handler();
        }

        public static void Toggle() { Apply(!IsDark); Save(); }

        // 默认明色，只有明确存过 dark 才是暗色
        public static bool LoadSaved()
        {
            try
            {
                string f = Path.Combine(Const.DataDir, "theme.txt");
                if (File.Exists(f)) return File.ReadAllText(f).Trim().Equals("dark", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            return false;
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Const.DataDir);
                File.WriteAllText(Path.Combine(Const.DataDir, "theme.txt"), IsDark ? "dark" : "light");
            }
            catch { }
        }
    }
}

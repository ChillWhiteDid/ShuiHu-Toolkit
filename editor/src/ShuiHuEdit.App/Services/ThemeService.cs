using System;
using System.Windows;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 主题切换。v1 只有深色；结构上留好浅色扩展位。
    /// 主题字典的键名是 <c>Theme/Dark.xaml</c>、<c>Theme/Light.xaml</c>。
    /// </summary>
    public static class ThemeService
    {
        /// <summary>当前主题名（dark / light / system）。</summary>
        public static string CurrentTheme { get; private set; } = "dark";

        /// <summary>
        /// 应用主题。theme 取值：<c>dark</c>（默认）、<c>light</c>（未实现时回退 dark）、
        /// <c>system</c>（跟随系统；v1 简化为 dark）。
        /// </summary>
        public static void Apply(string theme)
        {
            string want = string.IsNullOrEmpty(theme) ? "dark" : theme.Trim().ToLowerInvariant();
            if (want == "system") want = IsSystemDark() ? "dark" : "light";
            if (want != "light") want = "dark";

            string candidate = want == "light" ? "Theme/Light.xaml" : "Theme/Dark.xaml";
            try
            {
                var dict = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/" + candidate, UriKind.Absolute)
                };
                Application.Current.Resources.MergedDictionaries.Clear();
                Application.Current.Resources.MergedDictionaries.Add(dict);
                CurrentTheme = want;
            }
            catch (Exception)
            {
                // Light.xaml 还不存在时退回已有主题（v1 允许）
                if (want != "dark") Apply("dark");
            }
        }

        /// <summary>系统是否深色（读注册表 AppsUseLightTheme；失败按深色）。</summary>
        public static bool IsSystemDark()
        {
            try
            {
                object v = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", null);
                if (v is int) return (int)v == 0;
            }
            catch (Exception) { }
            return true;
        }
    }
}

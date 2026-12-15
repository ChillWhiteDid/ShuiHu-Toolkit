using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 极简 INI 风格设置（一行一个 <c>key=value</c>）。
    ///
    /// <para>位置：优先 exe 同目录 <c>ShuiHuEdit.ini</c>（绿色版约定：解压即用、配置跟着目录走）；
    /// 若该目录不可写（例如装在 Program Files），退回 <c>%LOCALAPPDATA%\ShuiHuEdit\ShuiHuEdit.ini</c>。</para>
    /// </summary>
    public sealed class AppSettings
    {
        private readonly Dictionary<string, string> _map =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private AppSettings(string path)
        {
            FilePath = path;
        }

        /// <summary>实际使用的 ini 路径。</summary>
        public string FilePath { get; private set; }

        // ---- 常用项（都有合理默认值） ----

        /// <summary>上次选择的游戏目录（工具条路径框）。</summary>
        public string LastGameDir
        {
            get { return Get("LastGameDir", string.Empty); }
            set { Set("LastGameDir", value ?? string.Empty); }
        }

        public double WindowWidth
        {
            get { return GetDouble("WindowWidth", 1720); }
            set { Set("WindowWidth", value.ToString("0", CultureInfo.InvariantCulture)); }
        }

        public double WindowHeight
        {
            get { return GetDouble("WindowHeight", 980); }
            set { Set("WindowHeight", value.ToString("0", CultureInfo.InvariantCulture)); }
        }

        public double WindowLeft
        {
            get { return GetDouble("WindowLeft", double.NaN); }
            set { Set("WindowLeft", value.ToString("0", CultureInfo.InvariantCulture)); }
        }

        public double WindowTop
        {
            get { return GetDouble("WindowTop", double.NaN); }
            set { Set("WindowTop", value.ToString("0", CultureInfo.InvariantCulture)); }
        }

        public bool WindowMaximized
        {
            get { return GetBool("WindowMaximized", false); }
            set { Set("WindowMaximized", value ? "1" : "0"); }
        }

        /// <summary>左导航宽度（默认 220，见草图 §13.1）。</summary>
        public double NavWidth
        {
            get { return GetDouble("NavWidth", 220); }
            set { Set("NavWidth", value.ToString("0", CultureInfo.InvariantCulture)); }
        }

        /// <summary>右列宽度（默认 660，见草图 §1.2）。</summary>
        public double RightWidth
        {
            get { return GetDouble("RightWidth", 660); }
            set { Set("RightWidth", value.ToString("0", CultureInfo.InvariantCulture)); }
        }

        /// <summary>主题：dark（默认）/ light（浅色后补）。</summary>
        public string Theme
        {
            get { return Get("Theme", "dark"); }
            set { Set("Theme", value ?? "dark"); }
        }

        /// <summary>无操作 2 秒后刷新游戏进程检测（U3）；默认开。</summary>
        public bool WatchGameProcess
        {
            get { return GetBool("WatchGameProcess", true); }
            set { Set("WatchGameProcess", value ? "1" : "0"); }
        }

        // ---- 读写 ----

        public static AppSettings Load()
        {
            var s = new AppSettings(ResolvePath());
            try
            {
                if (File.Exists(s.FilePath))
                {
                    foreach (string raw in File.ReadAllLines(s.FilePath, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        s._map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch (Exception)
            {
                // 配置坏了不影响启动，用默认值
            }
            return s;
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.AppendLine("; ShuiHuEdit 配置（绿色版：跟着 exe 走）");
                sb.AppendLine("; 由程序自动维护，手工改动前先备份。");
                foreach (KeyValuePair<string, string> kv in _map)
                {
                    sb.AppendLine(kv.Key + "=" + kv.Value);
                }
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // 保存失败不弹窗（下次启动会回到默认值）
            }
        }

        public string Get(string key, string fallback)
        {
            string v;
            return _map.TryGetValue(key, out v) ? v : fallback;
        }

        public void Set(string key, string value)
        {
            _map[key] = value;
        }

        private double GetDouble(string key, double fallback)
        {
            string v;
            if (!_map.TryGetValue(key, out v)) return fallback;
            double d;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return fallback;
        }

        private bool GetBool(string key, bool fallback)
        {
            string v;
            if (!_map.TryGetValue(key, out v)) return fallback;
            v = v.Trim();
            return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolvePath()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string portable = Path.Combine(exeDir, "ShuiHuEdit.ini");
            if (CanWrite(exeDir)) return portable;

            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShuiHuEdit");
            return Path.Combine(local, "ShuiHuEdit.ini");
        }

        private static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".write-probe");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
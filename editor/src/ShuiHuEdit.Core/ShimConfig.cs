using System;
using System.IO;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 只读查看 <c>bin\shim.ini</c> 的逻辑层相关开关。编辑器不修改该文件，
    /// 只用于在拓展修改页提示“游戏启动时是否真的会加载 logic-skills.txt”。
    ///
    /// <para>判定与运行时一致：<c>logic</c> 只有首字符为 <c>1</c> 才启用；
    /// <c>logic_skills</c> 非空且不是 0/off/false/no 时启用。缺失键按关闭处理。</para>
    /// </summary>
    public sealed class ShimLogicSettings
    {
        public bool FileExists { get; internal set; }
        public bool LogicEnabled { get; internal set; }
        public bool LogicSkillsEnabled { get; internal set; }
        /// <summary>原始值（未找到为 null）；用于 UI 诊断。</summary>
        public string LogicValue { get; internal set; }
        public string LogicSkillsValue { get; internal set; }
    }

    public static class ShimConfig
    {
        public static ShimLogicSettings ReadLogicSettings(string iniPath)
        {
            var result = new ShimLogicSettings();
            if (string.IsNullOrEmpty(iniPath) || !File.Exists(iniPath)) return result;
            result.FileExists = true;
            result.LogicEnabled = false;
            result.LogicSkillsEnabled = false;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(iniPath, Encoding.UTF8);
            }
            catch (Exception)
            {
                return result;
            }

            bool inShim = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (i == 0 && line.Length > 0 && line[0] == '\uFEFF') line = line.Substring(1);
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#') continue;
                if (trimmed[0] == '[')
                {
                    int end = trimmed.IndexOf(']');
                    string section = end > 1 ? trimmed.Substring(1, end - 1).Trim() : string.Empty;
                    inShim = section.Equals("shim", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inShim) continue;

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                if (key.Equals("logic", StringComparison.OrdinalIgnoreCase) &&
                    result.LogicValue == null)
                {
                    result.LogicValue = value;
                    result.LogicEnabled = value.Length > 0 && value[0] == '1';
                }
                else if (key.Equals("logic_skills", StringComparison.OrdinalIgnoreCase) &&
                         result.LogicSkillsValue == null)
                {
                    result.LogicSkillsValue = value;
                    result.LogicSkillsEnabled = value.Length > 0 &&
                        !value.Equals("0", StringComparison.OrdinalIgnoreCase) &&
                        !value.Equals("off", StringComparison.OrdinalIgnoreCase) &&
                        !value.Equals("false", StringComparison.OrdinalIgnoreCase) &&
                        !value.Equals("no", StringComparison.OrdinalIgnoreCase);
                }
            }
            return result;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ShuiHuEdit.App.Services
{
    /// <summary>
    /// 「资源管理器式」自然排序（数字按数值比较）：<c>ACT2-2 &lt; ACT10-1</c>，与 Windows 资源管理器一致。
    ///
    /// <para>默认的 <see cref="StringComparer.OrdinalIgnoreCase"/> 是逐字符比较，会得到
    /// ACT10-1 &lt; ACT2-2（用户实测反馈的排序问题）；本比较器改用 shlwapi 的
    /// <c>StrCmpLogicalW</c> —— 就是资源管理器排序用的同一套逻辑（系统自带，无第三方依赖）。</para>
    /// </summary>
    public sealed class NaturalStringComparer : IComparer<string>
    {
        /// <summary>单例（无状态）。</summary>
        public static readonly NaturalStringComparer Instance = new NaturalStringComparer();

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int StrCmpLogicalW(string x, string y);

        private static bool _nativeUnavailable;

        public int Compare(string x, string y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;

            if (!_nativeUnavailable)
            {
                try
                {
                    return StrCmpLogicalW(x, y);
                }
                catch (Exception)
                {
                    // 极端情况下（非 Windows / shlwapi 不可用）退回序号比较，不让排序把界面搞崩
                    _nativeUnavailable = true;
                }
            }
            return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>按完整路径的自然顺序比较（只比文件名部分，再由调用方决定排序键）。</summary>
        public static int CompareFileNames(string pathA, string pathB)
        {
            return Instance.Compare(
                string.IsNullOrEmpty(pathA) ? null : System.IO.Path.GetFileName(pathA),
                string.IsNullOrEmpty(pathB) ? null : System.IO.Path.GetFileName(pathB));
        }
    }
}
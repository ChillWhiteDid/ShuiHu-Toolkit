using System;
using System.IO;

namespace ShuiHuEdit.Cli
{
    /// <summary>文件系统相关的小判定（保持旧 CLI 的落盘语义）。</summary>
    public static class CliFs
    {
        /// <summary>
        /// 目标文件是否带「只读」属性。
        ///
        /// <para>旧 CLI 的 <c>sh_write_file</c> 是「先写 <c>.tmp</c> 再 <c>CopyFileA(tmp, path, FALSE)</c>」，
        /// 目标只读时 CopyFile 直接失败（返回码 -5），旧 CLI 打印「写入失败」并中止、<b>原文件不变</b>。
        /// 本项目的 Core <see cref="ShuiHuEdit.Core.FileIo.WriteAtomic"/> 出于 GUI 体验会先清只读位再写，
        /// 因此 CLI 层在写盘前显式判一次只读，复刻旧行为（落盘语义）。</para>
        /// </summary>
        public static bool IsReadOnly(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                return (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

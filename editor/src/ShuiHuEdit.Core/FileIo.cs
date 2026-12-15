using System;
using System.IO;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 备份与安全写入。语义继承旧 <c>fileio.c</c> / <c>goodsfile.c</c>：
    ///
    /// <para><b>两类备份位置不同，别混</b>（旧实现就是这样，保持兼容）：</para>
    /// <list type="bullet">
    ///   <item>存档：&lt;存档目录&gt;\backup_save\&lt;原名&gt;_YYYYMMDD-HHMMSS.sav（见 fileio.c）</item>
    ///   <item>游戏本体数据（GOODS/HUMAN/MAP/ACT）：同目录 &lt;原名&gt;_YYYYMMDD-HHMMSS.bak</item>
    /// </list>
    ///
    /// <para><b>安全写入</b>：先写 <c>&lt;path&gt;.tmp</c>，校验长度，再覆盖目标；
    /// 覆盖前调用方必须已备份（本类不替调用方决定备份策略）。</para>
    /// </summary>
    public static class FileIo
    {
        /// <summary>备份目录名（存档用）。</summary>
        public const string SaveBackupDirName = "backup_save";

        /// <summary>时间戳格式：与旧 C 的 <c>YYYYMMDD-HHMMSS</c> 一致。</summary>
        public const string TimeStampFormat = "yyyyMMdd-HHmmss";

        /// <summary>目录是否存在。对应 <c>sh_dir_exists</c>。</summary>
        public static bool DirExists(string path)
        {
            return !string.IsNullOrEmpty(path) && Directory.Exists(path);
        }

        /// <summary>文件是否存在（不做路径合法化）。</summary>
        public static bool FileExists(string path)
        {
            return !string.IsNullOrEmpty(path) && File.Exists(path);
        }

        /// <summary>
        /// 读整个文件。失败抛 <see cref="IOException"/> 等；调用方按模块错误码包装。
        /// </summary>
        public static byte[] ReadAllBytes(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            return File.ReadAllBytes(path);
        }

        /// <summary>
        /// 在 <c>&lt;文件目录&gt;\backup_save\</c> 下创建存档备份
        /// <c>&lt;完整文件名&gt;_YYYYMMDD-HHMMSS.sav</c>（同名已存在则顺延一秒，不覆盖已有备份）。
        /// <para>命名与旧 <c>fileio.c</c> 完全一致，例如 <c>save0.sav_20261127-145643.sav</c>——
        /// 注意是「保留原扩展名 + 再追加 .sav」，不是替换扩展名。</para>
        /// </summary>
        /// <returns>备份文件完整路径。</returns>
        public static string MakeSaveBackup(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            string backupDir = Path.Combine(dir ?? ".", SaveBackupDirName);
            Directory.CreateDirectory(backupDir);
            return CopyWithTimestamp(path, backupDir, ".sav", keepFullName: true);
        }

        /// <summary>
        /// 在文件同目录创建 <c>&lt;完整文件名&gt;_YYYYMMDD-HHMMSS.bak</c> 备份（不覆盖已有文件）。
        /// <para>命名与旧 <c>goodsfile.c</c>/<c>mapfile.c</c> 一致，例如
        /// <c>GOODS.DAB_20261127-145730.bak</c>、<c>N03.MAP_20261127-145731.bak</c>。</para>
        /// </summary>
        /// <returns>备份文件完整路径。</returns>
        public static string MakeSiblingBackup(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            string full = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(full);
            return CopyWithTimestamp(full, dir ?? ".", ".bak", keepFullName: true);
        }

        private static string CopyWithTimestamp(string sourcePath, string destDir, string destExt, bool keepFullName)
        {
            string full = Path.GetFullPath(sourcePath);
            byte[] bytes = File.ReadAllBytes(full);
            string baseName = keepFullName
                ? Path.GetFileName(full)            // 旧 C：s0.sav_<ts>.sav / GOODS.DAB_<ts>.bak
                : Path.GetFileNameWithoutExtension(full);
            // 同一秒内重复备份时顺延 1 秒，绝不覆盖已有备份（旧实现的「不覆盖已有文件」语义）。
            for (int attempt = 0; attempt < 60; attempt++)
            {
                DateTime stamp = DateTime.Now.AddSeconds(attempt);
                string candidate = Path.Combine(
                    destDir,
                    baseName + "_" + stamp.ToString(TimeStampFormat) + destExt);
                if (File.Exists(candidate)) continue;
                File.WriteAllBytes(candidate, bytes);
                // 备份后校验：长度一致才算成功（旧实现也做这一步）。
                if (new FileInfo(candidate).Length != bytes.Length)
                    throw new IOException("备份长度校验失败: " + candidate);
                return candidate;
            }
            throw new IOException("无法创建备份（同名前缀备份过多）: " + full);
        }

        /// <summary>
        /// 原子写入：写 <c>&lt;path&gt;.tmp</c> → 校验长度 → 覆盖目标。
        /// <paramref name="allowClearReadOnly"/> = true（默认）时，目标是只读会先清只读位再写
        /// （旧实现用 SetFileAttributes 处理过同问题）；传 false 则保持「只读目标必失败」的旧
        /// <c>sh_write_file</c> 语义（抛 <see cref="UnauthorizedAccessException"/>）。
        /// 想在 GUI 层显式提示"文件只读、拒绝写入"时传 false。
        /// </summary>
        public static void WriteAtomic(string path, byte[] data, bool allowClearReadOnly = true)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            if (data == null) throw new ArgumentNullException(nameof(data));

            string full = Path.GetFullPath(path);
            string tmp = full + ".tmp";

            // 只读目标的处理放在最前面：不允许清只读位时，直接失败且不产生 .tmp
            if (File.Exists(full))
            {
                FileAttributes attr = File.GetAttributes(full);
                if ((attr & FileAttributes.ReadOnly) != 0)
                {
                    if (!allowClearReadOnly)
                        throw new UnauthorizedAccessException("目标文件是只读: " + full);
                    File.SetAttributes(full, attr & ~FileAttributes.ReadOnly);
                }
            }

            File.WriteAllBytes(tmp, data);
            if (new FileInfo(tmp).Length != data.Length)
            {
                TryDelete(tmp);
                throw new IOException("临时文件长度校验失败: " + tmp);
            }

            // File.Copy(..., overwrite:true) 在本机 NTFS 上是覆盖写；失败则退回 Delete+Move。
            try
            {
                File.Copy(tmp, full, true);
                TryDelete(tmp);
            }
            catch (IOException)
            {
                TryDelete(full);
                File.Move(tmp, full);
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { /* 清理失败不影响主流程 */ }
            catch (UnauthorizedAccessException) { /* 同上 */ }
        }

        /// <summary>
        /// 相对路径解析：把 <paramref name="candidate"/> 规范成绝对路径（不存在也返回规范化结果）。
        /// </summary>
        public static string Normalize(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            return Path.GetFullPath(path);
        }

        /// <summary>把 UTF-8/Big5 两种来源的字符串写文件（仅文档用；数据文件一律 WriteAtomic）。</summary>
        public static void WriteAllTextUtf8Bom(string path, string text)
        {
            File.WriteAllText(path, text, new UTF8Encoding(true));
        }
    }
}
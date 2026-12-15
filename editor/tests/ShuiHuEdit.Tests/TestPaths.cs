using System;
using System.IO;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 路径解析。测试只允许通过本类拿路径，避免每个套件自己拼相对路径。
    ///
    /// <para>仓库布局（见 doc\editor\开发说明.md §1）：</para>
    /// <code>
    /// &lt;repo&gt;\editor\tests\ShuiHuEdit.Tests\bin\Release\net48\  ← 本程序
    /// &lt;repo&gt;\doc\reverse\evidence\    ← 9 个证据样本（主样本 probe_stats.sav 等）
    /// &lt;repo&gt;\out\game\               ← 游戏副本（gitignore；本机有：Data/Map/Save/...）
    /// &lt;repo&gt;\out\tmp\tests\          ← 测试工作区（每次可重建）
    /// </code>
    /// </summary>
    public static class TestPaths
    {
        private static string _repoRoot;

        /// <summary>仓库根目录（向上找 <c>editor\ShuiHuEdit.sln</c> 标记）。</summary>
        public static string RepoRoot
        {
            get
            {
                if (_repoRoot != null) return _repoRoot;
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                for (int i = 0; i < 12 && dir != null; i++)
                {
                    string marker = Path.Combine(dir, "editor", "ShuiHuEdit.sln");
                    if (File.Exists(marker)) { _repoRoot = Path.GetFullPath(dir); return _repoRoot; }
                    DirectoryInfo parent = Directory.GetParent(dir);
                    dir = parent == null ? null : parent.FullName;
                }
                throw new InvalidOperationException("找不到仓库根（从 " + AppDomain.CurrentDomain.BaseDirectory + " 向上未发现 editor\\ShuiHuEdit.sln）");
            }
        }

        /// <summary>证据样本目录：&lt;repo&gt;\doc\reverse\evidence。</summary>
        public static string EvidenceDir { get { return Path.Combine(RepoRoot, "doc", "reverse", "evidence"); } }

        /// <summary>游戏副本目录：&lt;repo&gt;\out\game（可能不存在，gitignore）。</summary>
        public static string GameDir { get { return Path.Combine(RepoRoot, "out", "game"); } }

        /// <summary>游戏数据目录：&lt;repo&gt;\out\game\Data。</summary>
        public static string GameDataDir { get { return Path.Combine(GameDir, "Data"); } }

        /// <summary>游戏地图目录：&lt;repo&gt;\out\game\Map。</summary>
        public static string GameMapDir { get { return Path.Combine(GameDir, "Map"); } }

        /// <summary>游戏存档目录：&lt;repo&gt;\out\game\Save。</summary>
        public static string GameSaveDir { get { return Path.Combine(GameDir, "Save"); } }

        /// <summary>测试工作区根：&lt;repo&gt;\out\tmp\tests。</summary>
        public static string WorkRoot { get { return Path.Combine(RepoRoot, "out", "tmp", "tests"); } }

        /// <summary>取（必要时创建）一个干净的测试子目录。</summary>
        public static string FreshWorkDir(string name)
        {
            string dir = Path.Combine(WorkRoot, name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>证据样本完整路径。</summary>
        public static string Evidence(string fileName)
        {
            return Path.Combine(EvidenceDir, fileName);
        }

        /// <summary>主证据样本 probe_stats.sav。</summary>
        public static string ProbeStats { get { return Evidence("probe_stats.sav"); } }

        /// <summary>游戏数据文件是否存在（不存在时由套件打印 SKIP 而不是 FAIL）。</summary>
        public static bool HasGameData
        {
            get
            {
                return File.Exists(Path.Combine(GameDataDir, "GOODS.DAB"))
                    && File.Exists(Path.Combine(GameDataDir, "HUMAN.HUM"));
            }
        }

        /// <summary>游戏地图文件是否存在（<paramref name="baseName"/> 不带扩展名）。</summary>
        public static bool HasMap(string baseName)
        {
            return File.Exists(Path.Combine(GameMapDir, baseName + ".MAP"))
                && File.Exists(Path.Combine(GameMapDir, baseName + ".ACT"));
        }

        /// <summary>文件 SHA-256（大写十六进制）。</summary>
        public static string Sha256(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new System.Text.StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("X2"));
                return sb.ToString();
            }
        }

        /// <summary>把证据样本复制到工作目录，返回副本路径（不动原件）。</summary>
        public static string CopyEvidence(string fileName, string workDir)
        {
            string src = Evidence(fileName);
            string dst = Path.Combine(workDir, Path.GetFileName(fileName));
            File.Copy(src, dst, true);
            return dst;
        }
    }
}

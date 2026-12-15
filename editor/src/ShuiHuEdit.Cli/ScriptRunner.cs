using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// <c>--script &lt;ops.json&gt; [-y]</c>：把一串操作写成 JSON，按序执行，便于「同一操作序列可复现」。
    ///
    /// <para>语义：</para>
    /// <list type="bullet">
    ///   <item>每个 op 就是一条等价命令行；全局 <c>-y</c> 决定是否落盘（不加 = 全部干跑）。</item>
    ///   <item>每步打印 <c>[i/N] cmd file ... =&gt; ok|fail (exit)</c>；失败时把该步的详细输出缩进附在后面。</item>
    ///   <item>末尾打印每个被操作文件的 SHA-256（大写），用于事后核对。</item>
    ///   <item>全部成功 exit 0；任一步失败 exit 1（**继续执行**后续步骤，最后汇总）；未知 cmd / 脚本格式错 exit 2。</item>
    /// </list>
    /// </summary>
    public static class ScriptRunner
    {
        /// <summary>脚本入口（<c>a[0] == "--script"</c>）。</summary>
        public static int Run(string[] a)
        {
            int argc = CliArgs.Argc(a);
            string jsonPath = null;
            bool yes = false;
            for (int i = 2; i < argc; i++)
            {
                string s = CliArgs.Arg(a, i);
                if (s == null) continue;
                if (s == "-y") yes = true;
                else if (!CliArgs.IsDash(s) && jsonPath == null) jsonPath = s;
            }
            if (jsonPath == null)
            {
                CliOut.Line("用法: ShuiHuEdit.Cli --script <ops.json> [-y]");
                return 2;
            }

            string text;
            try
            {
                text = File.ReadAllText(jsonPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                CliOut.Line("无法读取脚本: " + jsonPath + "（" + ex.Message + "）");
                return 2;
            }

            JsonValue root;
            try
            {
                root = JsonParser.Parse(text);
            }
            catch (FormatException ex)
            {
                CliOut.Line("脚本 JSON 解析失败: " + ex.Message);
                return 2;
            }

            JsonValue ops = root != null ? root.Get("ops") : null;
            if (ops == null || ops.Type != JsonValue.Kind.Array)
            {
                CliOut.Line("脚本缺少 ops 数组。");
                return 2;
            }

            int total = ops.Count;
            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int failed = 0;

            for (int i = 0; i < total; i++)
            {
                JsonValue op = ops.Items[i];
                if (op == null || op.Type != JsonValue.Kind.Object)
                {
                    CliOut.Line("[错误] 第 " + (i + 1) + " 个 op 不是对象。");
                    return 2;
                }

                string cmd = op.GetString("cmd", string.Empty);
                if (string.IsNullOrEmpty(cmd))
                {
                    CliOut.Line("[错误] 第 " + (i + 1) + " 个 op 缺少 cmd。");
                    return 2;
                }

                string err;
                string[] cmdArgs;
                int build = BuildArgs(op, cmd, yes, out cmdArgs, out err);
                if (build != 0)
                {
                    CliOut.Line("[错误] 第 " + (i + 1) + " 个 op（" + cmd + "）: " + err);
                    return 2;
                }

                string detail;
                int rc;
                CliOut.BeginCapture();
                try
                {
                    rc = Program.Dispatch(cmdArgs);
                }
                catch (Exception ex)
                {
                    rc = 1;
                    CliOut.Line("[内部错误] " + ex.GetType().Name + ": " + ex.Message);
                }
                finally
                {
                    detail = CliOut.EndCapture();
                }

                CliOut.Line("[" + (i + 1) + "/" + total + "] " + Describe(op, cmd) +
                            " => " + (rc == 0 ? "ok" : "fail") + " (" + rc + ")");
                if (rc != 0)
                {
                    failed++;
                    foreach (string line in SplitLines(detail))
                    {
                        if (line.Length == 0) continue;
                        CliOut.Line("    " + line);
                    }
                }

                string file = op.GetString("file", null);
                if (!string.IsNullOrEmpty(file) && seen.Add(file)) files.Add(file);
            }

            CliOut.Blank();
            foreach (string f in files)
            {
                CliOut.Line("SHA-256 " + f + " = " + FileSha256(f));
            }
            if (failed > 0) CliOut.Line("汇总: " + failed + " / " + total + " 步失败");

            return failed > 0 ? 1 : 0;
        }

        // ================================================================== JSON → 命令行

        /// <summary>把一个 op 拼成等价命令行参数（不含程序名，<c>[0]</c> 是命令名）。</summary>
        private static int BuildArgs(JsonValue op, string cmd, bool yes, out string[] cmdArgs, out string err)
        {
            cmdArgs = null;
            err = null;

            string file = op.GetString("file", string.Empty);
            List<string> args;
            switch (cmd)
            {
                case "fields":
                    args = new List<string> { "-fields" };
                    break;

                case "money":
                    args = new List<string> { "-money", file, Token(op, "value") };
                    break;
                case "set":
                    args = new List<string> { "-set", file, Token(op, "type"), Token(op, "field"), Token(op, "value") };
                    break;
                case "unlock-hidden":
                    args = new List<string> { "-unlock-hidden", file, Token(op, "type") };
                    break;
                case "items":
                    args = new List<string> { "-items", file, Token(op, "type") };
                    break;
                case "tree":
                    args = new List<string> { "-tree", file, Token(op, "type") };
                    break;
                case "slot":
                    args = new List<string> { "-slot", file, Token(op, "type"), Token(op, "slot"), Token(op, "item") };
                    break;
                case "cache":
                    args = new List<string> { "-cache", file, Token(op, "type"), Token(op, "slot"), Token(op, "which"), Token(op, "value") };
                    break;
                case "verify":
                    args = new List<string> { "-verify", file };
                    break;
                case "list":
                    args = new List<string> { "-list", file };
                    if (op.Get("meta") != null && op.Get("meta").Type != JsonValue.Kind.Null) args.Add("-m");
                    break;
                case "m":
                    args = new List<string> { "-m", file };
                    break;
                case "goods":
                    args = new List<string> { "-goods", file };
                    if (op.Get("id") != null) args.Add(Token(op, "id"));
                    break;
                case "goods-set":
                    args = new List<string> { "-goods-set", file, Token(op, "id"), Token(op, "field"), Token(op, "value") };
                    break;
                case "map":
                    args = new List<string> { "-map", file };
                    if (op.Get("x") != null && op.Get("y") != null) args.Add(Token(op, "x"));
                    if (op.Get("y") != null) args.Add(Token(op, "y"));
                    if (op.Get("x") == null && op.Get("y") != null) args.Add(Token(op, "y"));
                    break;
                case "map-set":
                    args = new List<string> { "-map-set", file, Token(op, "x"), Token(op, "y"), Token(op, "tile") };
                    break;
                case "act":
                    args = new List<string> { "-act", file };
                    if (op.Get("index") != null) args.Add(Token(op, "index"));
                    break;
                case "act-set":
                    args = new List<string> { "-act-set", file, Token(op, "index"), Token(op, "field"), Token(op, "value") };
                    break;

                default:
                    err = "未知 cmd（可用 money/set/unlock-hidden/items/tree/slot/cache/verify/list/m/"
                          + "goods/goods-set/map/map-set/act/act-set/fields）";
                    return 2;
            }

            if (cmd != "fields" && string.IsNullOrEmpty(file))
            {
                err = "缺少 file";
                return 2;
            }

            // 校验必填 token 没有缺（Token 缺省返回空串，这里统一拦一次，避免把空串当参数）。
            for (int i = 1; i < args.Count; i++)
            {
                if (args[i] == null)
                {
                    err = "第 " + i + " 个参数为空";
                    return 2;
                }
            }

            if (yes) args.Add("-y");
            cmdArgs = args.ToArray();
            return 0;
        }

        /// <summary>取一个 JSON 字段值并转成命令行文本（字符串原样、数字用不变文化格式）。</summary>
        private static string Token(JsonValue op, string key)
        {
            JsonValue v = op.Get(key);
            if (v == null || v.Type == JsonValue.Kind.Null) return string.Empty;
            switch (v.Type)
            {
                case JsonValue.Kind.String: return v.AsString;
                case JsonValue.Kind.Bool: return v.AsBool ? "true" : "false";
                case JsonValue.Kind.Number:
                    {
                        double d = v.AsDouble;
                        if (Math.Abs(d - Math.Round(d)) < 1e-9)
                        {
                            return ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture);
                        }
                        return d.ToString("R", CultureInfo.InvariantCulture);
                    }
                default: return string.Empty;
            }
        }

        /// <summary>一行摘要（<c>cmd file …</c>）。</summary>
        private static string Describe(JsonValue op, string cmd)
        {
            var sb = new StringBuilder(cmd);
            string file = op.GetString("file", null);
            if (!string.IsNullOrEmpty(file)) sb.Append(' ').Append(file);
            string[] extraKeys = { "type", "field", "slot", "item", "which", "value", "id", "index", "x", "y", "tile" };
            foreach (string k in extraKeys)
            {
                if (op.Get(k) == null) continue;
                sb.Append(' ').Append(k).Append('=').Append(Token(op, k));
            }
            return sb.ToString();
        }

        /// <summary>按行拆（stdout 捕获里行尾是 CRLF）。</summary>
        private static string[] SplitLines(string s)
        {
            if (string.IsNullOrEmpty(s)) return new string[0];
            return s.Replace("\r\n", "\n").Split('\n');
        }

        /// <summary>文件 SHA-256（大写）；文件不存在返回 <c>&lt;missing&gt;</c>。</summary>
        private static string FileSha256(string path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                if (!File.Exists(full)) return "<missing>";
                return CliIo.Sha256Hex(File.ReadAllBytes(full));
            }
            catch (Exception)
            {
                return "<error>";
            }
        }
    }
}

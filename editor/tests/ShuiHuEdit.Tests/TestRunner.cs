using System;
using System.Collections.Generic;
using System.Text;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 一个测试套件。约定：
    /// <list type="bullet">
    ///   <item>类必须是 public、非抽象、有公共无参构造函数；</item>
    ///   <item>实现本接口，<see cref="Run"/> 里用 <see cref="TestRunner"/> 记录断言；</item>
    ///   <item>文件放在 <c>editor\tests\ShuiHuEdit.Tests\</c>，命名 <c>&lt;模块名&gt;Tests.cs</c>。</item>
    /// </list>
    /// <see cref="Program"/> 用反射自动发现并执行所有套件 —— 新增套件不需要改 Program.cs。
    /// </summary>
    public interface ITestSuite
    {
        /// <summary>套件名（出现在报告里，建议用模块英文名，如 "save"）。</summary>
        string Name { get; }

        /// <summary>执行套件。断言失败不要抛异常（抛了也按失败记录，但会丢掉后续断言）。</summary>
        void Run(TestRunner t);
    }

    /// <summary>
    /// 极简断言收集器 + 报告输出。不依赖任何第三方测试框架。
    /// </summary>
    public sealed class TestRunner
    {
        private readonly List<string> _failures = new List<string>();
        private string _current = string.Empty;

        /// <summary>断言总数。</summary>
        public int Checks { get; private set; }

        /// <summary>失败数。</summary>
        public int Failures { get { return _failures.Count; } }

        /// <summary>失败明细（已格式化）。</summary>
        public IReadOnlyList<string> FailureDetails { get { return _failures; } }

        /// <summary>当前测试段（只影响失败信息前缀）。</summary>
        public void Section(string name)
        {
            _current = name ?? string.Empty;
        }

        /// <summary>真值断言。</summary>
        public bool Check(bool condition, string what)
        {
            Checks++;
            if (!condition)
            {
                string msg = (_current.Length > 0 ? "[" + _current + "] " : string.Empty) + what;
                _failures.Add(msg);
                Console.WriteLine("  FAIL  " + msg);
            }
            return condition;
        }

        /// <summary>相等断言（打印期望/实际）。</summary>
        public bool Eq(object expected, object actual, string what)
        {
            bool ok = Equals(expected, actual);
            return Check(ok, ok ? what : what + "：期望=" + Format(expected) + " 实际=" + Format(actual));
        }

        /// <summary>整数相等断言（常用，省装箱差异）。</summary>
        public bool EqInt(long expected, long actual, string what)
        {
            bool ok = expected == actual;
            return Check(ok, ok ? what : what + "：期望=" + expected + " 实际=" + actual);
        }

        /// <summary>字符串相等断言。</summary>
        public bool EqStr(string expected, string actual, string what)
        {
            bool ok = string.Equals(expected, actual, StringComparison.Ordinal);
            return Check(ok, ok ? what : what + "：期望=\"" + expected + "\" 实际=\"" + actual + "\"");
        }

        /// <summary>字节数组相等断言（打印首个差异位置）。</summary>
        public bool EqBytes(byte[] expected, byte[] actual, string what)
        {
            Checks++;
            if (expected == null || actual == null)
            {
                bool same = ReferenceEquals(expected, actual);
                if (!same) _failures.Add(what + "：其中一方为 null");
                return same;
            }
            if (expected.Length != actual.Length)
            {
                _failures.Add(what + "：长度不同（期望 " + expected.Length + " 实际 " + actual.Length + "）");
                return false;
            }
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    _failures.Add(what + "：首个差异 @0x" + i.ToString("X") +
                                  "（期望 0x" + expected[i].ToString("X2") + " 实际 0x" + actual[i].ToString("X2") + "）");
                    return false;
                }
            }
            return true;
        }

        /// <summary>标记一条失败（用于「数据文件缺失但不想静默跳过」的场合）。</summary>
        public void Fail(string what)
        {
            Checks++;
            string msg = (_current.Length > 0 ? "[" + _current + "] " : string.Empty) + what;
            _failures.Add(msg);
            Console.WriteLine("  FAIL  " + msg);
        }

        /// <summary>打印一条普通信息（不影响结果）。</summary>
        public static void Info(string message)
        {
            Console.WriteLine("  ..    " + message);
        }

        private static string Format(object v)
        {
            if (v == null) return "null";
            if (v is byte) return "0x" + ((byte)v).ToString("X2");
            return v.ToString();
        }

        /// <summary>输出汇总；返回是否全部通过。</summary>
        public bool PrintSummary(string suiteName, TimeSpan elapsed)
        {
            var sb = new StringBuilder();
            sb.Append("  ").Append(suiteName.PadRight(14))
              .Append(" checks=").Append(Checks)
              .Append("  failures=").Append(Failures)
              .Append("  ").Append((int)elapsed.TotalMilliseconds).Append("ms");
            Console.WriteLine(sb.ToString());
            return Failures == 0;
        }
    }
}
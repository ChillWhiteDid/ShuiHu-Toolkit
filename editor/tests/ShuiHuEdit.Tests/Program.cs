using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace ShuiHuEdit.Tests
{
    /// <summary>
    /// 测试入口。用法：
    /// <code>
    /// ShuiHuEdit.Tests.exe                 跑全部套件
    /// ShuiHuEdit.Tests.exe save            只跑名字含 "save" 的套件
    /// ShuiHuEdit.Tests.exe -v              跑全部并打印通过项数量之外的更多信息
    /// </code>
    /// 退出码：0 = 全通过，1 = 有失败，2 = 没有发现任何套件。
    ///
    /// <para>套件通过反射发现：任何 public、非抽象、实现 <see cref="ITestSuite"/>、有公共无参构造函数的类型。
    /// 因此新增模块测试只需新增一个文件，<b>不要改本文件</b>。</para>
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            string filter = null;
            foreach (string a in args)
            {
                if (a == "-v" || a == "--verbose") continue;
                if (a.StartsWith("-", StringComparison.Ordinal)) continue;
                filter = a;
            }

            Console.WriteLine("ShuiHuEdit.Tests  repo=" + TestPaths.RepoRoot);
            Console.WriteLine("  evidence=" + TestPaths.EvidenceDir);
            Console.WriteLine("  game    =" + TestPaths.GameDir + (TestPaths.HasGameData ? "" : "  (缺游戏数据文件：相关套件会 SKIP)"));
            Console.WriteLine();

            List<ITestSuite> suites = DiscoverSuites();
            if (suites.Count == 0)
            {
                Console.WriteLine("没有发现任何 ITestSuite（检查套件是否为 public 且有公共无参构造函数）");
                return 2;
            }

            int totalChecks = 0, totalFailures = 0, ran = 0;
            var failedNames = new List<string>();
            var swAll = Stopwatch.StartNew();

            foreach (ITestSuite suite in suites)
            {
                if (filter != null &&
                    suite.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    suite.GetType().Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                ran++;
                Console.WriteLine("== " + suite.Name + " (" + suite.GetType().Name + ") ==");
                var runner = new TestRunner();
                var sw = Stopwatch.StartNew();
                try
                {
                    suite.Run(runner);
                }
                catch (Exception ex)
                {
                    runner.Fail("套件抛异常：" + ex.GetType().Name + ": " + ex.Message);
                }
                sw.Stop();

                bool ok = runner.PrintSummary(suite.Name, sw.Elapsed);
                if (!ok)
                {
                    failedNames.Add(suite.Name + "(" + runner.Failures + ")");
                    foreach (string d in runner.FailureDetails) Console.WriteLine("        - " + d);
                }
                totalChecks += runner.Checks;
                totalFailures += runner.Failures;
                Console.WriteLine();
            }

            swAll.Stop();
            Console.WriteLine("-----------------------------------------------");
            Console.WriteLine("套件 " + ran + " 个，断言 " + totalChecks + " 条，失败 " + totalFailures + " 条，用时 " + (int)swAll.Elapsed.TotalMilliseconds + " ms");
            if (totalFailures == 0)
            {
                Console.WriteLine("ShuiHuEdit.Tests: PASS");
                return 0;
            }
            Console.WriteLine("ShuiHuEdit.Tests: FAIL  (" + string.Join(", ", failedNames) + ")");
            return 1;
        }

        private static List<ITestSuite> DiscoverSuites()
        {
            var result = new List<ITestSuite>();
            Assembly asm = typeof(Program).Assembly;
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

            foreach (Type t in types.OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                if (t.IsAbstract || t.IsInterface || !t.IsClass) continue;
                if (!typeof(ITestSuite).IsAssignableFrom(t)) continue;
                ConstructorInfo ctor = t.GetConstructor(Type.EmptyTypes);
                if (ctor == null) continue;
                try { result.Add((ITestSuite)ctor.Invoke(null)); }
                catch (Exception) { /* 构造失败视为该套件缺席，不阻断其他套件 */ }
            }
            return result;
        }
    }
}
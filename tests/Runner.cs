using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace RigTune.Tests
{
    static class Runner
    {
        [STAThread]
        static int Main(string[] args)
        {
            string folder = args[0];
            string only = args.Length > 1 ? args[1] : null;
            int passed = 0;
            var failed = new List<string>();
            FakePc.Create(folder);
            try
            {
                foreach (MethodInfo test in new[] { typeof(CoreTests), typeof(WindowTests), typeof(LookTests), typeof(FeatureTests) }.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)).Where(m => m.GetParameters().Length == 0))
                {
                    if (only != null && test.Name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string name = test.Name.Replace('_', ' ');
                    var time = Stopwatch.StartNew();
                    try
                    {
                        FakePc.Reset();
                        test.Invoke(null, null);
                        passed++;
                        Console.WriteLine("  ok    " + name + "  (" + time.ElapsedMilliseconds + " ms)");
                    }
                    catch (Exception ex)
                    {
                        Exception real = ex is TargetInvocationException ? ex.InnerException : ex;
                        failed.Add(name);
                        Console.WriteLine("  FAIL  " + name + "\n      " + (real is Failure ? real.Message : real.ToString()));
                    }
                }
            }
            finally { FakePc.Destroy(); }
            Console.WriteLine();
            Console.WriteLine(passed + " passed, " + failed.Count + " failed");
            return failed.Count == 0 && passed > 0 ? 0 : 1;
        }
    }
}

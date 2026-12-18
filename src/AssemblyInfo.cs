using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: AssemblyTitle("RigTune")]
[assembly: AssemblyDescription("PC optimizer that shows every change first and can undo it")]
[assembly: AssemblyProduct("RigTune")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: ComVisible(false)]

// Without this the runtime falls back to .NET 4.0 behaviour (no per-monitor DPI, no long paths).
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

// Only load Windows DLLs from System32, never from the folder the exe sits in.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

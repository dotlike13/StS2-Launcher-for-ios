using System.Runtime.InteropServices;
using MegaCrit.Sts2.Core.Nodes;

namespace Sts2Apple.Sts2AotProbe;

public static class Exports
{
    // Referencing a concrete game type forces the Native AOT compiler to consume
    // sts2.dll instead of proving the unused reference can be trimmed away.
    [UnmanagedCallersOnly(EntryPoint = "sts2_aot_probe")]
    public static int Run() => typeof(NGame).Assembly.GetName().Name == "sts2" ? 42 : -1;
}

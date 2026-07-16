using System.Runtime.InteropServices;

namespace Sts2Apple.NativeAotBaseline;

public static class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "sts2_aot_baseline")]
    public static int Run() => 42;
}

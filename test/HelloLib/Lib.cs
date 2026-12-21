using System;
using System.Runtime.InteropServices;

public static class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "hello_add")]
    public static int Add(int a, int b) => UnboxProbe.Run() ? a + b : int.MinValue;
}

// Unboxing-stub smoke for the shared-library link (the Hello executable runs
// the same check; see test/Program.cs): a delegate bound to a boxed struct's
// override points at ILC's unboxing stub, and asking it for its method makes
// the runtime resolve that stub. zig's macOS link used to leave the stubs
// inside the managed-code range, where that lookup dereferenced a null LSDA
// (SIGSEGV - issue #136). CI's ctypes call then sees a crash or a wrong sum.
readonly struct UnboxProbe(int value)
{
    public override string ToString() => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static bool Run()
    {
        object boxed = new UnboxProbe(42);
        Func<string> probe = boxed.ToString;
        return probe() == "42" && System.Diagnostics.DiagnosticMethodInfo.Create(probe) is not { Name: not "ToString" };
    }
}

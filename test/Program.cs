using System;

#if SELFTEST
if (args is ["--selftest"])
    return SelfTest.Run();
#endif

// GC + exception smoke before the greeting: a mislinked binary can boot and
// print fine yet die on its first garbage collection or unwind - zig's macOS
// link used to fold away the __managedcode range brackets and drop the
// .dotnet_eh_table GC-info section, and nothing in a print-and-exit run ever
// noticed (the jaz SIGABRT, crash-analysis/FINDINGS-root-cause-zig-managedcode.md).
// Force both paths in every CI run of this binary; stay silent on success so
// the "Hello World" output contract holds.
var junk = new object[64];
for (var i = 0; i < 4096; i++)
{
    junk[i % junk.Length] = new byte[512];
    if (i % 1024 == 0)
    {
        try { throw new InvalidOperationException("gc-smoke"); }
        catch (InvalidOperationException) { }
    }
}
GC.Collect();
GC.WaitForPendingFinalizers();
if (junk[63] is null)
    return 1;

// Unboxing-stub smoke: a delegate bound to a boxed struct's override points
// at ILC's unboxing stub, and asking it for its method makes the runtime
// resolve that stub (RhGetCodeTarget, then
// GetTargetOfUnboxingAndInstantiatingStub). With zig's macOS link the stubs
// used to land inside the managed-code range with an empty __unbox range, so
// the runtime looked them up as managed methods and dereferenced a null LSDA
// (SIGSEGV in UnixNativeCodeManager::FindMethodInfo - issue #136).
object boxedProbe = new UnboxProbe(42);
Func<string> probe = boxedProbe.ToString;
if (probe() != "42" || System.Diagnostics.DiagnosticMethodInfo.Create(probe) is { Name: not "ToString" })
    return 1;

Console.WriteLine("Hello World");
return 0;

readonly struct UnboxProbe(int value)
{
    public override string ToString() => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

#if SELFTEST
// Exercises the native interop surfaces beyond Hello World: real ICU
// (non-invariant globalization), zlib via System.IO.Compression, and
// OpenSSL via RSA sign/verify. Compiled only for the selftest publishes
// (AotAnywhereSelfTest=true), which run without InvariantGlobalization so
// the real ICU path is exercised.
static class SelfTest
{
    public static int Run()
    {
        // Real ICU: the Turkish dotted capital only comes from ICU data;
        // invariant globalization maps 'i' to plain 'I' (or refuses to
        // construct the culture outright).
        try
        {
            var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            if ("i".ToUpper(tr) != "İ")
                return Fail("ICU: tr-TR uppercasing produced the invariant mapping");
        }
        catch (Exception e)
        {
            return Fail($"ICU: {e.Message}");
        }

        var payload = System.Text.Encoding.UTF8.GetBytes(
            string.Concat(System.Linq.Enumerable.Repeat("AotAnywhere selftest ", 500)));

        // zlib (the runtime's bundled zlib-ng) via System.IO.Compression.Native.
        using var compressed = new System.IO.MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(
            compressed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(payload);
        }
        compressed.Position = 0;
        using var decompressed = new System.IO.MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(
            compressed, System.IO.Compression.CompressionMode.Decompress))
        {
            gz.CopyTo(decompressed);
        }
        if (!decompressed.ToArray().AsSpan().SequenceEqual(payload))
            return Fail("zlib: GZip roundtrip mismatch");

        // OpenSSL via System.Security.Cryptography.Native.OpenSsl (dynamic
        // libssl/libcrypto on the target system).
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var signature = rsa.SignData(
            payload,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        if (!rsa.VerifyData(
            payload, signature,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1))
            return Fail("OpenSSL: RSA verify failed");

        // GC + funclet smoke: the selftest path returns before the default
        // path's smoke runs, so force a collection and an unwind here too
        // (see the comment above Hello World).
        try { throw new InvalidOperationException("gc-smoke"); }
        catch (InvalidOperationException) { }
        GC.Collect();
        GC.WaitForPendingFinalizers();

        Console.WriteLine("selftest ok");
        return 0;
    }

    static int Fail(string message)
    {
        Console.WriteLine($"selftest FAILED: {message}");
        return 1;
    }
}
#endif

using AotAnywhere.Tasks;

namespace AotAnywhere.MSBuild.Tests;

// MachoUnboxSectionPatcher clears the instruction attributes on ILC's
// __TEXT,__unbox before a zig macOS link, so zig keeps the unboxing stubs in
// their own output section instead of folding them into __text inside the
// managed-code range, where the runtime mistakes a stub for a managed method
// and dereferences its null LSDA (issue #136). These tests run the pure
// surgery against synthetic MH_OBJECT images.
public class MachoUnboxSectionPatcherTests
{
    const uint SAttrPureInstructions = 0x80000000;
    const uint SAttrSomeInstructions = 0x00000400;
    const uint CodeAttrs = SAttrPureInstructions | SAttrSomeInstructions;

    static byte[] BuildObject(params (string Name, uint Flags)[] sections)
    {
        var segCmdSize = 72 + sections.Length * 80;
        var data = new byte[32 + segCmdSize];
        Wr32(data, 0, 0xFEEDFACF);            // MH_MAGIC_64
        Wr32(data, 4, 0x0100000C);            // cputype arm64
        Wr32(data, 12, 0x1);                  // MH_OBJECT
        Wr32(data, 16, 1);                    // ncmds
        Wr32(data, 20, (uint)segCmdSize);     // sizeofcmds
        Wr32(data, 32, 0x19);                 // LC_SEGMENT_64
        Wr32(data, 36, (uint)segCmdSize);
        Wr32(data, 32 + 8 + 56, (uint)sections.Length); // nsects
        for (var i = 0; i < sections.Length; i++)
        {
            var so = 32 + 72 + i * 80;
            var name = System.Text.Encoding.ASCII.GetBytes(sections[i].Name);
            Array.Copy(name, 0, data, so, name.Length);                // sectname
            var seg = System.Text.Encoding.ASCII.GetBytes("__TEXT");
            Array.Copy(seg, 0, data, so + 16, seg.Length);             // segname
            Wr32(data, so + 64, sections[i].Flags);                    // flags
        }
        return data;
    }

    static uint SectionFlags(byte[] data, int index) =>
        (uint)(data[32 + 72 + index * 80 + 64] |
               (data[32 + 72 + index * 80 + 65] << 8) |
               (data[32 + 72 + index * 80 + 66] << 16) |
               (data[32 + 72 + index * 80 + 67] << 24));

    static void Wr32(byte[] d, int o, uint v)
    {
        d[o] = (byte)v;
        d[o + 1] = (byte)(v >> 8);
        d[o + 2] = (byte)(v >> 16);
        d[o + 3] = (byte)(v >> 24);
    }

    [Test]
    public async Task ClearsInstructionAttrsOnUnbox()
    {
        // ILC emits __unbox as S_REGULAR | pure_instructions | some_instructions.
        var data = BuildObject(("__unbox", CodeAttrs));
        var changed = MachoUnboxSectionPatcher.ClearCodeAttrs(data);
        await Assert.That(changed).IsTrue();
        await Assert.That(SectionFlags(data, 0)).IsEqualTo(0u);
    }

    [Test]
    public async Task ClearsEitherInstructionAttrAlone()
    {
        // zig's isCode() treats either bit as code, so each must go on its own.
        var pure = BuildObject(("__unbox", SAttrPureInstructions));
        var some = BuildObject(("__unbox", SAttrSomeInstructions));
        await Assert.That(MachoUnboxSectionPatcher.ClearCodeAttrs(pure)).IsTrue();
        await Assert.That(MachoUnboxSectionPatcher.ClearCodeAttrs(some)).IsTrue();
        await Assert.That(SectionFlags(pure, 0)).IsEqualTo(0u);
        await Assert.That(SectionFlags(some, 0)).IsEqualTo(0u);
    }

    [Test]
    public async Task IdempotentWhenAlreadyClear()
    {
        var data = BuildObject(("__unbox", 0u));
        var changed = MachoUnboxSectionPatcher.ClearCodeAttrs(data);
        await Assert.That(changed).IsFalse();
    }

    [Test]
    public async Task NoOpWhenSectionAbsent()
    {
        var data = BuildObject(("__text", CodeAttrs));
        var changed = MachoUnboxSectionPatcher.ClearCodeAttrs(data);
        await Assert.That(changed).IsFalse();
        await Assert.That(SectionFlags(data, 0)).IsEqualTo(CodeAttrs);
    }

    [Test]
    public async Task LeavesManagedCodeAndTextAlone()
    {
        // __managedcode must stay code: the bookends rely on zig folding it
        // into __text between them.
        var data = BuildObject(("__text", CodeAttrs), ("__managedcode", CodeAttrs), ("__unbox", CodeAttrs));
        var changed = MachoUnboxSectionPatcher.ClearCodeAttrs(data);
        await Assert.That(changed).IsTrue();
        await Assert.That(SectionFlags(data, 0)).IsEqualTo(CodeAttrs);
        await Assert.That(SectionFlags(data, 1)).IsEqualTo(CodeAttrs);
        await Assert.That(SectionFlags(data, 2)).IsEqualTo(0u);
    }

    [Test]
    public async Task PreservesOtherFlagBits()
    {
        // section type (low byte) and unrelated attributes survive
        var data = BuildObject(("__unbox", CodeAttrs | 0x00000100u | 0x1u));
        var changed = MachoUnboxSectionPatcher.ClearCodeAttrs(data);
        await Assert.That(changed).IsTrue();
        await Assert.That(SectionFlags(data, 0)).IsEqualTo(0x00000101u);
    }

    [Test]
    public async Task RejectsNonObjectFiles()
    {
        var data = BuildObject(("__unbox", CodeAttrs));
        Wr32(data, 12, 0x2); // MH_EXECUTE
        await Assert.That(() => MachoUnboxSectionPatcher.ClearCodeAttrs(data))
            .Throws<MachoFormatException>();
    }
}

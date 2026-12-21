namespace AotAnywhere.Tasks;

/// Pure Mach-O surgery for the ILC relocatable object on Apple targets:
/// clears the instruction attributes (S_ATTR_PURE_INSTRUCTIONS,
/// S_ATTR_SOME_INSTRUCTIONS) on the __TEXT,__unbox section header.
///
/// ILC puts its unboxing stubs in __TEXT,__unbox, and the NativeAOT
/// bootstrapper registers the section$start/end$__TEXT$__unbox brackets as the
/// module's unboxing-stub range, disjoint from the managed-code range. zig's
/// Mach-O linker folds every input section carrying an instruction attribute
/// into __TEXT,__text (Atom.zig initOutputSection), so the stubs land inside
/// the bookended managed-code range (see aotanywhere-managedcode-start.s) and
/// the unbox range is empty. The runtime then takes an unboxing stub - which
/// has no unwind info or LSDA - for a managed method: Delegate.Method,
/// DiagnosticMethodInfo.Create or reflection on a delegate to a boxed
/// struct's method reaches RuntimeInstance::GetTargetOfUnboxingAndInstantiatingStub,
/// and UnixNativeCodeManager::FindMethodInfo dereferences the null LSDA
/// (SIGSEGV, issue #136).
///
/// Without the attributes zig keeps the section as its own __TEXT,__unbox
/// output section - still in the r-x __TEXT segment, so the stubs execute as
/// before - and synthesizes accurate brackets for it, exactly as ld64 lays it
/// out. The one thing a non-code output section loses in zig is arm64 branch
/// range-extension thunks, which only matter once a stub is more than 128 MB
/// away from its target method.
public static class MachoUnboxSectionPatcher
{
    public const string SectionName = "__unbox";

    const uint SAttrPureInstructions = 0x80000000;
    const uint SAttrSomeInstructions = 0x00000400;

    /// Clears the instruction attributes on __unbox in a 64-bit little-endian
    /// Mach-O relocatable object, in place in `data`. Returns true when the
    /// buffer was modified; false when the section is absent or already
    /// clear. Throws MachoFormatException when `data` is not the MH_OBJECT
    /// expected.
    public static bool ClearCodeAttrs(byte[] data) =>
        MachoObject.ClearSectionFlags(data, SectionName, SAttrPureInstructions | SAttrSomeInstructions);
}

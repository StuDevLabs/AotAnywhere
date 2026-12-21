namespace AotAnywhere.Tasks;

/// Pure Mach-O surgery for the ILC relocatable object on Apple targets:
/// clears S_ATTR_DEBUG on the __DATA,.dotnet_eh_table section header.
///
/// ILC marks .dotnet_eh_table - the section holding every managed method's
/// unwind-block/GC-info blob, reached at run time through the compact-unwind
/// LSDA table - with S_ATTR_DEBUG. Apple's ld keeps the section anyway, but
/// zig's Mach-O linker kills every atom in a debug-attributed section, so the
/// whole table vanishes from the linked binary and each __unwind_info LSDA
/// entry silently degrades to a bogus pointer at the first __text atom. The
/// first GC root-scan then reads garbage GC info and crashes (SIGBUS in
/// UnixNativeCodeManager::GetCodeOffset). Clearing the attribute makes zig
/// treat the section as the ordinary __DATA payload it really is.
public static class MachoEhTablePatcher
{
    const uint SAttrDebug = 0x02000000;

    /// Clears S_ATTR_DEBUG on `sectionName` in a 64-bit little-endian Mach-O
    /// relocatable object, in place in `data`. Returns true when the buffer
    /// was modified; false when the section is absent or already clear.
    /// Throws MachoFormatException when `data` is not the MH_OBJECT expected.
    public static bool ClearDebugAttr(byte[] data, string sectionName) =>
        MachoObject.ClearSectionFlags(data, sectionName, SAttrDebug);
}

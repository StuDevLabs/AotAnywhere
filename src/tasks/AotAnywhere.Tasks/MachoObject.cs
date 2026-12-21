namespace AotAnywhere.Tasks;

public sealed class MachoFormatException : Exception
{
    public MachoFormatException(string message) : base(message) { }
}

/// Shared plumbing for the in-place Mach-O surgeries - on the ILC relocatable
/// object (MachoEhTablePatcher, MachoExportsDemoter) and on the linked image
/// (MachoEhFrameLsdaFixer): header validation, the load command walk, and
/// little-endian field access.
internal static class MachoObject
{
    const uint MhMagic64 = 0xFEEDFACF;
    const uint MhObject = 0x1;

    public const uint CpuTypeX86_64 = 0x01000007;

    public const uint LcSymtab = 0x2;
    public const uint LcSegment64 = 0x19;

    public delegate void LoadCommandVisitor(uint cmd, int offset, uint cmdsize);

    /// Validates that `data` is a 64-bit little-endian MH_OBJECT (or, with
    /// requireObject false, any 64-bit little-endian Mach-O) and calls `visit`
    /// for each load command with its type, file offset and size. Throws
    /// MachoFormatException on anything else.
    public static void ForEachLoadCommand(byte[] data, LoadCommandVisitor visit, bool requireObject = true)
    {
        if (data.Length < 32)
            throw new MachoFormatException("truncated Mach-O header");

        var magic = Rd32(data, 0);
        if (magic != MhMagic64)
            throw new MachoFormatException($"not a 64-bit little-endian Mach-O (magic 0x{magic:x8})");

        var filetype = Rd32(data, 12);
        if (requireObject && filetype != MhObject)
            throw new MachoFormatException($"not a relocatable object (filetype {filetype})");

        var ncmds = Rd32(data, 16);

        long offset = 32;
        for (uint i = 0; i < ncmds; i++)
        {
            if (offset + 8 > data.Length)
                throw new MachoFormatException("truncated load commands");

            var cmd = Rd32(data, (int)offset);
            var cmdsize = Rd32(data, (int)offset + 4);
            if (cmdsize < 8 || offset + cmdsize > data.Length)
                throw new MachoFormatException("bad load command size");

            visit(cmd, (int)offset, cmdsize);
            offset += cmdsize;
        }
    }

    /// Clears the `mask` bits of the flags word of every section named
    /// `sectionName` in a 64-bit little-endian Mach-O relocatable object, in
    /// place in `data`. Returns true when the buffer was modified; false when
    /// the section is absent or the bits are already clear. Throws
    /// MachoFormatException when `data` is not the MH_OBJECT expected.
    public static bool ClearSectionFlags(byte[] data, string sectionName, uint mask)
    {
        var changed = false;

        ForEachLoadCommand(data, (cmd, offset, cmdsize) =>
        {
            if (cmd != LcSegment64)
                return;

            // segment_command_64: cmd cmdsize segname[16] vmaddr vmsize
            // fileoff filesize maxprot initprot nsects flags; section
            // headers (80 bytes each) follow at +72.
            if (cmdsize < 72)
                throw new MachoFormatException("truncated segment command");

            var nsects = Rd32(data, offset + 8 + 56);
            if (72 + (long)nsects * 80 > cmdsize)
                throw new MachoFormatException("section headers past segment command");

            for (uint s = 0; s < nsects; s++)
            {
                var so = (int)(offset + 72 + (long)s * 80);
                if (!SectionNameEquals(data, so, sectionName))
                    continue;

                // section_64 flags live at +64 (sectname[16] segname[16]
                // addr(8) size(8) offset(4) align(4) reloff(4) nreloc(4)).
                var flagsOffset = so + 64;
                var flags = Rd32(data, flagsOffset);
                if ((flags & mask) != 0)
                {
                    Wr32(data, flagsOffset, flags & ~mask);
                    changed = true;
                }
            }
        });

        return changed;
    }

    static bool SectionNameEquals(byte[] data, int nameOffset, string name)
    {
        if (name.Length > 16)
            return false;
        for (var i = 0; i < 16; i++)
        {
            var expected = i < name.Length ? (byte)name[i] : (byte)0;
            if (data[nameOffset + i] != expected)
                return false;
        }
        return true;
    }

    public static uint Rd32(byte[] d, int o) => (uint)(d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24));

    public static void Wr32(byte[] d, int o, uint v)
    {
        d[o] = (byte)v;
        d[o + 1] = (byte)(v >> 8);
        d[o + 2] = (byte)(v >> 16);
        d[o + 3] = (byte)(v >> 24);
    }
}

using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace QQFO.X86Analysis;

public sealed record Pe32Section(string Name, uint Rva, uint VirtualSize, uint FileOffset, uint FileSize, bool Executable)
{
    internal uint MappedSize => VirtualSize == 0 ? FileSize : VirtualSize;
    internal uint BackedSize => Math.Min(MappedSize, FileSize);
}

public sealed record Pe32Address(uint Rva, uint PreferredVa, uint? FileOffset, string Region);

public sealed class Pe32Image
{
    private readonly uint _headerSize;

    private Pe32Image(PEHeaders headers, byte[] bytes)
    {
        var optional = headers.PEHeader;
        if (headers.CoffHeader.Machine != Machine.I386 || optional?.Magic != PEMagic.PE32)
            throw new InvalidDataException("Expected an I386 PE32 image.");
        if (optional.SizeOfImage <= 0 || optional.SizeOfHeaders <= 0 ||
            optional.SizeOfHeaders > optional.SizeOfImage || optional.SizeOfHeaders > bytes.Length ||
            optional.ImageBase + (uint)optional.SizeOfImage > 1UL << 32)
            throw new InvalidDataException("Invalid PE32 image range.");

        ImageBase = (uint)optional.ImageBase;
        ImageSize = (uint)optional.SizeOfImage;
        EntryPointRva = (uint)optional.AddressOfEntryPoint;
        _headerSize = (uint)optional.SizeOfHeaders;
        var sections = headers.SectionHeaders.Select(header =>
        {
            if (header.VirtualAddress < 0 || header.VirtualSize < 0 ||
                header.PointerToRawData < 0 || header.SizeOfRawData < 0)
                throw new InvalidDataException("Negative PE section field.");
            return new Pe32Section(header.Name, (uint)header.VirtualAddress, (uint)header.VirtualSize,
                (uint)header.PointerToRawData, (uint)header.SizeOfRawData,
                (header.SectionCharacteristics & SectionCharacteristics.MemExecute) != 0);
        }).ToArray();

        ValidateRanges(sections.Select(s => (s.Rva, s.MappedSize)), _headerSize, ImageSize);
        ValidateRanges(sections.Select(s => (s.FileOffset, s.FileSize)), _headerSize, (uint)bytes.Length);
        Sections = Array.AsReadOnly(sections);
        if (EntryPointRva != 0 && ResolveRva(EntryPointRva) is not { FileOffset: not null })
            throw new InvalidDataException("The entry point does not map to file bytes.");
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes));
    }

    public uint ImageBase { get; }
    public uint ImageSize { get; }
    public uint EntryPointRva { get; }
    public string Sha256 { get; }
    public IReadOnlyList<Pe32Section> Sections { get; }

    public static Pe32Image Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var reader = new PEReader(new MemoryStream(bytes, writable: false));
        return new(reader.PEHeaders, bytes);
    }

    public Pe32Address? ResolveRva(uint rva)
    {
        if (rva < _headerSize) return new(rva, ImageBase + rva, rva, "headers");
        foreach (var section in Sections)
        {
            if (rva < section.Rva || rva - section.Rva >= section.MappedSize) continue;
            var offset = rva - section.Rva;
            return new(rva, ImageBase + rva, offset < section.BackedSize ? section.FileOffset + offset : null, section.Name);
        }
        return null;
    }

    public Pe32Address? ResolvePreferredVa(uint va) => va < ImageBase ? null : ResolveRva(va - ImageBase);

    public Pe32Address? ResolveFileOffset(uint offset)
    {
        if (offset < _headerSize) return ResolveRva(offset);
        foreach (var section in Sections)
            if (offset >= section.FileOffset && offset - section.FileOffset < section.BackedSize)
                return ResolveRva(section.Rva + (offset - section.FileOffset));
        return null;
    }

    private static void ValidateRanges(IEnumerable<(uint Start, uint Length)> ranges, uint headerSize, uint limit)
    {
        ulong end = headerSize;
        foreach (var (start, length) in ranges.Where(range => range.Length != 0).OrderBy(range => range.Start))
        {
            if (start < end || (ulong)start + length > limit)
                throw new InvalidDataException("Overlapping or out-of-range PE sections.");
            end = (ulong)start + length;
        }
    }
}

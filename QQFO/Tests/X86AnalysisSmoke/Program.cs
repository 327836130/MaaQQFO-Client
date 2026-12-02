using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Iced.Intel;
using QQFO.X86Analysis;

try
{
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
    switch (args)
    {
        case ["inspect", var path]:
            Console.WriteLine(JsonSerializer.Serialize(Pe32Image.Load(path), json));
            break;
        case ["profile", var path]:
            Console.WriteLine(TargetProfile.Describe(path).ToJson());
            break;
        case ["verify", var path, var profile]:
            Console.WriteLine(JsonSerializer.Serialize(TargetProfile.Load(profile).Verify(path), json));
            break;
        case ["test", var path]:
            VerifyCodec();
            VerifyImage(path);
            break;
        default:
            Console.Error.WriteLine("Usage: inspect|profile|test <PE32 file> or verify <PE32 file> <profile.json>");
            return 2;
    }
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or JsonException or BadImageFormatException or InvalidOperationException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static void VerifyCodec()
{
    const uint address = 0x1000;
    var bytes = Convert.FromHexString("B82A00000083C001C3");
    var instructions = InstructionCodec.Decode(bytes, address);
    Require(instructions.Select(x => x.Offset).SequenceEqual([0, 5, 8]), "Instruction boundaries");
    Require(instructions.Select(x => x.Instruction.Mnemonic).SequenceEqual([Mnemonic.Mov, Mnemonic.Add, Mnemonic.Ret]),
        "Instruction semantics");
    Require(instructions.SelectMany(x => InstructionCodec.Encode(x.Instruction, address + (uint)x.Offset)).SequenceEqual(bytes),
        "Encoder round trip");
    Require(InstructionCodec.Encode(Instruction.Create(Code.Mov_r32_imm32, Register.EAX, 42)).SequenceEqual(bytes[..5]),
        "Encoding a constructed instruction");
    Require(InstructionCodec.Decode([]).Count == 0, "Empty input");
    Reject<InvalidDataException>(() => InstructionCodec.Decode([0x0F]));
    Reject<InvalidDataException>(() => InstructionCodec.Encode(default));
    Reject<ArgumentOutOfRangeException>(() => InstructionCodec.Decode(bytes, uint.MaxValue));
    Console.WriteLine("PASS Iced x86: local buffer decode, offsets, encode, invalid/truncated bytes and range");
}

static void VerifyImage(string path)
{
    var image = Pe32Image.Load(path);
    var entry = image.ResolveRva(image.EntryPointRva) ?? throw new InvalidDataException("Missing entry point.");
    Require(image.Sections.Any(section => section.Name == entry.Region && section.Executable), "Executable entry section");
    Require(entry.FileOffset is uint file && entry == image.ResolveFileOffset(file) &&
        entry == image.ResolvePreferredVa(entry.PreferredVa), "RVA, preferred VA and file offset round trip");
    Require(image.ResolveRva(0) is { FileOffset: 0, Region: "headers" }, "Header mapping");
    Require(image.ResolveRva(image.ImageSize) is null && image.ResolvePreferredVa(image.ImageBase - 1) is null &&
        image.ResolveFileOffset(uint.MaxValue) is null, "Unmapped addresses");

    var profile = TargetProfile.Describe(path);
    var raw = File.ReadAllBytes(path);
    var folder = Directory.CreateTempSubdirectory("qqfo-pe32-");
    try
    {
        var profilePath = Path.Combine(folder.FullName, "fixture.json");
        File.WriteAllText(profilePath, profile.ToJson());
        Require(TargetProfile.Load(profilePath).Verify(path)["entry_point"] == entry, "Profile round trip");
        profile.Symbols.Add("unmapped", image.ImageSize);
        Reject<InvalidDataException>(() => profile.Verify(path));
        profile.Symbols.Remove("unmapped");
        File.WriteAllText(profilePath, "{}");
        Reject<JsonException>(() => TargetProfile.Load(profilePath));

        var copy = Path.Combine(folder.FullName, Path.GetFileName(path));
        File.WriteAllBytes(copy, [.. raw, 0xAA]);
        Require(Pe32Image.Load(copy).ResolveFileOffset((uint)raw.Length) is null, "Unmapped overlay");
        Reject<InvalidDataException>(() => profile.Verify(copy));
        using var reader = new PEReader(new MemoryStream(raw));
        var coff = reader.PEHeaders.CoffHeaderStartOffset;
        var sectionTable = coff + 20 + reader.PEHeaders.CoffHeader.SizeOfOptionalHeader;
        var sectionIndex = image.Sections.ToList().FindIndex(section =>
            section.Name != entry.Region && section.VirtualSize > 1 && section.FileSize > 1);
        Require(sectionIndex > 0, "Non-entry section for mutation");
        var sectionHeader = sectionTable + sectionIndex * 40;
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(sectionHeader + 16), 1);
        File.WriteAllBytes(copy, raw);
        var shortened = Pe32Image.Load(copy);
        Require(shortened.ResolveRva(shortened.Sections[sectionIndex].Rva + 1) is { FileOffset: null },
            "Virtual tail has no backing file offset");
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(sectionHeader + 12), shortened.Sections[0].Rva);
        File.WriteAllBytes(copy, raw);
        Reject<InvalidDataException>(() => Pe32Image.Load(copy));
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(coff), (ushort)Machine.Amd64);
        File.WriteAllBytes(copy, raw);
        Reject<InvalidDataException>(() => Pe32Image.Load(copy));
        File.WriteAllBytes(copy, [0x4D, 0x5A]);
        Reject<BadImageFormatException>(() => Pe32Image.Load(copy));
    }
    finally { folder.Delete(recursive: true); }
    Console.WriteLine($"PASS PE32: {image.Sections.Count} sections, entry RVA=0x{entry.Rva:X}, VA=0x{entry.PreferredVa:X}, " +
        $"file=0x{entry.FileOffset:X}, SHA-256={image.Sha256}. Profile, virtual tail, overlay, malformed image and hash mismatch checked.");
}

static void Require(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

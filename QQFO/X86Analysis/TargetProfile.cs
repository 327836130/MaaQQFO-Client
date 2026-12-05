using System.Text.Json;
using System.Text.Json.Serialization;

namespace QQFO.X86Analysis;

public sealed class TargetProfile
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public required int SchemaVersion { get; init; }
    public required string Module { get; init; }
    public required string Architecture { get; init; }
    public required string Sha256 { get; init; }
    public required Dictionary<string, uint> Symbols { get; init; }

    public static TargetProfile Load(string path) =>
        JsonSerializer.Deserialize<TargetProfile>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException("Missing target profile.");

    public static TargetProfile Describe(string imagePath)
    {
        var image = Pe32Image.Load(imagePath);
        return new()
        {
            SchemaVersion = 1, Module = Path.GetFileName(imagePath), Architecture = "pe32-i386",
            Sha256 = image.Sha256, Symbols = image.EntryPointRva == 0 ? [] : new() { ["entry_point"] = image.EntryPointRva }
        };
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public IReadOnlyDictionary<string, Pe32Address> Verify(string imagePath)
    {
        if (SchemaVersion != 1 || Architecture != "pe32-i386" || Symbols is null ||
            Sha256 is null || Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit) ||
            string.IsNullOrWhiteSpace(Module) || !string.Equals(Module, Path.GetFileName(imagePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid PE32 target profile or module name.");
        var image = Pe32Image.Load(imagePath);
        if (!string.Equals(Sha256, image.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Image SHA-256 does not match the profile.");
        var resolved = new Dictionary<string, Pe32Address>(StringComparer.Ordinal);
        foreach (var (symbol, rva) in Symbols)
        {
            if (string.IsNullOrWhiteSpace(symbol) || image.ResolveRva(rva) is not { } address)
                throw new InvalidDataException($"Unmapped symbol '{symbol}'.");
            resolved.Add(symbol, address);
        }
        return resolved;
    }
}

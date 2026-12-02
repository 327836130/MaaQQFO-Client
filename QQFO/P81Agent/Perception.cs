using System.Text.Json;

namespace QQFO.P81;

internal sealed partial class CharacterReader
{
    internal static readonly string[] PerceptionNames = ["QQFO_CheckMap", "QQFO_CheckPosition", "QQFO_CheckAttribute",
        "QQFO_CheckMoving", "QQFO_CheckActionState", "QQFO_CheckTarget", "QQFO_FindMonster", "QQFO_FindNPC",
        "QQFO_FindPlayer", "QQFO_FindGroundItem", "QQFO_CheckReachable", "QQFO_CheckCommandState",
        "QQFO_CheckDialogue", "QQFO_FindDialogueOption"];

    internal sealed record WorldPoint(int X, int Y);
    private sealed record SceneMap(uint Manager, uint Resource, string Key, string Name, uint Width, uint Height,
        uint CellWidth, uint CellHeight, uint Flags);
    private (long Scene, long Tick, WorldPoint Position)? _movement;

    private uint Word(ulong address) => U32(_memory.Read(address, 4), 0);
    private static int I32(ReadOnlySpan<byte> bytes, int offset) => unchecked((int)U32(bytes, offset));
    private WorldPoint Position(uint role)
    {
        var bytes = _memory.Read(role + 0x23ecul, 8);
        return new(I32(bytes, 0), I32(bytes, 4));
    }

    internal static int Floor(int value, uint divisor) => checked((int)Math.Floor(value / (double)divisor));
    private static double Distance(WorldPoint first, WorldPoint second)
    {
        double dx = (double)first.X - second.X, dy = (double)first.Y - second.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    internal AbilityResult Sense(Character role, long scene, string name, string? parameter)
    {
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(parameter) ? "{}" : parameter);
        var query = document.RootElement;
        if (query.ValueKind == JsonValueKind.Null) query = default;
        if (query.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined)) return new(false, "invalid_parameter");
        return name switch
        {
            "QQFO_CheckMap" => CheckMap(role, query),
            "QQFO_CheckPosition" => CheckPosition(role, query),
            "QQFO_CheckAttribute" => CheckAttribute(role, query),
            "QQFO_CheckMoving" => CheckMoving(role, scene, query),
            "QQFO_CheckActionState" => CheckAction(role, query),
            "QQFO_CheckCommandState" => CheckCommands(role, query),
            "QQFO_CheckReachable" => CheckReachable(role, scene, query),
            "QQFO_CheckDialogue" => CheckDialogue(role, query),
            "QQFO_FindDialogueOption" => FindDialogueOption(role, query),
            _ => CheckEntities(role, scene, name, query)
        };
    }

    private SceneMap ReadMap(Character role)
    {
        var roots = _memory.Read(_base + 0x2c9110, 8);
        var manager = U32(roots, 0) ^ U32(roots, 4);
        if (manager < 0x10000 || Word(manager + 0x170ul) != role.RoleAddress || Word(manager + 0x12cul) != role.SceneGrid)
            throw new IOException("scene_changed");
        var id = _memory.Read(manager + 0x180ul, 0x54);
        var grid = _memory.Read(role.SceneGrid, 28);
        var key = Decode(id.AsSpan(4, 16));
        var name = Decode(id.AsSpan(20, 64));
        var width = U32(grid, 0); var height = U32(grid, 4);
        var cellWidth = U32(grid, 8); var cellHeight = U32(grid, 12); var flags = U32(grid, 24);
        if (U32(id, 0) != role.MapResource || key.Length == 0 || key.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_')) ||
            name.Length == 0 || width is 0 or > 65535 || height is 0 or > 65535 ||
            (ulong)width * height > 0x2000000 || cellWidth == 0 || cellHeight == 0 || flags < 0x10000 ||
            flags + (ulong)width * height > 0x100000000)
            throw new IOException("map_evidence_unavailable");
        if (!_memory.Read(manager + 0x180ul, 0x54).AsSpan().SequenceEqual(id) ||
            !_memory.Read(role.SceneGrid, 28).AsSpan().SequenceEqual(grid)) throw new IOException("scene_changed");
        return new(manager, U32(id, 0), key, name, width, height, cellWidth, cellHeight, flags);
    }

    private AbilityResult CheckMap(Character role, JsonElement query)
    {
        var map = ReadMap(role);
        return Match((Text(query, "map_name") is not { } name || map.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
            (Text(query, "resource_key") is not { } key || map.Key.Equals(key, StringComparison.OrdinalIgnoreCase)),
            new { resource = map.Resource, resourceKey = map.Key, map.Name, ready = true });
    }

    private AbilityResult CheckPosition(Character role, JsonElement query)
    {
        var world = Position(role.RoleAddress);
        var display = new WorldPoint(Floor(world.X, 40), Floor(world.Y, 40));
        var target = Point(query);
        var space = Text(query, "coordinate_space") ?? "world";
        if (space is not ("world" or "display")) return new(false, "invalid_coordinate_space");
        var distance = target is null ? (double?)null : Distance(space == "world" ? world : display, target);
        var tolerance = Number(query, "tolerance") ?? 0;
        if (tolerance < 0) return new(false, "invalid_parameter");
        return Match(distance is null || distance <= tolerance, new { world, display, space, target, distance });
    }

    private static readonly (string Name, int Slot)[] Attributes = [("strength", 1), ("wisdom", 3),
        ("constitution", 5), ("agility", 7), ("dexterity", 9), ("defense_a", 0x0d), ("magic_attack_a", 0x0f),
        ("magic_defense_a", 0x11), ("hit_a", 0x13), ("evasion_a", 0x15), ("attack_speed_a", 0x19),
        ("move_speed_a", 0x1b), ("min_attack_a", 0x1d), ("max_attack_a", 0x1f), ("hp", 0x21), ("max_hp", 0x22),
        ("mp", 0x23), ("max_mp", 0x24), ("mp_regen", 0x25), ("hp_regen", 0x26), ("load", 0x27), ("max_load", 0x28),
        ("level", 0x2a), ("experience", 0x2b), ("level_experience", 0x2c), ("attribute_points", 0x2d), ("spirit", 0x3d),
        ("stamina", 0x3f), ("focus_raw", 0x40), ("reputation", 0x44)];

    private AbilityResult CheckAttribute(Character role, JsonElement query)
    {
        var bytes = _memory.Read(role.RoleAddress + 0x30ul, 0x800);
        var raw = Attributes.ToDictionary(a => a.Name, a => U32(bytes, a.Slot * 4), StringComparer.OrdinalIgnoreCase);
        double? Ratio(string current, string maximum) => raw[maximum] == 0 ? null : 100.0 * raw[current] / raw[maximum];
        var derived = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase)
        { ["hp_percent"] = Ratio("hp", "max_hp"), ["mp_percent"] = Ratio("mp", "max_mp") };
        if (Text(query, "attribute") is not { } key) return new(true, "queried", new { raw, derived });
        double? actual = raw.TryGetValue(key, out var value) ? value : derived.GetValueOrDefault(key);
        if (actual is null) return new(false, "attribute_unavailable", new { attribute = key });
        return Match(Number(query, "value") is not { } requested || Compare(actual.Value, requested, Text(query, "operator") ?? "="),
            new { attribute = key, actual, source = raw.ContainsKey(key) ? "raw" : "derived" });
    }

    private AbilityResult CheckMoving(Character role, long scene, JsonElement query)
    {
        var bytes = _memory.Read(role.RoleAddress + 0x2434ul, 12);
        var path = U32(bytes, 0); var index = I32(bytes, 4);
        var position = Position(role.RoleAddress);
        var now = Environment.TickCount64;
        bool? moved = _movement is { } last && last.Scene == scene && now - last.Tick is >= 50 and <= 2000
            ? last.Position != position : null;
        if (_movement is not { } existing || existing.Scene != scene || now - existing.Tick >= 50)
            _movement = (scene, now, position);
        bool? moving = moved == true ? true : moved == false && index == -1 ? false : null;
        var expected = Field(query, "moving");
        var result = new { hasPath = path != 0, pathIndex = index, pathTimeRaw = U32(bytes, 8), moved, moving, position };
        if (expected.ValueKind == JsonValueKind.Undefined || expected.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(expected.GetString()))
            return new(true, "queried", result);
        bool wanted;
        if (expected.ValueKind is JsonValueKind.True or JsonValueKind.False) wanted = expected.GetBoolean();
        else if (expected.ValueKind != JsonValueKind.String || !bool.TryParse(expected.GetString(), out wanted)) throw new ArgumentException("moving");
        return moving is null ? new(false, "motion_unconfirmed", result) : Match(moving == wanted, result);
    }

    private AbilityResult CheckAction(Character role, JsonElement query)
    {
        var state = Word(role.RoleAddress + 0x3128ul);
        return Match(Number(query, "state") is not { } wanted || wanted == state,
            new { raw = state, meaning = "unknown", inlineRaw = role.RawState,
                entityStatus = Word(role.RoleAddress + 0x241cul), stateGateRaw = Word(role.RoleAddress + 0x2414ul) });
    }

    private static JsonElement Field(JsonElement query, string key) =>
        query.ValueKind == JsonValueKind.Object && query.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value : default;
    private static string? Text(JsonElement query, string key)
    {
        var field = Field(query, key);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        if (field.ValueKind != JsonValueKind.String) throw new ArgumentException(key);
        return string.IsNullOrWhiteSpace(field.GetString()) ? null : field.GetString()!.Trim();
    }
    private static double? Number(JsonElement query, string key)
    {
        var field = Field(query, key);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        if (field.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(field.GetString())) return null;
        if (field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out var value) && double.IsFinite(value)) return value;
        if (field.ValueKind == JsonValueKind.String && double.TryParse(field.GetString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value)) return value;
        throw new ArgumentException(key);
    }
    private static WorldPoint? Point(JsonElement query)
    {
        var x = Number(query, "x"); var y = Number(query, "y");
        if (x is null && y is null) return null;
        if (x is not { } a || y is not { } b || a != Math.Truncate(a) || b != Math.Truncate(b) ||
            a is < int.MinValue or > int.MaxValue || b is < int.MinValue or > int.MaxValue) throw new ArgumentException("position");
        return new((int)a, (int)b);
    }
    private static AbilityResult Match(bool matched, object value) => new(matched, matched ? "matched" : "no_match", value);
    private static bool Compare(double a, double b, string operation) => operation switch
    {
        "=" or "==" => a == b, "!=" => a != b, "<" => a < b, "<=" => a <= b, ">" => a > b, ">=" => a >= b,
        _ => throw new ArgumentException("operator")
    };
}

using System.Text.Json;

namespace QQFO.P81;

internal sealed partial class CharacterReader
{
    private sealed record DialogueState(uint Mode, uint TargetId, string Kind, string TargetStatus, string? TargetName)
    {
        public bool Valid => Kind is "dialogue" or "shop" && TargetStatus == "active";
    }

    private DialogueState ReadDialogue(Character role)
    {
        var address = _base + 0x289e90;
        var header = _memory.Read(address, 8);
        var targetId = U32(header, 0);
        var mode = U32(header, 4);
        var kind = mode switch { 0 => "closed", 1 => "dialogue", 3 => "shop", _ => "unknown" };
        var targetStatus = kind == "closed" ? "inactive" : targetId == 0 ? "missing" : "unverified";
        string? name = null;
        if (kind is "dialogue" or "shop" && targetId != 0)
        {
            var map = ReadMap(role);
            var container = Word(map.Manager + 0xc0ul);
            if (container == 0) throw new IOException("world_container_unavailable");
            var slots = ReadSlots(container + 8ul, 4);
            var matches = DecodeSlots(slots, role.RoleAddress, false).Where(e => e.RuntimeId == targetId).ToArray();
            if (!SameSlots(slots) || Word(map.Manager + 0xc0ul) != container) throw new IOException("entity_container_changed");
            targetStatus = matches.Length switch
            {
                0 => "not_found",
                1 when matches[0] is { Kind: 1, Lifecycle: 1 } => "active",
                1 => "inactive_or_not_npc",
                _ => "ambiguous"
            };
            if (targetStatus == "active") name = matches[0].Name;
        }
        if (!_memory.Read(address, 8).AsSpan().SequenceEqual(header)) throw new IOException("dialogue_changed");
        return new(mode, targetId, kind, targetStatus, name);
    }

    private AbilityResult CheckDialogue(Character role, JsonElement query)
    {
        var state = ReadDialogue(role);
        var kind = Text(query, "kind");
        var target = Number(query, "runtime_id");
        if (kind is not (null or "closed" or "dialogue" or "shop" or "unknown") ||
            target is < 1 or > uint.MaxValue || target is { } id && id != Math.Truncate(id))
            return new(false, "invalid_parameter");
        var status = state.Kind switch
        {
            "closed" => "dialogue_closed",
            "unknown" => "dialogue_mode_unknown",
            _ when !state.Valid => "dialogue_target_unverified",
            "shop" => "dialogue_shop",
            _ => "dialogue_open"
        };
        if (kind is null && target is null) return new(true, status, state);
        var matches = (kind is null || kind == state.Kind) && (target is null || state.Valid && target == state.TargetId) &&
            (kind is not ("dialogue" or "shop") || state.Valid);
        return new(matches, matches ? status : "no_match", state);
    }

    private AbilityResult FindDialogueOption(Character role, JsonElement query)
    {
        var state = ReadDialogue(role);
        if (state.Kind != "dialogue" || !state.Valid)
            return new(false, "dialogue_context_unavailable", state);
        var count = _memory.Read(_base + 0x219504, 1)[0];
        if (count > 4) return new(false, "dialogue_cache_layout_unconfirmed", new { dialogue = state, count });
        var address = _base + 0x219506;
        var bytes = ReadRange(address, count * 0x4e);
        if (_memory.Read(_base + 0x219504, 1)[0] != count || !ReadRange(address, bytes.Length).AsSpan().SequenceEqual(bytes) ||
            ReadDialogue(role) != state) throw new IOException("dialogue_changed");

        var exact = Text(query, "text");
        var keyword = Text(query, "keyword");
        var key = Number(query, "option_key");
        if (key is < 0 or > uint.MaxValue || key is { } value && value != Math.Truncate(value)) return new(false, "invalid_parameter");
        var candidates = Enumerable.Range(0, count).Select(i => new
        {
            text = Decode(bytes.AsSpan(i * 0x4e, 0x40)),
            optionKeyRaw = U32(bytes, i * 0x4e + 0x40)
        }).Where(row => row.text.Length > 0 && (exact is null || row.text.Equals(exact, StringComparison.Ordinal)) &&
            (keyword is null || row.text.Contains(keyword, StringComparison.OrdinalIgnoreCase)) &&
            (key is null || key == row.optionKeyRaw)).ToArray();
        return new(false, "dialogue_cache_unverified", new { dialogue = state, cachedCount = count,
            unverifiedCandidates = candidates, currentOptions = Array.Empty<object>() });
    }
}

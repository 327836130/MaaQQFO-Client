using System.Text.Json;

namespace QQFO.P81;

internal sealed partial class CharacterReader
{
    private sealed record WorldEntity(uint RuntimeId, uint Kind, uint Lifecycle, string Name, uint TemplateKeyRaw,
        WorldPoint Position, bool LocalPlayer, string Source, uint? RetiredTickRaw, string Classification, object? GroundItem);
    private sealed record EntitySlots(ulong HeaderAddress, byte[] Header, uint First, byte[] Data, int Stride);
    private (long Scene, long Tick, uint Container, EntitySlots Active, WorldEntity[] Rows)? _world;

    private byte[] ReadRange(ulong address, int size)
    {
        if (address + (ulong)size > 0x100000000) throw new IOException("range_outside_x86_address_space");
        var result = new byte[size];
        for (var i = 0; i < size; i += 8192)
            _memory.Read(address + (uint)i, Math.Min(size - i, 8192)).CopyTo(result, i);
        return result;
    }

    private EntitySlots ReadSlots(ulong address, int stride)
    {
        var header = _memory.Read(address, 12);
        var start = U32(header, 0); var end = U32(header, 4); var limit = U32(header, 8);
        if (start > end || end > limit || (start == 0 && limit != 0) || start % 4 != 0 ||
            (end - start) % stride != 0 || (limit - start) % stride != 0 || (end - start) / stride > 8192)
            throw new IOException("entity_container_bounds_invalid");
        return new(address, header, start, ReadRange(start, (int)(end - start)), stride);
    }

    private bool SameSlots(EntitySlots slots) => _memory.Read(slots.HeaderAddress, 12).AsSpan().SequenceEqual(slots.Header) &&
        ReadRange(slots.First, slots.Data.Length).AsSpan().SequenceEqual(slots.Data);

    private WorldEntity[] DecodeSlots(EntitySlots slots, uint local, bool retired)
    {
        List<WorldEntity> rows = [];
        for (var index = 0; index < slots.Data.Length; index += slots.Stride)
        {
            var address = U32(slots.Data, index);
            if (address == 0) continue;
            var data = _memory.Read(address + 0x2274ul, 0x1ac);
            var runtime = U32(data, 0);
            if (runtime == 0) continue;
            var kind = U32(data, 0x30);
            var lifecycle = U32(data, 0x1a8);
            var name = kind <= 3 ? Decode(data.AsSpan(0x10, 32)) : "";
            var point = new WorldPoint(I32(data, 0x178), I32(data, 0x17c));
            var key = Word(address + 0x20ul);
            var vtable = Word(address);
            var classification = kind switch
            {
                0 => address == local ? "local_role" : "character_family",
                1 => "npc_family",
                2 when vtable == _base + 0x1c3cbc && name == "粉粉兔" => "verified_monster_template",
                2 => "creature_unconfirmed",
                3 => "ground_item",
                _ => "unknown"
            };
            object? item = null;
            if (kind == 3 && vtable == _base + 0x1c3ce8)
            {
                var raw = _memory.Read(address + 0x24d8ul, 0x38);
                key = U32(raw, 4);
                item = new { quantityRaw = U32(raw, 0), ownerModeRaw = U32(raw, 8), ownerTimerRaw = I32(raw, 12),
                    ownerTextRaw = Decode(raw.AsSpan(0x18, 32)) };
            }
            if (Word(address + 0x2274ul) != runtime || Word(address + 0x241cul) != lifecycle)
                throw new IOException("entity_changed");
            rows.Add(new(runtime, kind, lifecycle, name, key, point, address == local, retired ? "retired" : "active",
                retired ? U32(slots.Data, index + 4) : null, classification, item));
        }
        return rows.ToArray();
    }

    private AbilityResult CheckEntities(Character role, long scene, string name, JsonElement query)
    {
        var map = ReadMap(role);
        var local = Position(role.RoleAddress);
        var container = Word(map.Manager + 0xc0ul);
        if (container == 0) throw new IOException("world_container_unavailable");
        var now = Environment.TickCount64;
        var target = name == "QQFO_CheckTarget" ? Word(role.RoleAddress + 0x27c8ul) : 0;
        if (name == "QQFO_CheckTarget" && target == 0) return new(false, "no_target");
        WorldEntity[] rows;
        if (name != "QQFO_CheckTarget" && _world is { } cached && cached.Scene == scene && cached.Container == container &&
            now - cached.Tick <= 40 && SameSlots(cached.Active)) rows = cached.Rows;
        else
        {
            var active = ReadSlots(container + 8ul, 4);
            var retired = name == "QQFO_CheckTarget" ? ReadSlots(container + 0x18ul, 8) : null;
            rows = DecodeSlots(active, role.RoleAddress, false);
            if (retired is not null) rows = [.. rows, .. DecodeSlots(retired, role.RoleAddress, true)];
            if (!SameSlots(active) || (retired is not null && !SameSlots(retired)) || Word(map.Manager + 0xc0ul) != container)
                throw new IOException("entity_container_changed");
            if (retired is null) _world = (scene, now, container, active, rows);
        }
        if (name == "QQFO_CheckTarget")
        {
            if (Word(role.RoleAddress + 0x27c8ul) != target) return new(false, "target_changed");
            var matches = rows.Where(row => row.RuntimeId == target && row.Source == "active" && row.Lifecycle != 2).ToArray();
            if (matches.Length > 1) return new(false, "target_ambiguous", new { target });
            if (matches.Length == 1) return new(true, "target_found", new { target = matches[0], distance = Distance(local, matches[0].Position), valid = true });
            return new(false, rows.Any(row => row.RuntimeId == target && (row.Source == "retired" || row.Lifecycle == 2)) ? "target_retired" : "target_not_found", new { target, valid = false });
        }

        var filter = Text(query, "name");
        var template = Number(query, "template_id"); var runtime = Number(query, "runtime_id");
        var radius = Number(query, "radius"); var minimum = Number(query, "min_count") ?? 1;
        if (radius < 0 || minimum is < 0 or > 8192 || minimum != Math.Truncate(minimum)) throw new ArgumentException("range");
        var family = name switch { "QQFO_FindMonster" => 2u, "QQFO_FindNPC" => 1u, "QQFO_FindPlayer" => 0u, "QQFO_FindGroundItem" => 3u, _ => uint.MaxValue };
        var entities = rows.Where(row => row.Kind == family && row.Lifecycle == 1 && !row.LocalPlayer &&
            (family != 3 || row.GroundItem is not null) &&
            (filter is null || row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) &&
            (template is null || row.TemplateKeyRaw == template) && (runtime is null || row.RuntimeId == runtime))
            .Select(row => new { entity = row, distance = Distance(local, row.Position) }).Where(row => radius is null || row.distance <= radius)
            .OrderBy(row => row.distance).ToArray();
        var confirmed = family == 2 ? entities.Where(row => row.entity.Classification == "verified_monster_template").ToArray() : entities;
        return new(confirmed.Length >= minimum, confirmed.Length >= minimum ? "matched" : entities.Length != 0 && family == 2 ?
            "creature_identity_unconfirmed" : "no_match", new { count = confirmed.Length, entities = confirmed.Take(256),
                unconfirmedCreatures = family == 2 ? entities.Where(row => row.entity.Classification != "verified_monster_template").Take(256) : null });
    }
}

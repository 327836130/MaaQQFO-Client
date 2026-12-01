using System.Text.Json;

namespace QQFO.P81;

internal sealed partial class CharacterReader
{
    private sealed record CommandRecord(uint Type, uint HandledCount, uint CreatedRaw, uint LastHandledRaw, uint[] ParametersRaw);

    private AbilityResult CheckCommands(Character role, JsonElement query)
    {
        var address = Word(role.RoleAddress + 0x27c0ul);
        if (address == 0) return new(false, "command_container_unavailable");
        var header = _memory.Read(address, 0x30);
        var count = U32(header, 0x2c);
        if (count > 4096) return new(false, "command_container_bounds_invalid");
        var filter = Number(query, "command_type");
        if (filter is < 0 or > uint.MaxValue || filter is { } type && type != Math.Truncate(type)) throw new ArgumentException("command_type");
        var blocks = new List<(uint Address, byte[] Bytes)>();
        var complete = count == 0 || CaptureCommands(header, count, blocks);
        if (count != 0 && blocks.Count == 0) return new(false, "command_layout_unconfirmed", new { count });
        if (Word(role.RoleAddress + 0x27c0ul) != address || !_memory.Read(address, 0x30).AsSpan().SequenceEqual(header) ||
            blocks.Any(block => !ReadRange(block.Address, block.Bytes.Length).AsSpan().SequenceEqual(block.Bytes)))
            return new(false, "command_queue_changed");
        List<CommandRecord> commands = [];
        foreach (var block in blocks)
            for (var index = 0; index < block.Bytes.Length; index += 32)
            {
                var data = block.Bytes.AsSpan(index, 32);
                commands.Add(new(U32(data, 0), U32(data, 4), U32(data, 8), U32(data, 12),
                    [U32(data, 16), U32(data, 20), U32(data, 24), U32(data, 28)]));
            }
        var first = commands.FirstOrDefault();
        var result = new { count, currentType = first?.Type, first, complete, commands = commands.Take(128) };
        if (filter is null) return new(true, count == 0 ? "queue_empty" : complete ? "queried" : "partial_queue", result);
        if (commands.Any(item => item.Type == filter)) return new(true, "matched", result);
        return new(false, complete ? (count == 0 ? "queue_empty" : "no_match") : "command_layout_unconfirmed", result);
    }

    private bool CaptureCommands(byte[] header, uint count, List<(uint Address, byte[] Bytes)> blocks)
    {
        var headStart = U32(header, 4); var headEnd = U32(header, 8); var head = U32(header, 12); var headNode = U32(header, 16);
        var tailStart = U32(header, 20); var tailEnd = U32(header, 24); var tail = U32(header, 28); var tailNode = U32(header, 32);
        if (headStart < 0x10000 || head < headStart || headEnd <= head || headEnd - head < 32 || (headEnd - head) % 32 != 0)
            return false;
        var first = Math.Min(count, (headEnd - head) / 32);
        blocks.Add((head, ReadRange(head, checked((int)first * 32))));
        if (first == count) return tailStart == headStart && tailEnd == headEnd && tail == head + count * 32 || tail == tailStart && tailNode > headNode;
        var blockSize = headEnd - headStart;
        if (blockSize is < 32 or > 8192 || blockSize % 32 != 0 || tailEnd < tailStart || tailEnd - tailStart != blockSize ||
            tail < tailStart || tail > tailEnd || (tail - tailStart) % 32 != 0 || headNode < 0x10000 ||
            tailNode <= headNode || (tailNode - headNode) % 4 != 0 || (tailNode - headNode) / 4 > 4096 ||
            Word(headNode) != headStart || Word(tailNode) != tailStart)
            return false;
        var middle = (tailNode - headNode) / 4 - 1;
        if (first + (ulong)middle * (blockSize / 32) + (tail - tailStart) / 32 != count) return false;
        var nodeTable = ReadRange(headNode, checked((int)(middle + 2) * 4));
        var extra = new List<(uint, byte[])>();
        for (int index = 1; index <= middle; index++)
        {
            var slot = U32(nodeTable, index * 4);
            if (slot < 0x10000) return false;
            extra.Add((slot, ReadRange(slot, (int)blockSize)));
        }
        if (tail != tailStart) extra.Add((tailStart, ReadRange(tailStart, (int)(tail - tailStart))));
        if (!ReadRange(headNode, nodeTable.Length).AsSpan().SequenceEqual(nodeTable)) return false;
        blocks.AddRange(extra);
        return true;
    }
}

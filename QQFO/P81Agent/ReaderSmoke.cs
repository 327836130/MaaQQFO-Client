using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace QQFO.P81;

internal static class ReaderSmoke
{
    internal static void Run()
    {
        nint memory = 0;
        for (var start = 0x20000000; start < 0x60000000 && memory == 0; start += 0x10000000)
            memory = VirtualAlloc(start, 0x300000, 0x3000, 4);
        if (memory == 0) throw new InvalidOperationException("could not allocate owned x86-address fixture");
        try
        {
            using var process = Process.GetCurrentProcess();
            using var reader = new CharacterReader(ReadOnlyMemory.Open(process.Id, process.StartTime.ToFileTimeUtc(), true), (ulong)memory);
            uint Pointer(int offset) => checked((uint)(memory.ToInt64() + offset));
            void Write(int offset, uint value) => Marshal.WriteInt32(memory + offset, unchecked((int)value));
            void Name(int offset, string text)
            {
                var bytes = Encoding.GetEncoding(936).GetBytes(text + '\0');
                Marshal.Copy(bytes, 0, memory + offset, bytes.Length);
            }
            const int manager = 0x1000, role = 0x4000, grid = 0x9000, flags = 0xa000, container = 0xb000, slots = 0xc000;
            Write(0x2c9110, 1); Write(0x2c9114, Pointer(manager) ^ 1);
            Write(manager + 0xc0, Pointer(container)); Write(manager + 0x12c, Pointer(grid));
            Write(manager + 0x170, Pointer(role)); Write(manager + 0x180, 0x12340004);
            Name(manager + 0x184, "fixture_map"); Name(manager + 0x194, "测试地图");
            Write(grid, 4); Write(grid + 4, 4); Write(grid + 8, 40); Write(grid + 12, 40); Write(grid + 24, Pointer(flags));
            Write(role, Pointer(0x1c4220)); Write(role + 0x2274, 1); Name(role + 0x2284, "测试人物");
            Write(role + 0xd8, 60); Write(role + 0x23ec, 20); Write(role + 0x23f0, 60);
            Write(role + 0x30 + 4 * 0x21, 75); Write(role + 0x30 + 4 * 0x22, 100);
            Write(role + 0x2438, uint.MaxValue); Write(role + 0x3128, 6); Write(role + 0x27c8, 12);
            Write(container + 8, Pointer(slots)); Write(container + 12, Pointer(slots + 16)); Write(container + 16, Pointer(slots + 16));

            void Entity(int index, uint id, string name, uint kind, int vtable, uint key)
            {
                var offset = 0x10000 + 0x4000 * index;
                Write(slots + index * 4, Pointer(offset)); Write(offset, Pointer(vtable));
                Write(offset + 0x20, key); Write(offset + 0x2274, id); Name(offset + 0x2284, name);
                Write(offset + 0x22a4, kind); Write(offset + 0x23ec, 60); Write(offset + 0x23f0, 60); Write(offset + 0x241c, 1);
                if (kind == 3) Write(offset + 0x24dc, key);
            }
            Entity(0, 11, "粉粉兔", 2, 0x1c3cbc, 101);
            Entity(1, 12, "测试 NPC", 1, 0x1c3c58, 102);
            Entity(2, 13, "测试玩家", 0, 0x1c4220, 103);
            Entity(3, 14, "兔毛", 3, 0x1c3ce8, 4101);
            Write(0x289e90, 12); Write(0x289e94, 1);
            Write(0x219504, 1); Name(0x219506, "测试任务"); Write(0x219546, 229);

            const int queue = 0xe000, head = 0xe100, tail = 0xe200, nodes = 0xe300;
            Write(role + 0x27c0, Pointer(queue));
            Write(queue + 4, Pointer(head)); Write(queue + 8, Pointer(head + 32)); Write(queue + 12, Pointer(head));
            Write(queue + 16, Pointer(nodes)); Write(queue + 20, Pointer(tail)); Write(queue + 24, Pointer(tail + 32));
            Write(queue + 28, Pointer(tail + 32)); Write(queue + 32, Pointer(nodes + 4)); Write(queue + 44, 2);
            Write(nodes, Pointer(head)); Write(nodes + 4, Pointer(tail)); Write(head, 12); Write(tail, 14);

            var identity = new ClientIdentity(process.Id, process.StartTime.ToFileTimeUtc(), 0, "fixture", null, true);
            var character = reader.Sample(identity);
            if (character.Status != "readable") throw new InvalidOperationException(character.Status);
            var cases = new (string Ability, string Json, string Expected)[]
            {
                ("CheckMap", "{\"resource_key\":\"fixture_map\"}", "matched"),
                ("CheckMap", "{\"resource_key\":\"wrong\"}", "no_match"),
                ("CheckPosition", "{\"coordinate_space\":\"display\",\"x\":0,\"y\":1}", "matched"),
                ("CheckAttribute", "{\"attribute\":\"hp_percent\",\"operator\":\">=\",\"value\":75}", "matched"),
                ("CheckMoving", "{}", "queried"),
                ("CheckActionState", "{\"state\":6}", "matched"),
                ("CheckTarget", "{}", "target_found"),
                ("FindMonster", "{\"name\":\"粉粉兔\"}", "matched"),
                ("FindNPC", "{\"radius\":5}", "no_match"),
                ("FindNPC", "{\"radius\":40}", "matched"),
                ("FindPlayer", "{}", "matched"),
                ("FindGroundItem", "{\"template_id\":4101}", "matched"),
                ("CheckReachable", "{\"x\":100,\"y\":100}", "grid_reachable"),
                ("CheckCommandState", "{\"command_type\":14}", "matched"),
                ("CheckDialogue", "{\"kind\":\"dialogue\",\"runtime_id\":12}", "dialogue_open"),
                ("CheckDialogue", "{\"runtime_id\":13}", "no_match"),
                ("FindDialogueOption", "{\"text\":\"测试任务\",\"option_key\":229}", "dialogue_cache_unverified")
            };
            foreach (var (ability, query, expected) in cases)
            {
                var actual = reader.Sense(character, 1, $"QQFO_{ability}", query);
                if (actual.Status != expected) throw new InvalidOperationException($"{ability}: {actual.Status}, expected {expected}");
                if (ability == "FindDialogueOption")
                {
                    var data = System.Text.Json.JsonSerializer.SerializeToElement(actual.Data, Adapter.Json);
                    if (actual.Success || data.GetProperty("currentOptions").GetArrayLength() != 0 ||
                        data.GetProperty("unverifiedCandidates").GetArrayLength() != 1)
                        throw new InvalidOperationException("Unverified cache candidate accepted as an option");
                }
            }
            foreach (var (ability, query, _) in cases.DistinctBy(item => item.Ability))
                CoreSmoke.Measure($"reader_fixture_{ability}", () => reader.Sense(character, 1, $"QQFO_{ability}", query));
            Write(0x289e94, 0);
            var closed = reader.Sense(character, 1, "QQFO_CheckDialogue", "{\"kind\":\"dialogue\"}");
            var stale = reader.Sense(character, 1, "QQFO_FindDialogueOption", "{}");
            if (closed.Success || stale.Status != "dialogue_context_unavailable")
                throw new InvalidOperationException("A residual target or cache was accepted after closing");
            Write(0x289e94, 3);
            if (reader.Sense(character, 1, "QQFO_CheckDialogue", "{}").Status != "dialogue_shop")
                throw new InvalidOperationException("Shop mode was not recognized");
            Write(0x289e94, 9);
            if (reader.Sense(character, 1, "QQFO_CheckDialogue", "{}").Status != "dialogue_mode_unknown")
                throw new InvalidOperationException("Unknown mode was not preserved");
            Console.WriteLine("PASS: perception and dialogue readers against owned Memory.dll fixture");
        }
        finally { VirtualFree(memory, 0, 0x8000); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint VirtualAlloc(nint address, nuint size, uint allocationType, uint protection);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualFree(nint address, nuint size, uint freeType);
}

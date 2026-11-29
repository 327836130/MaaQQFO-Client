#include "GameStateReader.hpp"
#include "WindowsMemorySource.hpp"
#include "C1RuntimeLayout.hpp"
#include <tlhelp32.h>
#include <cerrno>
#include <cassert>
#include <cstring>
#include <fstream>
#include <iostream>
#include <map>
#include <string>

using namespace qqfo::state;
using namespace std::chrono_literals;

class CapturedMemory final : public MemorySource {
public:
    Session active{21, 100, 1};
    std::map<std::uint32_t, unsigned char> bytes;
    std::optional<std::uint32_t> move_map_after_position;
    std::uint32_t remove_member_after = 0;
    std::uint32_t registry_end_field = 0;
    std::uint32_t position_address = 0;
    unsigned positions_read = 0;

    bool current(Session session) const noexcept override { return active == session; }
    bool read(Session session, std::uint32_t address, void* buffer, std::size_t size) noexcept override {
        if (!current(session))
            return false;
        auto result = static_cast<unsigned char*>(buffer);
        for (std::size_t i = 0; i < size; ++i) {
            const auto found = bytes.find(address + static_cast<std::uint32_t>(i));
            if (found == bytes.end())
                return false;
            result[i] = found->second;
        }
        if (address == position_address) {
            ++positions_read;
            if (move_map_after_position)
                bytes.at(*move_map_after_position) ^= 1;
        }
        if (address == remove_member_after) {
            bytes.at(registry_end_field) -= 4;
            remove_member_after = 0;
        }
        return true;
    }

    template <typename T>
    void put(std::uint32_t address, const T& value) {
        unsigned char raw[sizeof(T)]{};
        std::memcpy(raw, &value, sizeof(T));
        for (std::size_t i = 0; i < sizeof(T); ++i)
            bytes[address + static_cast<std::uint32_t>(i)] = raw[i];
    }
};

static void synthetic() {
    constexpr C1Module module{0x400000, 0x700000};
    constexpr std::uint32_t manager = 0x2000000;
    constexpr std::uint32_t role = 0x3000000;
    CapturedMemory first;
    first.position_address = role + 0x23ec;
    first.put(0x6c9110, std::array<std::uint32_t, 2>{0x1ffffff, manager ^ 0x1ffffff});
    std::array<std::uint32_t, 22> links{};
    links[0] = 0x5000000;
    links[17] = role;
    links[21] = 37;
    first.put(manager + 0x12c, links);
    const std::array<std::uint32_t, 7> grid{200, 100, 32, 32, 6400, 3200, 0x6000000};
    first.put(links[0], grid);
    first.put(role, module.base + 0x1c4220);
    first.put(role + 0x23ec, WorldPosition{-8087, 1572});
    constexpr std::uint32_t registry = 0x7100000, slots = 0x7200000, member = 0x7300000;
    first.put(module.base + 0x20f700, registry);
    first.put(registry + 8, std::array<std::uint32_t, 2>{slots, slots + 8});
    first.put(slots, std::array<std::uint32_t, 2>{role, member});
    first.put(role + 0x2274, std::uint32_t{42});
    first.put(role + 0x241c, std::uint32_t{1});
    first.put(member, module.base + 0x1c3c58);
    first.put(member + 0x2284, "\xc8\xdd\xb4\xf3\xc5\xd6\xd7\xd3");
    first.put(member + 0x2274, std::uint32_t{70});
    first.put(member + 0x241c, std::uint32_t{2});
    CapturedMemory second = first;
    second.active.pid = 22;
    second.put(role + 0x23ec, WorldPosition{90, 100});
    second.put(member + 0x2274, std::uint32_t{71});

    GameStateReader reader(first, first.active, module, 10s);
    GameStateReader other(second, second.active, module, 10s);
    const auto initial = reader.sample();
    assert(initial.status == ReadStatus::Ready && initial.player->x == -8087 && initial.map_resource == 37u);
    assert(other.sample().player->x == 90);
    assert(reader.sample().sequence == initial.sequence && first.positions_read == 1);
    const auto members = reader.sample_registry();
    assert(members.status == ReadStatus::Ready && members.session == first.active && members.members.size() == 2);
    assert(members.members[0].local_role && members.members[0].queryable());
    assert(!members.members[1].local_role && !members.members[1].queryable() && members.members[1].query_key == 70);
    assert(!members.members[1].entity);
    const auto other_members = other.sample_registry();
    assert(other_members.status == ReadStatus::Ready && other_members.session == second.active);
    assert(other_members.members[1].query_key == 71);
    first.put(member + 0x241c, std::uint32_t{1});
    first.put(member + 0x23ec, WorldPosition{7813, 1547});
    const auto named = reader.sample_registry();
    assert(named.members[1].entity->kind == KnownEntity::RongDaPangZi &&
           named.members[1].entity->position_candidate->x == 7813);
    first.put(member + 0x2284, 'X');
    assert(!reader.sample_registry().members[1].entity);
    first.remove_member_after = member + 0x241c;
    first.registry_end_field = registry + 12;
    const auto changed = reader.sample_registry();
    assert(changed.status == ReadStatus::RegistryChanged && changed.members.empty() && !changed.map_resource);
    assert(reader.sample_registry().members.size() == 1);
    first.put(registry + 12, slots + 4 * 4097u);
    const auto oversized = reader.sample_registry();
    assert(oversized.status == ReadStatus::ReadFailed && oversized.members.empty());
    first.put(manager + 0x180, std::uint32_t{38});
    assert(reader.sample().map_resource == 38u && first.positions_read == 2);
    reader.invalidate();
    first.move_map_after_position = manager + 0x12c;
    const auto unstable = reader.sample();
    assert(unstable.status == ReadStatus::SceneChanged && !unstable.player);
    first.move_map_after_position.reset();
    first.put(manager + 0x12c, links[0]);
    assert(reader.sample().status == ReadStatus::Ready);
    first.put(role, std::uint32_t{0});
    assert(reader.sample().status == ReadStatus::RoleLayoutMismatch);
    first.bytes.erase(role);
    assert(reader.sample().status == ReadStatus::ReadFailed);
    first.active.process_creation++;
    const auto expired = reader.sample();
    assert(expired.status == ReadStatus::SessionUnavailable && !expired.map_resource);
    assert(reader.sample_registry().status == ReadStatus::SessionUnavailable);
    std::cout << "OFFLINE_PASS: C1 coordinates, cache, Q membership changes, bounds and session isolation\n";
}

static void replay_entities(const wchar_t* path) {
    std::ifstream input(path);
    assert(input);
    const std::array<KnownEntity, 3> expected{KnownEntity::RongDaPangZi, KnownEntity::PinkRabbit, KnownEntity::RabbitFur};
    for (const auto kind : expected) {
        CapturedMemory capture;
        std::uint32_t rva = 0, count = 0;
        WorldPosition point{};
        assert(input >> rva >> point.x >> point.y >> count);
        for (std::uint32_t block = 0; block < count; ++block) {
            std::uint32_t offset = 0;
            std::string bytes;
            assert(input >> offset >> bytes);
            assert(bytes.size() % 2 == 0);
            for (std::size_t i = 0; i < bytes.size(); i += 2)
                capture.bytes[offset + static_cast<std::uint32_t>(i / 2)] =
                    static_cast<unsigned char>(std::stoul(bytes.substr(i, 2), nullptr, 16));
        }
        const auto read = [&](std::uint32_t offset, void* buffer, std::size_t size) {
            return capture.read(capture.active, offset, buffer, size);
        };
        const auto result = observe_known_entity(rva, read);
        assert(result && result->kind == kind && result->position_candidate);
        assert(result->position_candidate->x == point.x && result->position_candidate->y == point.y);
        capture.bytes.erase(0x23ec);
        const auto incomplete = observe_known_entity(rva, read);
        assert(incomplete && incomplete->kind == kind && !incomplete->position_candidate);
        if (kind == KnownEntity::RabbitFur) {
            capture.put(0x24dc, std::uint32_t{4102});
            assert(!observe_known_entity(rva, read));
        }
    }
    std::cout << "OFFLINE_PASS: recorded C1/C2 NPC, rabbit and dropped-item signatures and candidate coordinates\n";
}

static void replay(const wchar_t* path) {
    std::ifstream input(path);
    CapturedMemory capture;
    C1Module module{};
    std::int32_t x = 0, y = 0;
    std::uint32_t map = 0;
    assert(input >> module.base >> module.size >> x >> y >> map);
    std::uint32_t address = 0;
    std::string raw;
    while (input >> address >> raw) {
        assert(raw.size() % 2 == 0);
        for (std::size_t i = 0; i < raw.size(); i += 2)
            capture.bytes[address + static_cast<std::uint32_t>(i / 2)] =
                static_cast<unsigned char>(std::stoul(raw.substr(i, 2), nullptr, 16));
    }
    GameStateReader reader(capture, capture.active, module, 0ms);
    const auto sample = reader.sample();
    assert(sample.status == ReadStatus::Ready && sample.player->x == x && sample.player->y == y && sample.map_resource == map);
    const auto registry = reader.sample_registry();
    assert(registry.status == ReadStatus::Ready && registry.map_resource == map && registry.members.size() == 3);
    constexpr std::array<std::uint32_t, 3> keys{0x15231286, 0x6480, 0x649a};
    for (std::size_t i = 0; i < keys.size(); ++i) {
        const auto& member = registry.members[i];
        assert(member.slot == i && member.local_role == (i == 0) && member.query_filter == 1 && member.query_key == keys[i]);
    }
    std::cout << "OFFLINE_PASS: archived C1 player (" << x << ", " << y << "), map resource " << map
              << ", three Q members and query keys\n";
}

static Session process_session(HANDLE process, DWORD pid) {
    FILETIME created{}, exited{}, kernel{}, user{};
    assert(GetProcessTimes(process, &created, &exited, &kernel, &user));
    return {pid, WindowsMemorySource::creation_value(created), 1};
}

static void windows_source() {
    const auto session = process_session(GetCurrentProcess(), GetCurrentProcessId());
    WindowsMemorySource source(session);
    assert(source.current(session));
    auto different = session;
    ++different.generation;
    assert(!source.current(different));
    different = session;
    ++different.process_creation;
    assert(!WindowsMemorySource(different).current(different));

    SYSTEM_INFO info{};
    GetSystemInfo(&info);
    const auto page = info.dwPageSize;
    std::uint32_t address = 0x20000000;
    void* allocation = nullptr;
    for (; !allocation && address < 0x30000000; address += info.dwAllocationGranularity) {
        const auto expected = reinterpret_cast<void*>(static_cast<std::uintptr_t>(address));
        allocation = VirtualAlloc(expected, page * 2u, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
        if (allocation)
            break;
    }
    assert(allocation);
    const std::uint32_t marker = 0x1234abcd;
    std::memcpy(allocation, &marker, sizeof(marker));
    const auto inaccessible = static_cast<unsigned char*>(allocation) + page;
    DWORD protection = 0;
    assert(VirtualProtect(inaccessible, page, PAGE_NOACCESS, &protection));
    std::uint32_t observed = 0;
    assert(source.read(session, address, &observed, sizeof(observed)) && observed == marker);
    assert(!source.read(session, address + page - 2, &observed, sizeof(observed)));
    assert(!source.read(session, 0xfffffffeu, &observed, sizeof(observed)));
    assert(VirtualFree(allocation, 0, MEM_RELEASE));

    wchar_t executable[MAX_PATH]{};
    const auto length = GetModuleFileNameW(nullptr, executable, MAX_PATH);
    assert(length && length < MAX_PATH);
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    assert(CreateProcessW(executable, nullptr, nullptr, nullptr, FALSE, CREATE_SUSPENDED | CREATE_NO_WINDOW,
                          nullptr, nullptr, &startup, &child));
    const auto child_session = process_session(child.hProcess, child.dwProcessId);
    WindowsMemorySource child_source(child_session);
    assert(child_source.current(child_session));
    assert(TerminateProcess(child.hProcess, 0));
    assert(WaitForSingleObject(child.hProcess, 3000) == WAIT_OBJECT_0);
    CloseHandle(child.hThread);
    CloseHandle(child.hProcess);
    assert(!child_source.current(child_session));
    assert(!child_source.read(child_session, address, &observed, sizeof(observed)));
    std::cout << "OFFLINE_PASS: Windows exact memory reads, session mismatch, unreadable range and owned process exit\n";
}

static void layout_smoke() {
    CapturedMemory memory;
    constexpr C1Module module{0x500000, c1_image_size};
    memory.put(module.base + c1_lookup_rva, c1_lookup);
    memory.put(module.base + c1_call_rva, c1_call);
    assert(qualify_c1_layout(memory, memory.active, module) == LayoutStatus::Matched);
    memory.put(module.base + c1_call_rva, std::uint8_t{0});
    assert(qualify_c1_layout(memory, memory.active, module) == LayoutStatus::Mismatch);
    memory.bytes.erase(module.base + c1_lookup_rva);
    assert(qualify_c1_layout(memory, memory.active, module) == LayoutStatus::Unreadable);
    auto expired = memory.active;
    ++expired.generation;
    assert(qualify_c1_layout(memory, expired, module) == LayoutStatus::SessionUnavailable);
    std::cout << "OFFLINE_PASS: archived runtime signatures distinguish mismatch, unreadable and stale session\n";
}

static int qualify_client(DWORD pid) {
    const auto metadata = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!metadata) {
        std::cerr << "SESSION_UNAVAILABLE metadata_error=" << GetLastError() << '\n';
        return 3;
    }
    wchar_t path[32768]{};
    DWORD length = static_cast<DWORD>(std::size(path));
    FILETIME created{}, exited{}, kernel{}, user{};
    const bool identified = QueryFullProcessImageNameW(metadata, 0, path, &length) &&
        GetProcessTimes(metadata, &created, &exited, &kernel, &user);
    const auto metadata_error = identified ? ERROR_SUCCESS : GetLastError();
    CloseHandle(metadata);
    const auto filename = wcsrchr(path, L'\\');
    if (!identified || !filename || _wcsicmp(filename + 1, L"qqfo.exe") != 0) {
        std::cerr << "SESSION_UNAVAILABLE metadata_error=" << metadata_error << '\n';
        return 3;
    }
    const Session session{pid, WindowsMemorySource::creation_value(created), 1};
    WindowsMemorySource source(session);
    if (!source.current(session)) {
        std::cerr << "SESSION_UNAVAILABLE read_open_error=" << source.open_error() << '\n';
        return 3;
    }

    const HANDLE modules = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE32, pid);
    if (modules == INVALID_HANDLE_VALUE) {
        std::cerr << "UNREADABLE module_error=" << GetLastError() << '\n';
        return 4;
    }
    MODULEENTRY32W entry{};
    entry.dwSize = sizeof(entry);
    bool found = Module32FirstW(modules, &entry) != FALSE;
    while (found && _wcsicmp(entry.szExePath, path) != 0)
        found = Module32NextW(modules, &entry) != FALSE;
    CloseHandle(modules);
    const auto base = reinterpret_cast<std::uintptr_t>(entry.modBaseAddr);
    if (!found || base > (std::numeric_limits<std::uint32_t>::max)()) {
        std::cerr << "UNREADABLE module_identity\n";
        return 4;
    }
    const auto status = qualify_c1_layout(source, session, {static_cast<std::uint32_t>(base), entry.modBaseSize});
    switch (status) {
    case LayoutStatus::Matched: std::cout << "C1_RUNTIME_LAYOUT_MATCHED\n"; return 0;
    case LayoutStatus::SessionUnavailable: std::cerr << "SESSION_UNAVAILABLE\n"; return 3;
    case LayoutStatus::Unreadable: std::cerr << "UNREADABLE runtime signatures\n"; return 4;
    case LayoutStatus::Mismatch: std::cerr << "MISMATCH runtime signatures or image size\n"; return 5;
    }
    return 5;
}

int wmain(int argc, wchar_t** argv) {
    if (argc == 3 && std::wstring(argv[1]) == L"--qualify-client") {
        wchar_t* end = nullptr;
        errno = 0;
        const auto pid = wcstoul(argv[2], &end, 10);
        if (errno || *end || !pid || argv[2][0] < L'0' || argv[2][0] > L'9')
            return 2;
        return qualify_client(pid);
    }
    synthetic();
    windows_source();
    layout_smoke();
    if (argc == 2)
        replay(argv[1]);
    if (argc == 3 && std::wstring(argv[1]) == L"--entity-replay") {
        replay_entities(argv[2]);
        return 0;
    }
    return argc <= 2 ? 0 : 2;
}

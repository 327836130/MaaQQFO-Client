#include "../GameState/GameStateReader.hpp"
#include <windows.h>
#include <charconv>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <iostream>
#include <stdexcept>
#include <string>
#include <string_view>

namespace {

// Narrow ABI subset of MaaFramework 5.14.3 MaaDef.h and MaaAgentServerAPI.h.
struct MaaContext;
struct MaaImageBuffer;
struct MaaStringBuffer;
struct MaaRect { std::int32_t x, y, width, height; };
using Recognition = std::uint8_t(__stdcall*)(MaaContext*, std::int64_t, const char*, const char*,
    const char*, const MaaImageBuffer*, const MaaRect*, void*, MaaRect*, MaaStringBuffer*);
using WriteDetail = std::uint8_t(*)(MaaStringBuffer*, const char*);

template <typename Function>
Function symbol(HMODULE module, const char* name) {
    const auto address = GetProcAddress(module, name);
    if (!address)
        throw std::runtime_error(std::string("Missing MaaFramework export: ") + name);
    static_assert(sizeof(Function) == sizeof(address));
    Function function{};
    std::memcpy(&function, &address, sizeof(function));
    return function;
}

struct RecognitionContext {
    qqfo::state::Snapshot snapshot;
    std::optional<qqfo::state::RegistrySnapshot> registry;
    WriteDetail write_detail;
};

std::optional<qqfo::state::KnownEntity> entity_kind(std::string_view recognition) {
    using qqfo::state::KnownEntity;
    if (recognition == "QQFO.NearbyNPC") return KnownEntity::RongDaPangZi;
    if (recognition == "QQFO.NearbyMonster") return KnownEntity::PinkRabbit;
    if (recognition == "QQFO.NearbyItem") return KnownEntity::RabbitFur;
    return std::nullopt;
}

const qqfo::state::RegistryMember* nearby(const RecognitionContext& context, qqfo::state::KnownEntity kind,
                                         std::string_view parameter) {
    const auto& registry = context.registry;
    const auto& state = context.snapshot;
    if (!registry || registry->status != qqfo::state::ReadStatus::Ready ||
        !(registry->session == state.session) || registry->map_resource != state.map_resource || parameter.empty())
        return nullptr;
    std::uint32_t radius = 0;
    const auto end = parameter.data() + parameter.size();
    const auto conversion = std::from_chars(parameter.data(), end, radius);
    if (conversion.ec != std::errc{} || conversion.ptr != end || !radius)
        return nullptr;
    const qqfo::state::RegistryMember* best = nullptr;
    double distance_limit = radius;
    for (const auto& member : registry->members) {
        if (!member.queryable() || !member.entity || member.entity->kind != kind || !member.entity->position_candidate)
            continue;
        const auto point = *member.entity->position_candidate;
        const auto distance = std::hypot(static_cast<double>(point.x) - state.player->x,
                                         static_cast<double>(point.y) - state.player->y);
        if (distance <= distance_limit && (!best || distance < distance_limit)) {
            best = &member;
            distance_limit = distance;
        }
    }
    return best;
}

std::uint8_t __stdcall recognize(MaaContext*, std::int64_t, const char*, const char* name,
    const char* parameter, const MaaImageBuffer*, const MaaRect*, void* argument, MaaRect* box,
    MaaStringBuffer* detail) noexcept {
    if (!name || !box || !detail || !argument)
        return 0;
    try {
        const auto& context = *static_cast<const RecognitionContext*>(argument);
        const auto& state = context.snapshot;
        if (state.status != qqfo::state::ReadStatus::Ready || !state.map_resource || !state.player)
            return 0;
        const std::string_view recognition(name), expected(parameter ? parameter : "");
        const auto map = std::to_string(*state.map_resource);
        const auto point = "[" + std::to_string(state.player->x) + "," + std::to_string(state.player->y) + "]";
        if ((recognition == "QQFO.IsInMap" && expected != map) ||
            (recognition == "QQFO.AtPosition" && expected != point))
            return 0;
        auto json = "{\"map_resource\":" + map + ",\"world_position\":" + point +
            ",\"session_generation\":" + std::to_string(state.session.generation);
        if (const auto kind = entity_kind(recognition)) {
            const auto match = nearby(context, *kind, expected);
            if (!match)
                return 0;
            const auto target = *match->entity->position_candidate;
            json += ",\"target_query_key\":" + std::to_string(match->query_key) +
                ",\"target_position_candidate\":[" + std::to_string(target.x) + "," + std::to_string(target.y) + "]";
        }
        json += "}";
        *box = {0, 0, 1, 1}; // Boolean recognition only. World coordinates remain in the detail.
        return context.write_detail(detail, json.c_str());
    } catch (...) {
        return 0;
    }
}

qqfo::state::Snapshot fixture(std::wstring_view name) {
    using namespace qqfo::state;
    const auto now = std::chrono::steady_clock::now();
    if (name == L"c1")
        return {{1, 1, 11}, 1, now, ReadStatus::Ready, WorldPosition{8087, 1572}, 37u};
    if (name == L"other-map")
        return {{2, 1, 22}, 1, now, ReadStatus::Ready, WorldPosition{90, 100}, 49u};
    if (name == L"unavailable")
        return {{3, 1, 33}, 1, now, ReadStatus::SessionUnavailable, std::nullopt, std::nullopt};
    throw std::runtime_error("Unknown offline fixture");
}

std::optional<qqfo::state::RegistrySnapshot> registry_fixture(const qqfo::state::Snapshot& state) {
    using namespace qqfo::state;
    if (state.status != ReadStatus::Ready)
        return std::nullopt;
    RegistrySnapshot registry{state.session, 2, state.sampled_at, ReadStatus::Ready, state.map_resource, {}};
    if (state.session.generation == 11) {
        registry.members.push_back({2, 0x1c3c58u, 0x649a, 1, false,
            EntityObservation{KnownEntity::RongDaPangZi, WorldPosition{7813, 1547}}});
    } else {
        registry.members.push_back({1, 0x1c3cbcu, 1001, 1, false,
            EntityObservation{KnownEntity::PinkRabbit, WorldPosition{95, 100}}});
        registry.members.push_back({2, 0x1c3ce8u, 1002, 1, false,
            EntityObservation{KnownEntity::RabbitFur, WorldPosition{90, 110}}});
    }
    return registry;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    if (argc != 5 || std::wstring_view(argv[1]) != L"--offline-fixture")
        return 2;
    try {
        const std::wstring_view identifier(argv[4]);
        if (identifier.empty() ||
            identifier.find_first_not_of(L"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_") != identifier.npos)
            return 2;
        std::string endpoint;
        for (const auto character : identifier)
            endpoint.push_back(static_cast<char>(character));
        const auto runtime = std::filesystem::absolute(argv[2]);
        const auto flags = LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS;
        const auto framework = LoadLibraryExW((runtime / L"MaaFramework.dll").c_str(), nullptr, flags);
        const auto server = LoadLibraryExW((runtime / L"MaaAgentServer.dll").c_str(), nullptr, flags);
        if (!framework || !server)
            throw std::runtime_error("Cannot load pinned MaaFramework runtime");
        const auto version = symbol<const char*(*)()>(framework, "MaaVersion")();
        if (!version || (std::string_view(version) != "v5.14.3" && std::string_view(version) != "5.14.3"))
            throw std::runtime_error("Expected MaaFramework 5.14.3");

        const auto state = fixture(argv[3]);
        RecognitionContext context{state, registry_fixture(state), symbol<WriteDetail>(framework, "MaaStringBufferSet")};
        const auto add = symbol<std::uint8_t(*)(const char*, Recognition, void*)>(server, "MaaAgentServerRegisterCustomRecognition");
        const auto start = symbol<std::uint8_t(*)(const char*)>(server, "MaaAgentServerStartUp");
        const auto stop = symbol<void(*)()>(server, "MaaAgentServerShutDown");
        for (const auto name : {"QQFO.PlayerPosition", "QQFO.IsInMap", "QQFO.AtPosition",
                                "QQFO.NearbyNPC", "QQFO.NearbyMonster", "QQFO.NearbyItem"})
            if (!add(name, recognize, &context))
                throw std::runtime_error(std::string("Recognition registration failed: ") + name);
        if (!start(endpoint.c_str()))
            throw std::runtime_error("Maa Agent startup failed");
        std::cout << "READY" << std::endl;
        std::cin.get();
        stop();
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 3;
    }
}

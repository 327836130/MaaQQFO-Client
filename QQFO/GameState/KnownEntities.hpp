#pragma once

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>

namespace qqfo::state {

enum class KnownEntity { RongDaPangZi, PinkRabbit, RabbitFur };
struct WorldPosition { std::int32_t x, y; };
struct EntityObservation {
    KnownEntity kind;
    std::optional<WorldPosition> position_candidate;
};

// These rules are limited to named entities evidenced by the C1 and C2 captures.
template <typename Read>
std::optional<EntityObservation> observe_known_entity(std::uint32_t vtable_rva, Read read) {
    const auto matches_name = [&](const auto& name) {
        std::array<char, sizeof(name)> bytes{};
        return read(0x2284, bytes.data(), bytes.size()) && std::equal(bytes.begin(), bytes.end(), name);
    };
    KnownEntity entity;
    switch (vtable_rva) {
    case 0x1c3c58:
        if (!matches_name("\xc8\xdd\xb4\xf3\xc5\xd6\xd7\xd3"))
            return std::nullopt;
        entity = KnownEntity::RongDaPangZi;
        break;
    case 0x1c3cbc:
        if (!matches_name("\xb7\xdb\xb7\xdb\xcd\xc3"))
            return std::nullopt;
        entity = KnownEntity::PinkRabbit;
        break;
    case 0x1c3ce8: {
        std::uint32_t category = 0, catalog = 0;
        if (!matches_name("\xcd\xc3\xc3\xab") ||
            !read(0x22a4, &category, sizeof(category)) || category != 3 ||
            !read(0x24dc, &catalog, sizeof(catalog)) || catalog != 4101)
            return std::nullopt;
        entity = KnownEntity::RabbitFur;
        break;
    }
    default:
        return std::nullopt;
    }

    WorldPosition point{};
    if (!read(0x23ec, &point, sizeof(point)))
        return EntityObservation{entity, std::nullopt};
    return EntityObservation{entity, point};
}

} // namespace qqfo::state

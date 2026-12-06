#pragma once

#include "GameStateReader.hpp"

namespace qqfo::state {

enum class LayoutStatus { Matched, SessionUnavailable, Unreadable, Mismatch };

// The two instruction spans come from the hash-verified C1 lookup capture.
// The call-site span starts after the absolute operand, so its bytes are relocation-independent.
inline constexpr std::uint32_t c1_image_size = 7335936;
inline constexpr std::uint32_t c1_lookup_rva = 0x1e747;
inline constexpr std::array<unsigned char, 48> c1_lookup{
    0x56, 0x8b, 0x74, 0x24, 0x08, 0x85, 0xf6, 0x74, 0x26, 0x8b, 0x41, 0x08,
    0x8b, 0x51, 0x0c, 0x3b, 0xc2, 0x74, 0x1c, 0x8b, 0x08, 0x39, 0xb1, 0x74,
    0x22, 0x00, 0x00, 0x75, 0x09, 0x83, 0xb9, 0x1c, 0x24, 0x00, 0x00, 0x02,
    0x75, 0x05, 0x83, 0xc0, 0x04, 0xeb, 0xe4, 0x8b, 0x00, 0xeb, 0x02, 0x33
};
inline constexpr std::uint32_t c1_call_rva = 0x58dce;
inline constexpr std::array<unsigned char, 11> c1_call{
    0xe8, 0x74, 0x59, 0xfc, 0xff, 0x8b, 0x8e, 0x70, 0x01, 0x00, 0x00
};

inline LayoutStatus qualify_c1_layout(MemorySource& source, Session session, C1Module module) noexcept {
    if (!source.current(session))
        return LayoutStatus::SessionUnavailable;
    if (module.size != c1_image_size || module.base < 0x10000 ||
        static_cast<std::uint64_t>(module.base) + module.size > (std::uint64_t{1} << 32))
        return LayoutStatus::Mismatch;

    std::array<unsigned char, c1_lookup.size()> lookup{};
    std::array<unsigned char, c1_call.size()> call{};
    const bool readable = source.read(session, module.base + c1_lookup_rva, lookup.data(), lookup.size()) &&
        source.read(session, module.base + c1_call_rva, call.data(), call.size());
    if (!source.current(session))
        return LayoutStatus::SessionUnavailable;
    if (!readable)
        return LayoutStatus::Unreadable;
    return lookup == c1_lookup && call == c1_call ? LayoutStatus::Matched : LayoutStatus::Mismatch;
}

} // namespace qqfo::state

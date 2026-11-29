#pragma once

#include "GameStateReader.hpp"
#include <windows.h>

namespace qqfo::state {

// The caller qualifies the module layout separately before constructing a reader.
class WindowsMemorySource final : public MemorySource {
public:
    explicit WindowsMemorySource(Session session) noexcept : session_(session) {
        if (!session.pid || !session.process_creation) {
            open_error_ = ERROR_INVALID_PARAMETER;
            return;
        }
        process_ = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ | SYNCHRONIZE,
                               FALSE, session.pid);
        if (!process_) {
            open_error_ = GetLastError();
            return;
        }
        FILETIME created{}, exited{}, kernel{}, user{};
        if (!GetProcessTimes(process_, &created, &exited, &kernel, &user)) {
            open_error_ = GetLastError();
        } else if (creation_value(created) != session.process_creation) {
            open_error_ = ERROR_INVALID_PARAMETER;
        }
        if (open_error_ != ERROR_SUCCESS) {
            CloseHandle(process_);
            process_ = nullptr;
        }
    }

    WindowsMemorySource(const WindowsMemorySource&) = delete;
    WindowsMemorySource& operator=(const WindowsMemorySource&) = delete;
    ~WindowsMemorySource() override {
        if (process_)
            CloseHandle(process_);
    }

    static std::uint64_t creation_value(FILETIME created) noexcept {
        return (static_cast<std::uint64_t>(created.dwHighDateTime) << 32) | created.dwLowDateTime;
    }

    DWORD open_error() const noexcept { return open_error_; }

    bool current(Session session) const noexcept override {
        return process_ && session_ == session && WaitForSingleObject(process_, 0) == WAIT_TIMEOUT;
    }

    bool read(Session session, std::uint32_t address, void* buffer, std::size_t size) noexcept override {
        constexpr auto address_limit = std::uint64_t{1} << 32;
        if (!buffer || !size || address < 0x10000 || size > address_limit - address || !current(session))
            return false;
        SIZE_T transferred = 0;
        const auto pointer = reinterpret_cast<const void*>(static_cast<std::uintptr_t>(address));
        return ReadProcessMemory(process_, pointer, buffer, size, &transferred) &&
            transferred == size && current(session);
    }

private:
    Session session_;
    HANDLE process_ = nullptr;
    DWORD open_error_ = ERROR_SUCCESS;
};

} // namespace qqfo::state

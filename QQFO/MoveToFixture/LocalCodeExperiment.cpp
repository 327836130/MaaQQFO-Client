
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>
#include <cstring>

int run_local_code_experiment()
{
    static_assert(sizeof(void*) == 4, "Requires x86");

    // mov eax, 42
    // ret
    const unsigned char code[] = {
        0xB8, 0x2A, 0x00, 0x00, 0x00,
        0xC3
    };

    void* memory = VirtualAlloc(
        nullptr,
        sizeof(code),
        MEM_COMMIT | MEM_RESERVE,
        PAGE_READWRITE
    );

    if (!memory)
        return 1;

    std::memcpy(memory, code, sizeof(code));

    DWORD oldProtect = 0;

    if (!VirtualProtect(
            memory,
            sizeof(code),
            PAGE_EXECUTE_READ,
            &oldProtect))
    {
        VirtualFree(memory, 0, MEM_RELEASE);
        return 2;
    }

    if (!FlushInstructionCache(
            GetCurrentProcess(),
            memory,
            sizeof(code)))
    {
        VirtualFree(memory, 0, MEM_RELEASE);
        return 3;
    }

    using TestFunction = int (__cdecl*)();

    auto function =
        reinterpret_cast<TestFunction>(memory);

    DWORD threadBefore = GetCurrentThreadId();

    int result = function();

    DWORD threadAfter = GetCurrentThreadId();

    bool released =
        VirtualFree(memory, 0, MEM_RELEASE) != FALSE;

    bool passed =
        result == 42 &&
        threadBefore == threadAfter &&
        released;

    std::printf(
        "%s result=%d "
        "thread_before=%lu "
        "thread_after=%lu "
        "released=%d\n",
        passed ? "PASS" : "FAIL",
        result,
        threadBefore,
        threadAfter,
        static_cast<int>(released)
    );

    return passed ? 0 : 4;
}

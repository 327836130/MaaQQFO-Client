#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>

namespace {
volatile DWORD callee_thread;
volatile unsigned call_count;

__declspec(noinline) int __cdecl add_cdecl(int left, int right) {
    callee_thread = GetCurrentThreadId();
    ++call_count;
    return left + right;
}

__declspec(noinline) int __stdcall add_stdcall(int left, int right) {
    callee_thread = GetCurrentThreadId();
    ++call_count;
    return left + right;
}

struct Observation {
    unsigned before, on_return, after_cleanup, got_ebx, got_esi, got_edi;
    int result;
};

bool check(const char* convention, Observation value, unsigned argument_bytes, DWORD caller_thread) {
    const bool balanced = value.before - value.on_return == argument_bytes && value.before == value.after_cleanup;
    const bool preserved = value.got_ebx == 0x13579BDF && value.got_esi == 0x2468ACE0 && value.got_edi == 0x11223344;
    std::printf("%s convention=%s result=%d esp_before=%08X esp_return=%08X esp_after=%08X "
        "ebx=%08X esi=%08X edi=%08X caller_thread=%lu callee_thread=%lu call_count=%u\n",
        balanced && preserved && value.result == 42 && caller_thread == callee_thread ? "PASS" : "FAIL",
        convention, value.result, value.before, value.on_return, value.after_cleanup,
        value.got_ebx, value.got_esi, value.got_edi, caller_thread, callee_thread, call_count);
    return balanced && preserved && value.result == 42 && caller_thread == callee_thread;
}
}

int run_abi_experiment() {
    static_assert(sizeof(void*) == 4, "The ABI experiment requires x86");
    const auto caller = GetCurrentThreadId();
    Observation observation{};
    __asm {
        mov observation.before, esp
        mov ebx, 13579BDFh
        mov esi, 2468ACE0h
        mov edi, 11223344h
        push 23
        push 19
        call add_cdecl
        mov observation.on_return, esp
        add esp, 8
        mov observation.after_cleanup, esp
        mov observation.result, eax
        mov observation.got_ebx, ebx
        mov observation.got_esi, esi
        mov observation.got_edi, edi
    }
    const bool cdecl_ok = check("cdecl", observation, 8, caller) && call_count == 1;
    __asm {
        mov observation.before, esp
        mov ebx, 13579BDFh
        mov esi, 2468ACE0h
        mov edi, 11223344h
        push 23
        push 19
        call add_stdcall
        mov observation.on_return, esp
        mov observation.after_cleanup, esp
        mov observation.result, eax
        mov observation.got_ebx, ebx
        mov observation.got_esi, esi
        mov observation.got_edi, edi
    }
    const bool stdcall_ok = check("stdcall", observation, 0, caller) && call_count == 2;
    return cdecl_ok && stdcall_ok ? 0 : 1;
}

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cwchar>

namespace {
constexpr int target_x = 101, target_y = 102, manual = 103, from_maa = 104, pause = 105, cancel = 106, snapshot_id = 107, rate_id = 108;
constexpr int min_world = 0, max_world = 1000;
struct Role {
    int x = 80, y = 90, goal_x = 80, goal_y = 90;
    unsigned ticks = 0, requests = 0, completed = 0;
    int speed = 4, rate = 60;
    bool moving = false, paused = false;
    const wchar_t* source = L"idle";
};
Role role;
struct Request { int x, y; const wchar_t* source; };
Request pending{};
const wchar_t* request_state = L"IDLE";
DWORD execution_thread = 0;

bool submit(Role& r, int x, int y, const wchar_t* source) {
    if (r.moving || x < min_world || x > max_world || y < min_world || y > max_world) return false;
    r.goal_x = x;
    r.goal_y = y;
    r.source = source;
    ++r.requests;
    r.moving = r.x != x || r.y != y;
    if (!r.moving) ++r.completed;
    return true;
}

void advance(Role& r) {
    ++r.ticks;
    if (!r.moving || r.paused) return;
    r.x += std::clamp(r.goal_x - r.x, -r.speed, r.speed);
    r.y += std::clamp(r.goal_y - r.y, -r.speed, r.speed);
    if (r.x == r.goal_x && r.y == r.goal_y) {
        r.moving = false;
        ++r.completed;
    }
}

void publish(HWND window) {
    wchar_t text[256];
    swprintf_s(text, L"%d %d %d %d %u %u %u %d %d %d %ls %ls %lu", role.x, role.y, role.goal_x, role.goal_y,
        role.ticks, role.requests, role.completed, role.moving ? 1 : 0, role.paused ? 1 : 0, role.rate, role.source,
        request_state, execution_thread);
    SetDlgItemTextW(window, snapshot_id, text);
    InvalidateRect(window, nullptr, FALSE);
}

HWND control(HWND window, const wchar_t* type, const wchar_t* title, DWORD flags, int x, int y, int w, int h, int id) {
    return CreateWindowW(type, title, WS_CHILD | WS_VISIBLE | flags, x, y, w, h, window,
        reinterpret_cast<HMENU>(static_cast<INT_PTR>(id)), GetModuleHandleW(nullptr), nullptr);
}

LRESULT CALLBACK window_proc(HWND window, UINT message, WPARAM wparam, LPARAM lparam) {
    switch (message) {
    case WM_CREATE:
        control(window, L"EDIT", L"480", WS_BORDER | ES_NUMBER, 16, 14, 62, 25, target_x);
        control(window, L"EDIT", L"300", WS_BORDER | ES_NUMBER, 88, 14, 62, 25, target_y);
        control(window, L"BUTTON", L"Manual move", 0, 160, 14, 100, 25, manual);
        control(window, L"BUTTON", L"MAA move", 0, 266, 14, 92, 25, from_maa);
        control(window, L"BUTTON", L"Pause", BS_AUTOCHECKBOX, 366, 14, 65, 25, pause);
        control(window, L"BUTTON", L"Stop", 0, 433, 14, 60, 25, cancel);
        control(window, L"EDIT", L"60", WS_BORDER | ES_NUMBER, 500, 14, 45, 25, rate_id);
        control(window, L"STATIC", L"MoveToFixture", 0, 16, 45, 540, 24, snapshot_id);
        SetTimer(window, 1, 1000u / static_cast<unsigned>(role.rate), nullptr);
        publish(window);
        return 0;
    case WM_COMMAND: {
        const int id = LOWORD(wparam);
        if (id == manual || id == from_maa) {
            if (HIWORD(wparam) != BN_CLICKED || reinterpret_cast<HWND>(lparam) != GetDlgItem(window, id)) return 0;
            BOOL x_valid = FALSE, y_valid = FALSE;
            const auto x = GetDlgItemInt(window, target_x, &x_valid, FALSE);
            const auto y = GetDlgItemInt(window, target_y, &y_valid, FALSE);
            if (x_valid && y_valid && x <= max_world && y <= max_world && !role.moving && !pending.source) {
                pending = {static_cast<int>(x), static_cast<int>(y), id == manual ? L"manual" : L"maa"};
                request_state = L"PENDING";
                publish(window);
                return 1;
            }
            return 0;
        }
        if (id == cancel && HIWORD(wparam) == BN_CLICKED && reinterpret_cast<HWND>(lparam) == GetDlgItem(window, id)) {
            role.moving = false;
            pending = {};
            request_state = L"IDLE";
            role.source = L"stopped";
        }
        if (id == pause) role.paused = IsDlgButtonChecked(window, pause) == BST_CHECKED;
        if (id == rate_id && HIWORD(wparam) == EN_KILLFOCUS) {
            BOOL valid = FALSE;
            const auto rate = GetDlgItemInt(window, rate_id, &valid, FALSE);
            if (valid && rate >= 10 && rate <= 120) {
                role.rate = static_cast<int>(rate);
                SetTimer(window, 1, 1000u / rate, nullptr);
            }
        }
        publish(window);
        return 0;
    }
    case WM_TIMER:
        if (pending.source) {
            request_state = L"EXECUTING";
            execution_thread = GetCurrentThreadId();
            publish(window);
            submit(role, pending.x, pending.y, pending.source);
            pending = {};
            request_state = L"RETURNED";
        }
        advance(role);
        publish(window);
        return 0;
    case WM_PAINT: {
        PAINTSTRUCT paint{};
        const auto dc = BeginPaint(window, &paint);
        RECT chart{16, 95, 551, 420};
        FillRect(dc, &chart, reinterpret_cast<HBRUSH>(COLOR_WINDOW + 1));
        Rectangle(dc, chart.left, chart.top, chart.right, chart.bottom);
        auto marker = [&](int x, int y, COLORREF color) {
            const int px = 25 + x * 515 / max_world, py = 105 + y * 302 / max_world;
            const auto brush = CreateSolidBrush(color);
            const auto previous = SelectObject(dc, brush);
            Ellipse(dc, px - 5, py - 5, px + 5, py + 5);
            SelectObject(dc, previous);
            DeleteObject(brush);
        };
        marker(role.goal_x, role.goal_y, RGB(212, 80, 55));
        marker(role.x, role.y, RGB(38, 100, 184));
        constexpr wchar_t legend[] = L"Fixture role | blue: position | red: target | X/Y, goal, ticks, requests, completions, moving, paused, Hz, source";
        TextOutW(dc, 16, 73, legend, static_cast<int>(_countof(legend) - 1));
        EndPaint(window, &paint);
        return 0;
    }
    case WM_DESTROY: KillTimer(window, 1); PostQuitMessage(0); return 0;
    default: return DefWindowProcW(window, message, wparam, lparam);
    }
}
}

int run_abi_experiment();
int run_local_code_experiment();

int wmain(int argc, wchar_t** argv) {
    static_assert(sizeof(void*) == 4, "This fixture must be built as x86");
    if (argc == 2 && wcscmp(argv[1], L"--abi-test") == 0) return run_abi_experiment();
    if (argc == 2 &&
    wcscmp(argv[1], L"--local-code-test") == 0)
        {
    return run_local_code_experiment();
        }
    if (argc == 2 && wcscmp(argv[1], L"--self-test") == 0) {
        Role r;
        if (!submit(r, 100, 98, L"self-test") || r.x != 80 || submit(r, 999, 999, L"busy")) return 1;
        advance(r);
        if (r.x != 84 || r.y != 94 || !r.moving) return 2;
        while (r.moving) advance(r);
        if (r.x != 100 || r.y != 98 || r.requests != 1 || r.completed != 1 || submit(r, -1, 0, L"invalid")) return 3;
        std::printf("PASS x86: final=(%d,%d); ticks=%u; requests=%u; completed=%u; Role=%zu bytes\n",
            r.x, r.y, r.ticks, r.requests, r.completed, sizeof(Role));
        return 0;
    }
    const auto instance = GetModuleHandleW(nullptr);
    WNDCLASSW klass{};
    klass.hInstance = instance;
    klass.lpfnWndProc = window_proc;
    klass.lpszClassName = L"MaaQQFO.MoveToFixture.v1";
    klass.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512));
    klass.hbrBackground = reinterpret_cast<HBRUSH>(COLOR_BTNFACE + 1);
    if (!RegisterClassW(&klass)) return 4;
    const auto window = CreateWindowW(klass.lpszClassName, L"MaaQQFO MoveToFixture x86", WS_OVERLAPPEDWINDOW,
        CW_USEDEFAULT, CW_USEDEFAULT, 580, 485, nullptr, nullptr, instance, nullptr);
    if (!window) return 5;
    ShowWindow(window, SW_SHOW);
    MSG msg{};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    return 0;
}

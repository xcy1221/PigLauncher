#include "bootstrap.h"
#include <commctrl.h>
#include <mutex>
#include <thread>
#include <condition_variable>

namespace {
struct Cancelled {};
struct Setup {
    fs::path data;
    std::optional<fs::path> installed;
    std::wstring status, error;
    uint64_t current{}, total{};
    bool paused{}, cancel{}, done{};
    std::mutex state;
    std::condition_variable resume;
    HFONT title{};

    void run() noexcept {
        try {
            installed = install_private(data, [&](const std::wstring& step, uint64_t bytes, uint64_t full) {
                std::unique_lock lock(state);
                status = step;
                current = bytes;
                total = full;
                resume.wait(lock, [&] { return !paused || cancel; });
                if (cancel) throw Cancelled{};
            }, true);
        } catch (const Cancelled&) {
        } catch (const BootstrapError& e) {
            error = e.message;
        } catch (...) {
            error = L"无法完成运行库部署。请检查文件权限和可用空间。";
        }
        std::lock_guard lock(state);
        done = true;
    }
};

INT_PTR CALLBACK handle(HWND window, UINT msg, WPARAM wp, LPARAM lp) {
    auto setup = reinterpret_cast<Setup*>(GetWindowLongPtrW(window, DWLP_USER));
    if (msg == WM_INITDIALOG) {
        setup = reinterpret_cast<Setup*>(lp);
        SetWindowLongPtrW(window, DWLP_USER, lp);
        LOGFONTW font{};
        GetObjectW(reinterpret_cast<HFONT>(SendMessageW(window, WM_GETFONT, 0, 0)), sizeof(font), &font);
        font.lfHeight = MulDiv(font.lfHeight, 14, 9);
        font.lfWeight = FW_SEMIBOLD;
        setup->title = CreateFontIndirectW(&font);
        SendDlgItemMessageW(window, 101, WM_SETFONT, reinterpret_cast<WPARAM>(setup->title), TRUE);
        SendDlgItemMessageW(window, 103, PBM_SETRANGE32, 0, 1000);
        if (!SetTimer(window, 1, 100, nullptr)) EndDialog(window, -1);
        return TRUE;
    }
    if (!setup) return FALSE;
    if (msg == WM_CTLCOLORSTATIC && GetDlgCtrlID(reinterpret_cast<HWND>(lp)) == 101) {
        SetTextColor(reinterpret_cast<HDC>(wp), RGB(152, 48, 91));
        SetBkMode(reinterpret_cast<HDC>(wp), TRANSPARENT);
        return reinterpret_cast<INT_PTR>(GetSysColorBrush(COLOR_3DFACE));
    }
    if (msg == WM_TIMER) {
        std::lock_guard lock(setup->state);
        if (setup->done) {
            KillTimer(window, 1);
            EndDialog(window, IDOK);
        } else if (setup->total && !setup->cancel) {
            SetDlgItemTextW(window, 102, setup->status.c_str());
            SendDlgItemMessageW(window, 103, PBM_SETPOS, setup->current * 1000 / setup->total, 0);
            wchar_t text[128]{};
            swprintf_s(text, L"%.1f / %.1f MiB     %llu%%    %ls",
                setup->current / 1048576.0, setup->total / 1048576.0,
                setup->current * 100 / setup->total, setup->paused ? L"已暂停" : L"");
            SetDlgItemTextW(window, 104, text);
            EnableWindow(GetDlgItem(window, 105), setup->current < setup->total || setup->paused);
        }
        return TRUE;
    }
    if (msg == WM_CLOSE || (msg == WM_COMMAND && LOWORD(wp) == IDCANCEL)) {
        std::lock_guard lock(setup->state);
        setup->cancel = true;
        setup->resume.notify_all();
        SetDlgItemTextW(window, 102, L"正在取消，保留已下载的部分…");
        EnableWindow(GetDlgItem(window, 105), FALSE);
        EnableWindow(GetDlgItem(window, IDCANCEL), FALSE);
        return TRUE;
    }
    if (msg == WM_COMMAND && LOWORD(wp) == 105) {
        std::lock_guard lock(setup->state);
        setup->paused = !setup->paused;
        SetDlgItemTextW(window, 105, setup->paused ? L"继续" : L"暂停");
        setup->resume.notify_all();
        return TRUE;
    }
    return FALSE;
}
}

std::optional<fs::path> prepare_runtime_dialog(const fs::path& data) {
    INITCOMMONCONTROLSEX controls{sizeof(controls), ICC_PROGRESS_CLASS};
    InitCommonControlsEx(&controls);
    for (;;) {
        Setup setup;
        setup.data = data;
        std::thread worker([&] { setup.run(); });
        auto result = DialogBoxParamW(nullptr, MAKEINTRESOURCEW(100), nullptr, handle, reinterpret_cast<LPARAM>(&setup));
        {
            std::lock_guard lock(setup.state);
            if (!setup.done) {
                setup.cancel = true;
                setup.resume.notify_all();
            }
        }
        worker.join();
        if (setup.title) DeleteObject(setup.title);
        if (result == -1) fail(L"无法显示运行库初始化窗口。");
        if (setup.cancel || setup.error.empty()) return setup.cancel ? std::nullopt : setup.installed;
        const auto message = setup.error + L"\n\n可重试，或将微软官方 x64 运行库的两个 ZIP 放入以下目录后重新打开启动器。\n" +
            (data / L"runtime" / L"offline").wstring();
        if (MessageBoxW(nullptr, message.c_str(), L"猪咪启动器 · 运行库未就绪",
                MB_RETRYCANCEL | MB_ICONWARNING) != IDRETRY) return std::nullopt;
    }
}

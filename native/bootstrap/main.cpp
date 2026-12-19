#include "bootstrap.h"
#include <commctrl.h>
#include <memory>
#include <cstdio>

namespace {
std::wstring env(const wchar_t* name) {
    auto len = GetEnvironmentVariableW(name, nullptr, 0);
    if (!len) return {};
    std::wstring result(len, L'\0');
    auto used = GetEnvironmentVariableW(name, result.data(), len);
    if (used >= len) fail(L"读取启动参数失败。");
    result.resize(used);
    return result;
}

using Lock = std::unique_ptr<void, decltype(&CloseHandle)>;
Lock setup_lock(const fs::path& data) {
    const auto path = data / L"bootstrap.lock";
    require_safe(path);
    auto file = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_ALWAYS,
        FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        if (GetLastError() == ERROR_SHARING_VIOLATION) fail(L"另一个猪咪启动器正在初始化，请稍后重试。");
        fail(L"无法写入 .piglauncher，请将启动器放在可写入的目录。");
    }
    return Lock(file, CloseHandle);
}

void report(const std::wstring& message, bool testing) {
    if (testing) {
        std::string bytes(message.size() * 4 + 1, '\0');
        int n = WideCharToMultiByte(CP_UTF8, 0, message.c_str(), static_cast<int>(message.size()),
            bytes.data(), static_cast<int>(bytes.size()), nullptr, nullptr);
        bytes[n] = '\n';
        DWORD written{};
        WriteFile(GetStdHandle(STD_ERROR_HANDLE), bytes.data(), n + 1, &written, nullptr);
    } else {
        MessageBoxW(nullptr, message.c_str(), L"猪咪启动器 · 初始化失败", MB_OK | MB_ICONERROR);
    }
}
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    bool testing = false;
    try {
        std::wstring name(32768, L'\0');
        auto length = GetModuleFileNameW(nullptr, name.data(), static_cast<DWORD>(name.size()));
        if (!length || length >= name.size()) fail(L"无法获取启动器路径。");
        name.resize(length);
        auto parent = fs::path(name).parent_path();
        auto data = parent / L".piglauncher";
        const auto test = env(L"PIGLAUNCHER_TEST_ROOT");
        if (!test.empty()) {
            if (parent != fs::path(test) / L"app") fail(L"启动器不在指定测试目录中。");
            testing = true;
        }
        ensure_dir(data);
        auto lock = setup_lock(data);
        auto app = prepare_app(data);

        const auto mode = testing ? env(L"PIGLAUNCHER_TEST_BOOTSTRAP") : L"";
        const bool check_private = mode == L"private" || mode == L"online";
        std::optional<fs::path> selected;
        if (testing && !check_private && !env(L"PIGLAUNCHER_TEST_DOTNET").empty()) {
            selected = fs::path(env(L"PIGLAUNCHER_TEST_DOTNET"));
            if (!probe_dotnet(*selected, app)) fail(L"测试环境没有兼容的 .NET 10 桌面运行库。");
        } else if (!check_private) {
            if (auto system = system_dotnet(); system && probe_dotnet(*system, app)) selected = system;
        }
        if (!selected) {
            if (auto cached = find_private(data); cached && probe_dotnet(*cached, app)) selected = cached;
        }
        if (!selected) {
            // 隔离测试默认不访问下载端点，只有单独指定 online 的引导探测可联网。
            if (testing && mode != L"online") {
                selected = install_private(data, [](const std::wstring&, uint64_t, uint64_t) {}, false);
            } else {
                selected = prepare_runtime_dialog(data);
                if (!selected) return ERROR_CANCELLED;
            }
            // 下载、暂停或重试期间缓存可能被改动。交给宿主前再核对一次。
            app = prepare_app(data);
            if (!probe_dotnet(*selected, app)) fail(L"运行库部署完成，但 .NET 10 桌面环境无法通过启动检查。");
        }
        if (check_private) return 0;
        // PL 运行期间允许第二次双击、协议调用和重启，单例行为交由托管入口决定。
        lock.reset();
        return run_dotnet(*selected, app);
    } catch (const BootstrapError& error) {
        report(error.message, testing);
    } catch (const fs::filesystem_error& error) {
        report(L"无法访问启动器文件，请检查剩余空间和目录权限。\n" +
            error.path1().wstring() + L"\n错误码 " +
            std::to_wstring(error.code().value()), testing);
    } catch (const std::exception&) {
        report(L"准备启动器时发生错误，请检查可用内存、磁盘空间和文件权限。", testing);
    }
    return 1;
}

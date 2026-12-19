#include "bootstrap.h"

#include <hostfxr.h>
#include <shellapi.h>
#include <shlobj.h>
#include <bit>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <limits>
#include <memory>
#include <string_view>

#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "shell32.lib")

namespace {
constexpr auto entry = L"Plain Craft Launcher 2.dll";
constexpr auto config = L"Plain Craft Launcher 2.runtimeconfig.json";
constexpr auto core = L"Microsoft.NETCore.App";
constexpr auto desktop = L"Microsoft.WindowsDesktop.App";

// 只使用本机 x64 安装位置，不从当前目录、PATH 或 JAVA/DOTNET 环境变量加载宿主。
bool local_root(const fs::path& root) {
    const auto& s = root.native();
    if (s.size() < 3 || s[1] != L':' || (s[2] != L'\\' && s[2] != L'/')) return false;
    if (!((s[0] >= L'A' && s[0] <= L'Z') || (s[0] >= L'a' && s[0] <= L'z'))) return false;
    for (const auto& part : root)
        if (part == L"..") return false;
    const wchar_t drive[]{s[0], L':', L'\\', 0};
    const UINT kind = GetDriveTypeW(drive);
    return kind == DRIVE_FIXED || kind == DRIVE_REMOVABLE || kind == DRIVE_RAMDISK;
}

std::optional<unsigned> patch(std::wstring_view version) {
    // 按补丁号数值排序。预览版、其他主版本或名称相似的目录均不可用。
    constexpr std::wstring_view prefix = L"10.0.";
    if (!version.starts_with(prefix)) return std::nullopt;
    version.remove_prefix(prefix.size());
    if (version.empty() || (version.size() > 1 && version.front() == L'0')) return std::nullopt;
    unsigned result = 0;
    for (const auto ch : version) {
        if (ch < L'0' || ch > L'9') return std::nullopt;
        const unsigned digit = ch - L'0';
        if (result > (std::numeric_limits<unsigned>::max() - digit) / 10) return std::nullopt;
        result = result * 10 + digit;
    }
    return result;
}

bool amd64(const fs::path& dll) {
    require_safe(dll);
    std::ifstream input(dll, std::ios::binary);
    IMAGE_DOS_HEADER dos{};
    DWORD signature{};
    IMAGE_FILE_HEADER header{};
    if (!input.read(reinterpret_cast<char*>(&dos), sizeof(dos)) ||
        dos.e_magic != IMAGE_DOS_SIGNATURE || dos.e_lfanew < static_cast<LONG>(sizeof(dos)))
        return false;
    input.seekg(dos.e_lfanew);
    return input.read(reinterpret_cast<char*>(&signature), sizeof(signature))
        && signature == IMAGE_NT_SIGNATURE
        && input.read(reinterpret_cast<char*>(&header), sizeof(header))
        && header.Machine == IMAGE_FILE_MACHINE_AMD64;
}

fs::path fxr_path(const fs::path& root) {
    if (!local_root(root)) fail(L".NET 运行库必须位于本机磁盘。");
    const auto parent = root / L"host" / L"fxr";
    require_safe(parent);
    fs::path selected;
    unsigned latest = 0;
    for (const auto& item : fs::directory_iterator(parent)) {
        const auto version = patch(item.path().filename().native());
        if (!version || (!selected.empty() && *version <= latest)) continue;
        const auto candidate = item.path() / L"hostfxr.dll";
        if (!amd64(candidate)) continue;
        selected = candidate;
        latest = *version;
    }
    if (selected.empty()) fail(L"未检测到 .NET 10 x64 宿主。");
    return selected;
}

fs::path launcher_path() {
    std::wstring text(32768, L'\0');
    const auto count = GetModuleFileNameW(nullptr, text.data(), static_cast<DWORD>(text.size()));
    if (count == 0 || count >= text.size()) fail(L"无法获得启动器路径。");
    text.resize(count);
    return fs::path(text);
}

class Host {
public:
    explicit Host(const fs::path& root)
        : exe_(launcher_path()), params{sizeof(hostfxr_initialize_parameters), exe_.c_str(), root.c_str()} {
        const auto file = fxr_path(root);
        module_ = LoadLibraryExW(file.c_str(), nullptr,
            LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!module_) fail(L"无法加载 .NET 宿主 " + file.wstring());
    }
    Host(const Host&) = delete;
    Host& operator=(const Host&) = delete;
    ~Host() { FreeLibrary(module_); }

    template<class T> T api(const char* name) const {
        const auto address = GetProcAddress(module_, name);
        if (!address) fail(L".NET 宿主缺少所需接口，请检查运行库版本。");
        return std::bit_cast<T>(address);
    }

private:
    fs::path exe_;
    HMODULE module_{};
public:
    const hostfxr_initialize_parameters params;
};

struct Resolved {
    const fs::path& root;
    bool has_core = false;
    bool has_desktop = false;
};

// hostfxr 的结果仅在回调期间有效。不能让任何 C++ 异常跨越 C ABI。
void HOSTFXR_CALLTYPE check_resolution(const hostfxr_resolve_frameworks_result* result, void* state) noexcept {
    auto& found = *static_cast<Resolved*>(state);
    if (!result || result->size < sizeof(*result) || result->unresolved_count ||
        !result->resolved_frameworks) return;
    try {
        for (size_t i = 0; i < result->resolved_count; ++i) {
            const auto& item = result->resolved_frameworks[i];
            if (item.size != sizeof(item) || !item.name || !item.resolved_version ||
                !item.resolved_path || !patch(item.resolved_version)) continue;
            const std::wstring_view name(item.name);
            if (name != core && name != desktop) continue;
            // 传入自包含配置时，hostfxr 也会返回成功，但路径会指向程序目录。
            const auto dir = found.root / L"shared" / item.name / item.resolved_version;
            if (dir != fs::path(item.resolved_path)) continue;
            require_safe(dir);
            auto present = [&](const wchar_t* filename) {
                const auto path = dir / filename;
                require_safe(path);
                return fs::is_regular_file(path);
            };
            if (name == core) {
                found.has_core = amd64(dir / L"coreclr.dll") && amd64(dir / L"hostpolicy.dll")
                    && present(L"System.Private.CoreLib.dll");
            } else {
                found.has_desktop = amd64(dir / L"PresentationNative_cor3.dll")
                    && present(L"PresentationCore.dll") && present(L"PresentationFramework.dll")
                    && present(L"System.Windows.Forms.dll");
            }
        }
    } catch (...) {
        found.has_core = found.has_desktop = false;
    }
}
} // namespace

std::optional<fs::path> system_dotnet() {
    auto usable = [](const fs::path& root) {
        try {
            return !fxr_path(root).empty();
        } catch (...) {
            return false;
        }
    };
    // Windows x64 的 .NET 安装位置记录在 HKLM 的 32 位视图。
    wchar_t registered[1024]{};
    DWORD bytes = sizeof(registered);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\dotnet\\Setup\\InstalledVersions\\x64",
            L"InstallLocation", RRF_RT_REG_SZ | RRF_SUBKEY_WOW6432KEY, nullptr,
            registered, &bytes) == ERROR_SUCCESS && usable(registered)) return fs::path(registered);

    wchar_t program_files[MAX_PATH]{};
    if (SUCCEEDED(SHGetFolderPathW(nullptr, CSIDL_PROGRAM_FILES, nullptr, SHGFP_TYPE_CURRENT, program_files))) {
        const auto root = fs::path(program_files) / L"dotnet";
        if (usable(root)) return root;
    }
    return std::nullopt;
}

bool probe_dotnet(const fs::path& root, const fs::path& app) {
    try {
        const auto file = app / config;
        require_safe(file);
        Host host(root);
        const auto resolve = host.api<hostfxr_resolve_frameworks_for_runtime_config_fn>(
            "hostfxr_resolve_frameworks_for_runtime_config");
        Resolved found{root};
        // 无需初始化 CLR，系统安装不兼容时可以继续尝试私有运行库。
        return resolve(file.c_str(), &host.params, check_resolution, &found) == 0
            && found.has_core && found.has_desktop;
    } catch (...) {
        return false;
    }
}

int run_dotnet(const fs::path& root, const fs::path& app) {
    const auto assembly = app / entry;
    require_safe(assembly);
    Host host(root);
    const auto initialize = host.api<hostfxr_initialize_for_dotnet_command_line_fn>(
        "hostfxr_initialize_for_dotnet_command_line");
    const auto run_app = host.api<hostfxr_run_app_fn>("hostfxr_run_app");
    const auto close = host.api<hostfxr_close_fn>("hostfxr_close");

    // 此接口的 argv[0] 是入口 DLL，host_path 仍为外层 EXE，原始参数逐个传递。
    int argc = 0;
    auto release = [](LPWSTR* values) { LocalFree(values); };
    std::unique_ptr<LPWSTR, decltype(release)> original(CommandLineToArgvW(GetCommandLineW(), &argc), release);
    if (!original || argc < 1) fail(L"无法解析启动参数。");
    std::vector<const wchar_t*> argv(original.get(), original.get() + argc);
    argv[0] = assembly.c_str();
    hostfxr_handle context = nullptr;
    const auto status = initialize(argc, argv.data(), &host.params, &context);
    if (status != 0 || !context) {
        if (context) close(context);
        wchar_t code[16]{};
        swprintf_s(code, L"0x%08X", static_cast<unsigned>(status));
        fail(std::wstring(L".NET 10 宿主初始化失败，") + code);
    }
    const int exit_code = run_app(context);
    close(context);
    return exit_code;
}

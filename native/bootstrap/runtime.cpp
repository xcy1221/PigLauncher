#include "bootstrap.h"

#include <algorithm>
#include <array>
#include <bcrypt.h>
#include <memory>
#include <winhttp.h>

namespace {
// 来源 https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json
// 版本、下载位置和校验值随引导程序发行，运行时不从网络读取下一条下载地址或可信摘要。
constexpr wchar_t version[] = L"10.0.16";
struct Package {
    const wchar_t* folder;
    const wchar_t* filename;
    uint64_t size;
    const char* sha512;
};

constexpr Package packages[] = {
    {L"Runtime", L"dotnet-runtime-10.0.16-win-x64.zip", 36'983'775,
     "49d59abed15d08c1369a9b8b4441dc472ef95a915d38c0c1090d0b2d6b5fa9e4"
     "30cf4e6a410629afeab54dac4b3b0d102ebcdc07ae3930f5954dcf8fe0c30858"},
    {L"WindowsDesktop", L"windowsdesktop-runtime-10.0.16-win-x64.zip", 39'173'088,
     "081637c3a6da892d79d44b7590bbfb5d773788999b91b56dc3a944bc292f5c52"
     "a158861b3d71f685037702604aec89e48b2d938407d44b582eb80513de361a76"},
};
constexpr uint64_t total = packages[0].size + packages[1].size;
constexpr size_t expectedFiles = 480;
constexpr uint64_t expectedSize = 179'698'408;
constexpr char treeHash[] = "e38b12425f6b36dbf0271bb56ea2ae7f45c52f99ea20e04e4037c2ecade2e539";

fs::path installations(const fs::path& data) {
    return data / L"runtime" / L"dotnet" / L"win-x64" / version;
}

std::wstring new_id() {
    FILETIME time{};
    GetSystemTimeAsFileTime(&time);
    uint64_t random{};
    if (BCryptGenRandom(nullptr, reinterpret_cast<PUCHAR>(&random), sizeof(random),
                        BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0)
        fail(L"无法生成运行库暂存目录名。");
    wchar_t id[33]{};
    swprintf_s(id, L"%08lx%08lx%016llx", time.dwHighDateTime, time.dwLowDateTime, random);
    return id;
}

void move_new(const fs::path& from, const fs::path& to) {
    require_safe(from);
    require_safe(to);
    // 不替换任何已有目录或文件，不允许跨卷复制后删除。
    if (!MoveFileExW(from.c_str(), to.c_str(), MOVEFILE_WRITE_THROUGH))
        fail(L"无法提交运行库文件 " + to.wstring() + L"。请检查访问权限和磁盘空间。");
}

bool valid_tree(const fs::path& root) {
    require_safe(root);
    std::vector<std::string> names;
    uint64_t bytes = 0;
    size_t dirs = 0;
    for (auto it = fs::recursive_directory_iterator(root); it != fs::recursive_directory_iterator(); ++it) {
        const auto& file = it->path();
        const DWORD attrs = GetFileAttributesW(file.c_str());
        if (attrs == INVALID_FILE_ATTRIBUTES || (attrs & FILE_ATTRIBUTE_REPARSE_POINT) || it.depth() > 4)
            return false;
        if (attrs & FILE_ATTRIBUTE_DIRECTORY) {
            if (++dirs > 64 || fs::is_empty(file)) return false;
            continue;
        }
        if (!it->is_regular_file() || names.size() >= expectedFiles || fs::hard_link_count(file) != 1)
            return false;
        const auto size = it->file_size();
        if (size > expectedSize - bytes) return false;
        bytes += size;
        names.push_back(file.lexically_relative(root).generic_string());
    }
    if (bytes != expectedSize || names.size() != expectedFiles) return false;

    // 两包的全部文件按相对路径（ASCII、分隔符 /）逐字节升序排列。将
    // 路径 + LF + 小写 SHA256 十六进制 + LF 依次拼接，再求整体 SHA256。
    // 摘要内置，不能通过替换本地清单使外来的 DLL 成为有效运行库。
    std::sort(names.begin(), names.end());
    std::string manifest;
    for (const auto& name : names) {
        const auto file = root / name;
        require_safe(file);
        manifest += name + '\n' + sha256_file(file) + '\n';
    }
    return sha256_text(manifest) == treeHash;
}

void checked(BOOL result) {
    if (!result) {
        auto error = GetLastError();
        fail(L"运行库下载中断，网络错误 " + std::to_wstring(error) + L"。请重试或使用离线安装包。");
    }
}

using Http = std::unique_ptr<void, decltype(&WinHttpCloseHandle)>;
Http http_handle(HINTERNET handle) {
    checked(handle != nullptr);
    return Http(handle, WinHttpCloseHandle);
}

std::wstring header(HINTERNET request, DWORD query) {
    wchar_t text[128]{};
    DWORD length = sizeof(text);
    checked(WinHttpQueryHeaders(request, query, WINHTTP_HEADER_NAME_BY_INDEX, text, &length,
                                WINHTTP_NO_HEADER_INDEX));
    return std::wstring(text, length / sizeof(wchar_t));
}

using LocalFile = std::unique_ptr<void, decltype(&CloseHandle)>;
LocalFile open_partial(const fs::path& path, uint64_t& length) {
    require_safe(path);
    HANDLE raw = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_ALWAYS,
                             FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (raw == INVALID_HANDLE_VALUE)
        fail(L"无法打开运行库下载缓存 " + path.wstring());
    LocalFile file(raw, CloseHandle);
    BY_HANDLE_FILE_INFORMATION info{};
    LARGE_INTEGER end{};
    if (!GetFileInformationByHandle(raw, &info) || info.nNumberOfLinks != 1 ||
        (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) ||
        !SetFilePointerEx(raw, {}, &end, FILE_END) || end.QuadPart < 0)
        fail(L"运行库下载缓存无法安全续写。请检查文件链接或访问权限。");
    length = static_cast<uint64_t>(end.QuadPart);
    return file;
}

bool matches(const fs::path& file, const Package& package) {
    require_safe(file);
    return fs::is_regular_file(file) && fs::file_size(file) == package.size &&
           sha512_file(file) == package.sha512;
}

void quarantine(const fs::path& file) {
    move_new(file, file.parent_path() / (new_id() + L".invalid"));
}

void download(const fs::path& path, const Package& package, uint64_t base, const Progress& progress) {
    uint64_t offset = 0;
    auto file = open_partial(path, offset);
    if (offset >= package.size) {
        file.reset();
        if (matches(path, package)) return;
        quarantine(path);
        file = open_partial(path, offset);
        if (offset) fail(L"运行库下载缓存已被其他程序改动。");
    }
    const std::wstring label = std::wstring(L"正在下载 ") + package.filename;
    progress(label, base + offset, total);

    auto session = http_handle(WinHttpOpen(L"PigLauncher/1", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                                            WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0));
    checked(WinHttpSetTimeouts(session.get(), 10'000, 15'000, 20'000, 30'000));
    auto connection = http_handle(WinHttpConnect(session.get(), L"builds.dotnet.microsoft.com",
                                                  INTERNET_DEFAULT_HTTPS_PORT, 0));
    const auto url = std::wstring(L"/dotnet/") + package.folder + L"/" + version + L"/" + package.filename;
    auto request = http_handle(WinHttpOpenRequest(connection.get(), L"GET", url.c_str(), nullptr,
                                                   WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES,
                                                   WINHTTP_FLAG_SECURE));
    DWORD redirect = WINHTTP_OPTION_REDIRECT_POLICY_NEVER;
    checked(WinHttpSetOption(request.get(), WINHTTP_OPTION_REDIRECT_POLICY, &redirect, sizeof(redirect)));
    std::wstring headers = L"Accept-Encoding: identity\r\n";
    if (offset) headers += L"Range: bytes=" + std::to_wstring(offset) + L"-\r\n";
    checked(WinHttpSendRequest(request.get(), headers.c_str(), static_cast<DWORD>(headers.size()),
                               WINHTTP_NO_REQUEST_DATA, 0, 0, 0));
    checked(WinHttpReceiveResponse(request.get(), nullptr));

    const auto status = header(request.get(), WINHTTP_QUERY_STATUS_CODE);
    if (status == L"200") {
        // 部分服务器忽略 Range 并发送完整文件。保留旧片段，从头接收本次响应。
        if (offset) {
            file.reset();
            quarantine(path);
            file = open_partial(path, offset);
            if (offset) fail(L"运行库下载缓存已被其他程序改动。");
        }
    } else if (status == L"206") {
        const auto expected = L"bytes " + std::to_wstring(offset) + L"-" +
                              std::to_wstring(package.size - 1) + L"/" + std::to_wstring(package.size);
        if (header(request.get(), WINHTTP_QUERY_CONTENT_RANGE) != expected)
            fail(L"运行库服务器返回的续传范围不一致，已停止写入。");
    } else {
        fail(L"微软运行库下载失败，HTTP " + status + L"。请重试或使用离线安装包。");
    }

    std::array<char, 128 * 1024> buffer{};
    while (offset < package.size) {
        DWORD n = 0;
        checked(WinHttpReadData(request.get(), buffer.data(), static_cast<DWORD>(buffer.size()), &n));
        if (n == 0 || n > package.size - offset) fail(L"运行库下载长度异常，请重试。");
        DWORD written = 0;
        if (!WriteFile(file.get(), buffer.data(), n, &written, nullptr) || written != n)
            fail(L"无法保存运行库下载缓存。请检查磁盘空间。");
        offset += written;
        progress(label, base + offset, total);
    }
    if (!FlushFileBuffers(file.get())) fail(L"无法写入运行库安装包。");
    file.reset();
    progress(L"正在校验运行库安装包", base + offset, total);
    if (!matches(path, package)) {
        quarantine(path);
        fail(std::wstring(package.filename) + L" 校验失败，已隔离该下载。请重试。");
    }
}

} // namespace

std::optional<fs::path> find_private(const fs::path& data) {
    const auto root = installations(data);
    require_safe(root);
    if (!fs::is_directory(root)) return std::nullopt;
    std::vector<fs::path> candidates;
    for (const auto& entry : fs::directory_iterator(root)) {
        const auto name = entry.path().filename().wstring();
        if (name.size() == 32 && name.find_first_not_of(L"0123456789abcdef") == std::wstring::npos)
            candidates.push_back(entry.path());
    }
    std::sort(candidates.rbegin(), candidates.rend());
    for (const auto& path : candidates) {
        try {
            if (valid_tree(path)) return path;
        } catch (const BootstrapError&) {
            // 单个安装损坏或无法读取时仍可尝试其他经过校验的同版本副本。
        } catch (const fs::filesystem_error&) {
        }
    }
    return std::nullopt;
}

fs::path install_private(const fs::path& data, const Progress& progress, bool allow_download) {
    const auto runtime = data / L"runtime";
    const auto staging = runtime / L"staging";
    const auto base = installations(data);
    ensure_dir(staging);
    ensure_dir(base);

    // 先收齐两份官方 ZIP。取消、断网或校验失败不会影响已部署的运行库或离线包。
    std::vector<fs::path> archives;
    std::vector<fs::path> downloads;
    uint64_t offset = 0;
    for (const auto& package : packages) {
        progress(L"正在检查离线运行库", offset, total);
        auto archive = runtime / L"offline" / package.filename;
        require_safe(archive);
        if (fs::exists(archive)) {
            if (!matches(archive, package))
                fail(L"运行库离线包校验失败，请替换或移走以下文件后重试。\n" + archive.wstring());
        } else {
            if (!allow_download) fail(L"隔离测试禁止联网，请提供离线运行库。");
            archive = staging / (std::wstring(package.filename) + L".part");
            download(archive, package, offset, progress);
            downloads.push_back(archive);
        }
        archives.push_back(archive);
        offset += package.size;
    }

    const auto id = new_id();
    const auto stage = staging / id;
    require_safe(stage);
    if (!fs::create_directory(stage)) fail(L"运行库暂存目录已被占用。");
    for (size_t i = 0; i < archives.size(); ++i) {
        progress(i == 0 ? L"正在展开 .NET 基础运行库" : L"正在展开 .NET 桌面运行库", total, total);
        extract_official_zip(archives[i], stage, packages[i].sha512);
    }
    progress(L"正在核对展开后的运行库文件", total, total);
    if (!valid_tree(stage)) fail(L"运行库目录校验失败，未启用本次下载。请检查解压结果。");
    const auto target = base / id;
    progress(L"正在启用运行库", total, total);
    move_new(stage, target);

    // 仅清理本次已校验成功的下载缓存。既有安装和手动提供的离线包保持原样。
    for (const auto& archive : downloads) {
        try {
            require_safe(archive);
            std::error_code ignored;
            fs::remove(archive, ignored);
        } catch (const BootstrapError&) {
        }
    }
    return target;
}

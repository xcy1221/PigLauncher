#include "bootstrap.h"
#include <bcrypt.h>
#include <array>
#include <memory>
#include <algorithm>

[[noreturn]] void fail(const std::wstring& message) {
    throw BootstrapError{message};
}

void require_safe(const fs::path& path) {
    if (!path.is_absolute() || path.root_name().native().size() != 2 ||
        path.root_name().native()[1] != L':' || GetDriveTypeW(path.root_path().c_str()) == DRIVE_REMOTE)
        fail(L"请将启动器放在本机磁盘中。");
    auto current = path.root_path();
    for (const auto& part : path.relative_path()) {
        if (part.empty()) continue;
        const auto& s = part.native();
        if (s.back() == L'.' || s.back() == L' ' || s.find(L':') != std::wstring::npos)
            fail(L"路径包含无效名称，已停止操作。\n" + path.wstring());
        current /= part;
        DWORD flags = GetFileAttributesW(current.c_str());
        if (flags == INVALID_FILE_ATTRIBUTES) {
            const auto code = GetLastError();
            if (code != ERROR_FILE_NOT_FOUND && code != ERROR_PATH_NOT_FOUND)
                fail(L"无法检查目录权限。\n" + current.wstring());
        } else if ((flags & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
            fail(L"程序和运行库目录不能经过符号链接或目录联接。\n" + current.wstring());
        }
    }
}

void ensure_dir(const fs::path& path) {
    require_safe(path);
    std::error_code ec;
    fs::create_directories(path, ec);
    if (ec || !fs::is_directory(path))
        fail(L"无法创建目录。请将启动器移至可写入的位置。\n" + path.wstring());
    require_safe(path);
}

namespace {
class Hash {
    BCRYPT_HASH_HANDLE hash = nullptr;
    const ULONG length;
public:
    explicit Hash(bool sha512) : length(sha512 ? 64 : 32) {
        if (BCryptCreateHash(sha512 ? BCRYPT_SHA512_ALG_HANDLE : BCRYPT_SHA256_ALG_HANDLE,
                &hash, nullptr, 0, nullptr, 0, 0) < 0)
            fail(L"Windows 无法初始化完整性校验。");
    }
    ~Hash() { BCryptDestroyHash(hash); }
    Hash(const Hash&) = delete;
    Hash& operator=(const Hash&) = delete;
    void update(const void* bytes, ULONG n) {
        if (BCryptHashData(hash, (PUCHAR)bytes, n, 0) < 0) fail(L"无法校验文件。");
    }
    std::string finish() {
        std::array<UCHAR, 64> bytes{};
        if (BCryptFinishHash(hash, bytes.data(), length, 0) < 0) fail(L"文件校验失败。");
        constexpr char digits[] = "0123456789abcdef";
        std::string result;
        for (size_t i = 0; i < length; ++i) {
            result += digits[bytes[i] >> 4];
            result += digits[bytes[i] & 15];
        }
        return result;
    }
};

using Handle = std::unique_ptr<void, decltype(&CloseHandle)>;
Handle open_locked(const fs::path& path) {
    require_safe(path);
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
        FILE_FLAG_SEQUENTIAL_SCAN | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE) fail(L"无法读取文件，可能已被占用。\n" + path.wstring());
    Handle guard(file, CloseHandle);
    BY_HANDLE_FILE_INFORMATION info{};
    if (!GetFileInformationByHandle(file, &info) ||
        (info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)))
        fail(L"文件路径不可用。\n" + path.wstring());
    return guard;
}
std::string digest(HANDLE file, bool sha512) {
    Hash hash(sha512);
    auto block = std::make_unique<BYTE[]>(128 * 1024);
    DWORD count;
    do {
        if (!ReadFile(file, block.get(), 128 * 1024, &count, nullptr)) fail(L"读取文件时出现错误。");
        if (count) hash.update(block.get(), count);
    } while (count);
    return hash.finish();
}
}

std::string sha256_text(const std::string& bytes) {
    Hash hash(false);
    hash.update(bytes.data(), static_cast<ULONG>(bytes.size()));
    return hash.finish();
}
std::string sha256_file(const fs::path& path) { return digest(open_locked(path).get(), false); }
std::string sha512_file(const fs::path& path) { return digest(open_locked(path).get(), true); }

// 仅接受程序内固定的微软 ZIP。在校验、解压期间禁止写入和替换归档文件。
// 不经过 PATH、脚本或 cmd。调用方为两份互不重叠的官方包提供全新暂存目录。
void extract_official_zip(const fs::path& archive, const fs::path& dest, const std::string& expectedSha512) {
    require_safe(dest);
    auto locked = open_locked(archive);
    if (digest(locked.get(), true) != expectedSha512) fail(L"运行库文件已发生变化，请重新下载。");

    wchar_t system[MAX_PATH]{};
    auto size = GetSystemDirectoryW(system, MAX_PATH);
    if (!size || size >= MAX_PATH) fail(L"无法定位 Windows 系统目录。");
    auto program = fs::path(system) / L"tar.exe";
    if (!fs::is_regular_file(program))
        fail(L"缺少 Windows 自带的 tar.exe。请安装 .NET 10 桌面运行时 (x64) 后重新打开启动器。");
    std::wstring args = L"\"" + program.wstring() + L"\" -xf \"" + archive.wstring() + L"\"";
    STARTUPINFOW start{sizeof(start)};
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(program.c_str(), args.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
            nullptr, dest.c_str(), &start, &pi))
        fail(L"无法启动 Windows 自带的解压工具。");
    Handle process(pi.hProcess, CloseHandle), thread(pi.hThread, CloseHandle);
    DWORD code = 1;
    if (WaitForSingleObject(process.get(), INFINITE) != WAIT_OBJECT_0 ||
        !GetExitCodeProcess(process.get(), &code) || code != 0)
        fail(L"运行库解压失败，请检查可用空间和文件夹权限。");
}

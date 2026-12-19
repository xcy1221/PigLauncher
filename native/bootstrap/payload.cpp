#include "bootstrap.h"
#include <fstream>
#include <sstream>
#include <set>
#include <string_view>

namespace {
struct Asset { std::string hash; fs::path name; WORD resource; };
std::string_view resource(WORD id) {
    auto handle = FindResourceW(nullptr, MAKEINTRESOURCEW(id), RT_RCDATA);
    auto count = SizeofResource(nullptr, handle);
    auto bytes = LockResource(LoadResource(nullptr, handle));
    if (!bytes || !count) fail(L"启动器内置文件不完整，请重新下载 PigLauncher.exe。");
    return {static_cast<const char*>(bytes), count};
}

// 清单及文件均在原生 EXE 中。绝不采用外部目录中的清单来决定应该信任哪些文件。
std::vector<Asset> parse(const std::string& manifest) {
    std::vector<Asset> files;
    std::istringstream rows(manifest);
    std::string line;
    std::set<fs::path> names;
    while (std::getline(rows, line)) {
        if (line.size() <= 65 || line[64] != '\t' || files.size() >= 4096)
            fail(L"无效的程序清单。");
        const auto bytes = line.substr(65);
        auto name = fs::path(std::u8string(bytes.begin(), bytes.end()));
        name.make_preferred();
        if (name.has_root_path() || name.native().find_first_of(L":*?<>|\"") != std::wstring::npos ||
            name != name.lexically_normal() || !names.insert(name).second)
            fail(L"无效的程序路径。\n" + name.wstring());
        for (const auto& part : name)
            if (part == L".." || part.empty()) fail(L"程序路径不安全。");
        files.push_back({line.substr(0,64), name, static_cast<WORD>(1000 + files.size())});
    }
    if (!names.contains(L"Plain Craft Launcher 2.dll") ||
        !names.contains(L"Plain Craft Launcher 2.runtimeconfig.json") ||
        !names.contains(L"Plain Craft Launcher 2.deps.json")) fail(L"启动器缺少入口文件。");
    return files;
}

bool intact(const fs::path& dir, const std::vector<Asset>& files) {
    require_safe(dir);
    if (!fs::is_directory(dir)) return false;
    std::set<fs::path> expected;
    for (const auto& file : files) {
        const auto location = dir / file.name;
        require_safe(location);
        if (!fs::is_regular_file(location) || fs::hard_link_count(location) != 1 || fs::file_size(location) != resource(file.resource).size() ||
            sha256_file(location) != file.hash) return false;
        for (auto path = location; path != dir; path = path.parent_path()) expected.insert(path);
    }
    // 拒绝加载出现新 DLL、运行时配置或影子子目录的副本。
    for (auto const& file : fs::recursive_directory_iterator(dir)) {
        require_safe(file.path());
        if (!expected.erase(file.path())) return false;
    }
    return expected.empty();
}
}

fs::path prepare_app(const fs::path& data) {
    const std::string manifest(resource(900));
    const auto items = parse(manifest);
    auto name = sha256_text(manifest);
    auto parent = data / L"app";
    ensure_dir(parent);

    // 已损坏的旧目录保留。迁移期间失败的临时副本从不作为入口。
    for (unsigned i = 0; i < 128; ++i) {
        const auto dest = parent / (i ? name + "-" + std::to_string(i) : name);
        // 某一旧副本被独占或含链接时，跳过它。公共父目录和新副本的异常必须中止。
        try {
            require_safe(dest);
            if (fs::exists(dest)) {
                if (intact(dest, items)) return dest;
                continue;
            }
        } catch (const BootstrapError&) {
            continue;
        } catch (const fs::filesystem_error&) {
            continue;
        }
        auto stage = parent / (L".stage-" + std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount64()));
        if (!fs::create_directory(stage)) fail(L"无法建立启动器暂存目录。");
        for (const auto& file : items) {
            const auto path = stage / file.name;
            ensure_dir(path.parent_path());
            const auto bytes = resource(file.resource);
            HANDLE out = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
                FILE_ATTRIBUTE_NORMAL, nullptr);
            if (out == INVALID_HANDLE_VALUE) fail(L"无法写入启动器文件。\n" + path.wstring());
            DWORD written = 0;
            bool ok = WriteFile(out, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr)
                && written == bytes.size();
            CloseHandle(out);
            if (!ok) fail(L"启动器文件写入失败，请检查可用空间。");
        }
        if (!intact(stage, items)) fail(L"程序文件校验不通过，请重新下载启动器。");
        if (!MoveFileExW(stage.c_str(), dest.c_str(), MOVEFILE_WRITE_THROUGH))
            fail(L"程序目录已被占用，请稍后重试。");
        return dest;
    }
    fail(L"多次检测到程序文件异常，请检查 .piglauncher\\app 目录。");
}

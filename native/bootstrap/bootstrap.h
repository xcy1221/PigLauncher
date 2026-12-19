#pragma once
#include <windows.h>
#include <cstdint>
#include <filesystem>
#include <functional>
#include <optional>
#include <stdexcept>
#include <string>
#include <vector>

namespace fs = std::filesystem;
using Progress = std::function<void(const std::wstring&, uint64_t, uint64_t)>;

struct BootstrapError { std::wstring message; };
[[noreturn]] void fail(const std::wstring& message);
void require_safe(const fs::path& path);
void ensure_dir(const fs::path& path);
std::string sha256_text(const std::string& bytes);
std::string sha256_file(const fs::path& path);
std::string sha512_file(const fs::path& path);
void extract_official_zip(const fs::path& archive, const fs::path& dest, const std::string& expectedSha512);

std::optional<fs::path> system_dotnet();
bool probe_dotnet(const fs::path& root, const fs::path& app);
int run_dotnet(const fs::path& root, const fs::path& app);
std::optional<fs::path> find_private(const fs::path& data);
fs::path install_private(const fs::path& data, const Progress& progress, bool allow_download);

fs::path prepare_app(const fs::path& data);
std::optional<fs::path> prepare_runtime_dialog(const fs::path& data);

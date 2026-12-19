using System.IO;
using PCL;
using PCL.Core.App;
using PCL.Core.App.Configuration;
using PCL.Core.App.Configuration.Storage;

internal static partial class Checks
{
    private static void MigrationStorageChecks()
    {
        var root = Path.Combine(Root, "migration-storage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        Run("migration-pending-instance-isolation", () =>
        {
            var original = ModFolder.mcFolderSelected;
            var instance = new McInstance(Path.Combine(root, "versions", "shared"));
            var path = instance.PathInstance;
            Directory.CreateDirectory(path);
            var isolation = Config.Instance.IndieV2Config;
            var storage = (DynamicCacheConfigStorage)ConfigService.GetProvider(ConfigSource.GameInstance);
            try
            {
                ModFolder.mcFolderSelected = root + Path.DirectorySeparatorChar;
                Require(isolation.IsDefault(path) && !isolation.GetValue(path));
                // 首个写入可能立即刷盘。随后显式关闭隔离，即使值等于默认值也应立即生效。
                Config.Instance.CustomMemorySize[path] = 17;
                Require(isolation.SetValue(false, path, forceNewValue: true));
                Require(!isolation.IsDefault(path) && instance.PathIndie == ModFolder.mcFolderSelected);
                Require(isolation.Reset(path) && isolation.IsDefault(path));
                Require(isolation.SetValue(true, path) && instance.PathIndie == path);
                Require(isolation.SetValue(false, path) && instance.PathIndie == ModFolder.mcFolderSelected);
            }
            finally
            {
                ModFolder.mcFolderSelected = original;
                storage.InvalidateCache(path);
            }
            var saved = new YamlFileProvider(Path.Combine(path, "PCL", "config.v1.yml"));
            Require(saved.Exists(isolation.Key) && !saved.Get<bool>(isolation.Key));
        });

        Run("migration-storage-pending-changes", () =>
        {
            var file = new JsonFileProvider(Path.Combine(root, "sample.json"));
            file.Set("existing", 1);
            file.Sync();
            var storage = new FileConfigStorage(file);
            try
            {
                storage.SetValue("first", true);
                storage.Delete("existing");
                Require(!storage.Exists("existing") && !storage.GetValue<int>("existing", out _));
                storage.SetValue("existing", 2);
                storage.SetValue("existing", 3);
                Require(storage.Exists("existing") && storage.GetValue<int>("existing", out var value) && value == 3);
                storage.SetValue("removed", true);
                storage.Delete("removed");
                Require(!storage.Exists("removed") && !storage.GetValue<bool>("removed", out _));
            }
            finally
            {
                storage.Stop();
            }
            var saved = new JsonFileProvider(file.FilePath);
            Require(saved.Get<bool>("first") && saved.Get<int>("existing") == 3 && !saved.Exists("removed"));
            // 关闭后拒绝入队，不能留下从未执行的写入或删除。
            storage.SetValue("late", true);
            storage.Delete("existing");
            Require(!storage.Exists("late") && storage.Exists("existing"));
        });
    }
}

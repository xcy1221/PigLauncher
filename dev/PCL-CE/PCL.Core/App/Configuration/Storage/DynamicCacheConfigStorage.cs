using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;

namespace PCL.Core.App.Configuration.Storage;

public class DynamicCacheConfigStorage : ConfigStorage
{
    private readonly Dictionary<object, ConfigStorage> _cache = [];
    private ConfigStorage? _nullContextCache;

    /// <summary>
    /// 存取仓库工厂。在没有匹配的上下文实例时将被调用，以创建新的上下文实例。
    /// </summary>
    public required Func<object?, ConfigStorage> StorageFactory { get; init; }

    protected override bool OnAccess<TKey, TValue>(StorageAction action, ref TKey key, [NotNullWhen(true)] ref TValue value, object? context)
    {
        lock (_cache) return AccessStorage(action, ref key, ref value, context);
    }

    private bool AccessStorage<TKey, TValue>(StorageAction action, ref TKey key, [NotNullWhen(true)] ref TValue value, object? context)
    {
        ConfigStorage? storage;
        if (context is null) storage = _nullContextCache;
        else _cache.TryGetValue(context, out storage);
        if (storage is null)
        {
            try
            {
                storage = StorageFactory(context);
                if (context is null) _nullContextCache = storage;
                else _cache[context] = storage;
            }
            catch (Exception ex)
            {
                throw new Exception("Failed to invoke storage factory", ex);
            }
        }
        return storage.Access(action, ref key, ref value, context);
    }

    protected override void OnStop()
    {
        ConfigStorage[] existing;
        lock (_cache)
        {
            existing = _cache.Values.ToArray();
            _cache.Clear();
        }
        foreach (var item in existing) item.Stop();
    }

    public bool InvalidateCache(object context)
    {
        lock (_cache)
        {
            if (!_cache.TryGetValue(context, out var center)) return false;
            center?.Stop();
            _cache.Remove(context);
            return true;
        }
    }

    /// <summary>仅回收没有待保存修改的文件缓存。在临界区内执行一次发布，避免旧配置再次进入缓存。</summary>
    public void WithReleasedCaches(Func<object, bool> matches, Action publish)
    {
        lock (_cache)
        {
            foreach (var context in _cache.Keys.Where(matches).ToArray())
            {
                if (_cache[context] is not FileConfigStorage file || !file.TryRetireClean())
                    throw new IOException("实例有待保存的配置，请等待保存完成后重新预览。");
                _cache.Remove(context);
            }
            publish();
        }
    }
}

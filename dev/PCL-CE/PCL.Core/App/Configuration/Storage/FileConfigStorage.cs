using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PCL.Core.App.Localization;
using PCL.Core.Logging;
using PCL.Core.UI;

namespace PCL.Core.App.Configuration.Storage;

/// <summary>
/// 文件存取仓库。
/// </summary>
public class FileConfigStorage : ConfigStorage
{
    /// <summary>
    /// 键值文件实例。
    /// </summary>
    public IKeyValueFileProvider File { get; }

    private sealed record PendingWrite(bool Exists, object? Value, Action Apply);

    // 异步批量保存前，IsDefault 和读取操作也应看到最近一次成功入队的设置或删除。
    private readonly Dictionary<string, PendingWrite> _pendingWrites = [];
    private readonly Channel<(string, PendingWrite)> _writeActionChannel;
    private readonly CancellationTokenSource _writeActionCts;
    private readonly ManualResetEventSlim _writeStopEvent = new(false);
    private volatile bool _retireWithoutSave;
    private volatile bool _saveFailed;

    public FileConfigStorage(IKeyValueFileProvider file)
    {
        File = file;
        _writeActionChannel = Channel.CreateUnbounded<(string, PendingWrite)>();
        _writeActionCts = new CancellationTokenSource();
        Task.Run(async () =>
        {
            const long syncInterval = 10000; // ms
            var lastSyncTick = 0L;
            var cancelToken = _writeActionCts.Token;
            var writeActionMap = new Dictionary<string, PendingWrite>();
            var reader = _writeActionChannel.Reader;
            try
            {
                while (!cancelToken.IsCancellationRequested)
                {
                    // 读入并合并暂存操作
                    var (key, action) = await reader.ReadAsync(cancelToken);
                    writeActionMap[key] = action;
                    if (Environment.TickCount64 - lastSyncTick < syncInterval || cancelToken.IsCancellationRequested) continue;
                    // 同步文件
                    Sync();
                    lastSyncTick = Environment.TickCount64;
                    writeActionMap.Clear();
                }
            }
            catch (OperationCanceledException) { /* ignoring*/ }
            finally
            {
                // 停止前先排空通道中尚未被 ReadAsync 读取的写入：
                // 取消令牌会让 ReadAsync 直接抛出，通道里剩余的操作若不取出，会在缓存被驱逐时随实例一起丢弃
                while (reader.TryRead(out var pendingItem))
                    writeActionMap[pendingItem.Item1] = pendingItem.Item2;
                // 迁移显式回收干净的只读缓存时不重写旧内容。
                if (!_retireWithoutSave) Sync();
                _writeStopEvent.Set();
            }
            void Sync()
            {
                try
                {
                    LogWrapper.Trace("Config", $"正在保存 {File.FilePath}");
                    foreach (var change in writeActionMap.Values) change.Apply();
                    File.Sync();
                }
                catch (Exception ex)
                {
                    _saveFailed = true;
                    LogWrapper.Error(ex, "Config", "配置文件保存失败");
                    var summary = Lang.Text("Config.Error.SaveFailed.Message", File.FilePath);
                    var message = ExceptionDetails.Compose(summary, ex);
                    MsgBoxWrapper.Show(
                        message,
                        Lang.Text("Config.Error.SaveFailed.Title"),
                        MsgBoxTheme.Error);
                }
                finally
                {
                    // 保存失败也要撤销本批次的临时状态，但不能覆盖保存期间入队的后续修改。
                    lock (_pendingWrites)
                    {
                        foreach (var (key, change) in writeActionMap)
                            if (ReferenceEquals(_pendingWrites.GetValueOrDefault(key), change))
                                _pendingWrites.Remove(key);
                    }
                }
            }
        });
    }

    private bool TryQueueWrite(string key, PendingWrite change)
    {
        lock (_pendingWrites)
        {
            if (_writeActionCts.IsCancellationRequested || !_writeActionChannel.Writer.TryWrite((key, change)))
                return false;
            _pendingWrites[key] = change;
            return true;
        }
    }

    private PendingWrite? GetPendingWrite(string key)
    {
        lock (_pendingWrites) return _pendingWrites.GetValueOrDefault(key);
    }

    protected override void OnStop() => StopWriter(false);

    internal bool TryRetireClean() => StopWriter(true);

    private bool StopWriter(bool onlyIfClean)
    {
        lock (_pendingWrites)
        {
            // 已出队、尚未完成保存的项目也保留在 _pendingWrites 内。
            if (onlyIfClean && (_pendingWrites.Count != 0 || _saveFailed || _writeActionCts.IsCancellationRequested))
                return false;
            _retireWithoutSave = onlyIfClean;
            _writeActionCts.Cancel();
        }
        _writeStopEvent.Wait();
        _writeStopEvent.Dispose();
        return true;
    }

    protected override bool OnAccess<TKey, TValue>(
        StorageAction action,
        ref TKey key,
        [NotNullWhen(true)] ref TValue value,
        object? argument)
    {
        if (key is not string strKey) throw new NotSupportedException($"Key '{key}' is not supported");
#pragma warning disable CS8762 // Parameter must have a non-null value when exiting in some condition.
        switch (action)
        {
            case StorageAction.Get:
                if (GetPendingWrite(strKey) is { } pending)
                {
                    if (!pending.Exists || pending.Value is not TValue current) return false;
                    value = current;
                    return true;
                }
                if (!File.Exists(strKey)) return false;
                try
                {
                    value = File.Get<TValue>(strKey);
                }
                catch (Exception ex) when (ex is JsonException
                                               or InvalidCastException
                                               or FormatException
                                               or OverflowException
                                               or ArgumentException
                                               or KeyNotFoundException
                                               or InvalidDataException)
                {
                    LogWrapper.Warn(ex, "Config", $"配置项 {strKey} 读取失败（可能已损坏），重置为默认值");
                    if (!TryQueueWrite(strKey, new(false, null, () => File.Remove(strKey))))
                    {
                        LogWrapper.Warn("Config", $"配置项 {strKey} 清理任务入队失败，改为同步删除");
                        try
                        {
                            File.Remove(strKey);
                            File.Sync();
                        }
                        catch (Exception cleanupEx)
                        {
                            LogWrapper.Error(cleanupEx, "Config", $"配置项 {strKey} 同步删除失败，可能需人工处理");
                        }
                    }
                    return false;
                }
                return true;
            case StorageAction.Exists:
                // 由于 Exists 的 value 类型一定是 bool，此处可 unsafe 直接赋值
                if (typeof(TValue) == typeof(bool))
                    Unsafe.As<TValue, bool>(ref value) = GetPendingWrite(strKey)?.Exists ?? File.Exists(strKey);
                else throw new InvalidOperationException($"Storage action '{StorageAction.Exists}' must have a boolean value");
                return true;
            case StorageAction.Set:
                var localValue = value;
                TryQueueWrite(strKey, new(true, localValue, () => File.Set(strKey, localValue)));
                return false;
            case StorageAction.Delete:
                TryQueueWrite(strKey, new(false, null, () => File.Remove(strKey)));
                return false;
            default: throw new InvalidOperationException($"Invalid storage action: {action}");
        }
#pragma warning restore CS8762 // Parameter must have a non-null value when exiting in some condition.
    }

    public override string ToString() => $"{base.ToString()} ({File.FilePath})";
}

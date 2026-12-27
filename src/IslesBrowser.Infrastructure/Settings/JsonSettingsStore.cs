using System.Globalization;
using System.Text.Json;
using IslesBrowser.Core.Settings;
using IslesBrowser.Infrastructure.Logging;
using IslesBrowser.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Infrastructure.Settings;

/// <summary>
/// 基于本地 JSON 文件（<c>settings.json</c>）的配置存储实现，全程使用源生成序列化上下文以兼容 NativeAOT。
/// 读取时容忍注释与尾随逗号；文件损坏时先改名备份再返回默认设置；全部读改写操作在进程内由信号量、在桌面端与 CLI 之间由锁文件串行化，防止并发覆盖。
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore, IDisposable
{
    private const string WriteLockFileName = "settings.lock";
    private static readonly TimeSpan WriteLockTimeout = TimeSpan.FromSeconds(5);

    private static readonly SettingsJsonContext ReadContext = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    });

    private static readonly SettingsJsonContext WriteContext = new(new JsonSerializerOptions
    {
        WriteIndented = true,
    });

    private readonly AppPaths _paths;
    private readonly ILogger<JsonSettingsStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 初始化 JSON 配置存储器。
    /// </summary>
    /// <param name="paths">
    /// 本机路径解析器。
    /// </param>
    /// <param name="logger">
    /// 可选诊断日志记录器。
    /// </param>
    public JsonSettingsStore(AppPaths paths, ILogger<JsonSettingsStore>? logger = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _logger = logger ?? NullLogger<JsonSettingsStore>.Instance;
    }

    /// <inheritdoc />
    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadUnlockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var writeLock = await AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
            await SaveUnlockedAsync(settings, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updater);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var writeLock = await AcquireWriteLockAsync(cancellationToken).ConfigureAwait(false);
            var current = await LoadUnlockedAsync(cancellationToken).ConfigureAwait(false);
            var updated = updater(current) ?? throw new InvalidOperationException("Settings updater returned null.");
            return await SaveUnlockedAsync(updated, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 释放内部并发串行锁资源。
    /// </summary>
    public void Dispose()
    {
        _gate.Dispose();
    }

    /// <summary>
    /// 阻止其他进程同时改写配置文件。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 释放后即允许其他进程写入的句柄。
    /// </returns>
    private Task<IDisposable> AcquireWriteLockAsync(CancellationToken cancellationToken)
    {
        _paths.EnsureDirectories();
        Directory.CreateDirectory(_paths.LocksDirectory);
        return CrossProcessFileLock.AcquireAsync(Path.Combine(_paths.LocksDirectory, WriteLockFileName), WriteLockTimeout, cancellationToken);
    }

    /// <summary>
    /// 在已持有串行锁的情况下读取并归一化本机配置文件。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 归一化后的配置对象。
    /// </returns>
    private async Task<AppSettings> LoadUnlockedAsync(CancellationToken cancellationToken)
    {
        var path = _paths.SettingsPath;
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize(json, ReadContext.AppSettings);
            return parsed is null
                ? new AppSettings()
                : Normalize(parsed);
        }
        catch (JsonException ex)
        {
            InfrastructureLog.CorruptSettingsDetected(_logger, ex, path);
            BackupCorruptFile(path);
            return new AppSettings();
        }
    }

    /// <summary>
    /// 在已持有串行锁的情况下将配置归一化并通过临时文件原子落盘。
    /// </summary>
    /// <param name="settings">
    /// 待保存的配置对象。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 已落盘的归一化配置对象。
    /// </returns>
    private async Task<AppSettings> SaveUnlockedAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var normalized = Normalize(settings);
        var path = _paths.SettingsPath;
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";

        var json = JsonSerializer.Serialize(normalized, WriteContext.AppSettings);
        try
        {
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }

        return normalized;
    }

    /// <summary>
    /// 尽力删除未能就位的临时文件。
    /// </summary>
    /// <param name="path">
    /// 临时文件路径。
    /// </param>
    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 清理配置中的首尾空白并为必填项填充默认值；<see cref="AppSettings.IpLookupUrl"/> 允许显式留空字符串以持久化禁用公网出口探测。
    /// </summary>
    /// <param name="settings">
    /// 待归一化的配置对象。
    /// </param>
    /// <returns>
    /// 归一化后的配置对象。
    /// </returns>
    private static AppSettings Normalize(AppSettings settings) => settings with
    {
        KernelPath = string.IsNullOrWhiteSpace(settings.KernelPath) ? null : settings.KernelPath.Trim(),
        IpLookupUrl = settings.IpLookupUrl is null ? AppSettings.DefaultIpLookupUrl : settings.IpLookupUrl.Trim(),
        Language = string.IsNullOrWhiteSpace(settings.Language) ? AppSettings.DefaultLanguage : settings.Language.Trim(),
        DefaultAgentModelId = settings.DefaultAgentModelId == Guid.Empty ? null : settings.DefaultAgentModelId,
    };

    /// <summary>
    /// 将无法解析的损坏配置文件改名为 <c>settings.json.bad-时间戳</c> 留存，防止后续保存直接覆盖丢失。
    /// </summary>
    /// <param name="path">
    /// 损坏的配置文件路径。
    /// </param>
    private void BackupCorruptFile(string path)
    {
        try
        {
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            var backup = $"{path}.bad-{stamp}";
            File.Move(path, backup, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InfrastructureLog.CorruptSettingsBackupFailed(_logger, ex, path);
        }
    }
}

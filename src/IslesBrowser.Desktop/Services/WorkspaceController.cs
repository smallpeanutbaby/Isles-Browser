using System.Globalization;
using System.Security.Cryptography;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Storage;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IslesBrowser.Desktop.Services;

/// <summary>
/// 桌面端工作区应用服务（无 UI 框架依赖），集中编排环境/代理 CRUD、环境磁盘目录清理、
/// 原子设置更新、批量导入/加密备份恢复以及受管浏览器的启动与优雅停机。
/// </summary>
public sealed class WorkspaceController
{
    /// <summary>退出时停止浏览器等步骤共用的总时限；需要长于浏览器正常退出的等待时间，否则浏览器会被强行结束。</summary>
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ShutdownGracePeriod = TimeSpan.FromSeconds(2);

    private readonly IProfileRepository _profiles;
    private readonly IProxyRepository _proxies;
    private readonly ISettingsStore _settingsStore;
    private readonly IKernelLocator _kernelLocator;
    private readonly IProfileLauncher _launcher;
    private readonly ICheckupServer _checkupServer;
    private readonly IWorkspaceTransferService _transferService;
    private readonly IAppStoragePaths _paths;
    private readonly IProfileDataStore _profileDataStore;
    private readonly ProfileOperationGate _operationGate;
    private readonly IProfileLeaseManager _leaseManager;
    private readonly IAutomationApiHost? _automationApiHost;
    private readonly IProfileTemplateRepository? _templates;
    private readonly IProxyHealthChecker? _proxyHealthChecker;
    private readonly IWindowLayoutService? _windowLayoutService;
    private readonly IWindowSynchronizer? _windowSynchronizer;
    private readonly IAutomationScheduleRepository? _automationSchedules;
    private readonly IAutomationReceiptStore? _automationReceipts;
    private readonly IAutomationTaskRunner? _automationTaskRunner;
    private readonly IAutomationScheduleBackgroundRunner? _automationScheduler;
    private readonly ILogger<WorkspaceController> _logger;

    /// <summary>
    /// 初始化桌面工作区应用服务。
    /// </summary>
    /// <param name="profiles">
    /// 本地浏览器环境仓储。
    /// </param>
    /// <param name="proxies">
    /// 本地代理池仓储。
    /// </param>
    /// <param name="settingsStore">
    /// 本地应用配置存储器。
    /// </param>
    /// <param name="kernelLocator">
    /// 本地内核定位器。
    /// </param>
    /// <param name="launcher">
    /// 浏览器环境运行时启动器。
    /// </param>
    /// <param name="checkupServer">
    /// 本地回环离线指纹自检页服务。
    /// </param>
    /// <param name="transferService">
    /// 批量代理导入与加密备份迁移服务。
    /// </param>
    /// <param name="paths">
    /// 本机只读存储路径接口。
    /// </param>
    /// <param name="profileDataStore">
    /// 环境隔离磁盘目录清理器。
    /// </param>
    /// <param name="logger">
    /// 可选诊断日志记录器。
    /// </param>
    /// <param name="operationGate">
    /// 可选跨入口环境操作互斥门。
    /// </param>
    /// <param name="automationApiHost">
    /// 可选本地回环自动化 API 宿主。
    /// </param>
    /// <param name="leaseManager">
    /// 可选跨进程浏览器环境独占租约管理器。
    /// </param>
    /// <param name="templates">
    /// 可选环境与指纹预设模板仓储。
    /// </param>
    /// <param name="proxyHealthChecker">
    /// 可选代理连通性与出口测速检查器。
    /// </param>
    /// <param name="windowLayoutService">
    /// 可选一键窗口平铺与网格排布服务。
    /// </param>
    /// <param name="windowSynchronizer">
    /// 可选受控 CDP 多窗口同步器。
    /// </param>
    /// <param name="automationSchedules">
    /// 可选本地自动化定时任务仓储。
    /// </param>
    /// <param name="automationReceipts">
    /// 可选自动化运行回执历史读取器。
    /// </param>
    /// <param name="automationTaskRunner">
    /// 可选本地自动化脚本执行器。
    /// </param>
    /// <param name="automationScheduler">
    /// 可选本机定时任务后台轮询调度器。
    /// </param>
    public WorkspaceController(
        IProfileRepository profiles,
        IProxyRepository proxies,
        ISettingsStore settingsStore,
        IKernelLocator kernelLocator,
        IProfileLauncher launcher,
        ICheckupServer checkupServer,
        IWorkspaceTransferService transferService,
        IAppStoragePaths paths,
        IProfileDataStore profileDataStore,
        ILogger<WorkspaceController>? logger = null,
        ProfileOperationGate? operationGate = null,
        IAutomationApiHost? automationApiHost = null,
        IProfileLeaseManager? leaseManager = null,
        IProfileTemplateRepository? templates = null,
        IProxyHealthChecker? proxyHealthChecker = null,
        IWindowLayoutService? windowLayoutService = null,
        IWindowSynchronizer? windowSynchronizer = null,
        IAutomationScheduleRepository? automationSchedules = null,
        IAutomationReceiptStore? automationReceipts = null,
        IAutomationTaskRunner? automationTaskRunner = null,
        IAutomationScheduleBackgroundRunner? automationScheduler = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _kernelLocator = kernelLocator ?? throw new ArgumentNullException(nameof(kernelLocator));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _checkupServer = checkupServer ?? throw new ArgumentNullException(nameof(checkupServer));
        _transferService = transferService ?? throw new ArgumentNullException(nameof(transferService));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _profileDataStore = profileDataStore ?? throw new ArgumentNullException(nameof(profileDataStore));
        _operationGate = operationGate ?? new ProfileOperationGate();
        _automationApiHost = automationApiHost;
        _leaseManager = leaseManager ?? new FileProfileLeaseManager(_paths);
        _templates = templates;
        _proxyHealthChecker = proxyHealthChecker;
        _windowLayoutService = windowLayoutService;
        _windowSynchronizer = windowSynchronizer;
        _automationSchedules = automationSchedules;
        _automationReceipts = automationReceipts;
        _automationTaskRunner = automationTaskRunner;
        _automationScheduler = automationScheduler;
        _logger = logger ?? NullLogger<WorkspaceController>.Instance;
    }

    /// <summary>
    /// 当任意受管浏览器会话状态发生变化时触发。
    /// </summary>
    public event EventHandler? SessionsChanged
    {
        add => _launcher.SessionsChanged += value;
        remove => _launcher.SessionsChanged -= value;
    }

    /// <summary>
    /// 当后台自动化定时任务执行完毕时触发。
    /// </summary>
    public event EventHandler? AutomationScheduleExecuted
    {
        add
        {
            if (_automationScheduler is not null)
            {
                _automationScheduler.ScheduleExecuted += value;
            }
        }
        remove
        {
            if (_automationScheduler is not null)
            {
                _automationScheduler.ScheduleExecuted -= value;
            }
        }
    }

    /// <summary>
    /// 获取客户端本机数据根目录路径（供设置页展示）。
    /// </summary>
    public string DataDirectory => _paths.DataDirectory;

    /// <summary>
    /// 获取本地自动化 API 发现文件绝对路径（供设置页展示）。
    /// </summary>
    public string AutomationDiscoveryPath => _paths.AutomationDiscoveryPath;

    /// <summary>
    /// 获取本地自动化 API 当前基础监听地址；未启动时为 <see langword="null"/>。
    /// </summary>
    public string? AutomationApiBaseUrl => _automationApiHost?.BaseUrl;

    /// <summary>
    /// 生成不与已有备份重名的默认加密备份文件保存路径（精确到秒并自动追加递增序号）。
    /// </summary>
    /// <returns>
    /// 默认 <c>.islesbackup</c> 绝对路径。
    /// </returns>
    public string GetDefaultBackupFilePath()
    {
        var backupDir = Path.Combine(_paths.DataDirectory, "backups");
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var candidate = Path.Combine(backupDir, $"isles-backup-{stamp}.islesbackup");
        var suffix = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(backupDir, $"isles-backup-{stamp}-{suffix.ToString(CultureInfo.InvariantCulture)}.islesbackup");
            suffix++;
        }

        return candidate;
    }

    /// <summary>
    /// 获取当前所有运行中浏览器会话快照。
    /// </summary>
    /// <returns>
    /// 按环境标识索引的运行会话字典。
    /// </returns>
    public IReadOnlyDictionary<Guid, ProfileSessionInfo> GetRunningSessions() =>
        _launcher.GetRunningSessions();

    /// <summary>
    /// 检查指定环境是否正在运行。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <returns>
    /// 正在运行返回 <see langword="true"/>。
    /// </returns>
    public bool IsProfileRunning(Guid profileId) => _launcher.IsRunning(profileId);

    /// <summary>
    /// 获取指向本地回环离线指纹自检页的 URL。
    /// </summary>
    /// <param name="locale">
    /// 当前界面语言代码。
    /// </param>
    /// <param name="profileName">
    /// 环境名称。
    /// </param>
    /// <param name="preferDarkTheme">
    /// 是否深色主题。
    /// </param>
    /// <returns>
    /// 完整本地回环自检 URL。
    /// </returns>
    public string GetCheckupUrl(string locale, string? profileName, bool preferDarkTheme) =>
        _checkupServer.GetCheckupUrl(locale, profileName, preferDarkTheme);

    /// <summary>
    /// 依次加载设置、环境、代理、模板、定时任务与运行回执；某一部分读取失败不影响其余部分。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 工作区初始化快照；读取失败的部分为 <see langword="null"/>，原因记录在 <see cref="WorkspaceSnapshot.Errors"/>。
    /// </returns>
    public async Task<WorkspaceSnapshot> LoadInitialSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var settings = await LoadPartAsync(ct => _settingsStore.LoadAsync(ct), errors, cancellationToken).ConfigureAwait(false);
        var profiles = await LoadPartAsync(ct => _profiles.ListAsync(ct), errors, cancellationToken).ConfigureAwait(false);
        var proxies = await LoadPartAsync(ct => _proxies.ListAsync(ct), errors, cancellationToken).ConfigureAwait(false);
        var templates = await LoadPartAsync(ct => ListTemplatesAsync(ct), errors, cancellationToken).ConfigureAwait(false);
        var schedules = await LoadPartAsync(ct => ListAutomationSchedulesAsync(ct), errors, cancellationToken).ConfigureAwait(false);
        var runs = await LoadPartAsync(ct => ListAutomationRunsAsync(50, ct), errors, cancellationToken).ConfigureAwait(false);
        var kernel = settings is null ? null : _kernelLocator.Locate(settings.KernelPath);
        return new WorkspaceSnapshot(settings, profiles, proxies, kernel, templates, schedules, runs, errors);
    }

    /// <summary>
    /// 读取工作区的一个部分；失败时记录原因并返回 <see langword="null"/>。
    /// </summary>
    /// <typeparam name="T">该部分的数据类型。</typeparam>
    /// <param name="load">读取操作。</param>
    /// <param name="errors">收集失败原因的列表。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>读取到的数据；失败时为 <see langword="null"/>。</returns>
    private async Task<T?> LoadPartAsync<T>(
        Func<CancellationToken, Task<T>> load,
        List<string> errors,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await load(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            DesktopLog.LoadInitialFailed(_logger, ex);
            errors.Add(ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 读取用户设为默认的 AI 模型。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模型标识；从未设置过时为 <see langword="null"/>。</returns>
    public async Task<Guid?> GetDefaultAgentModelIdAsync(CancellationToken cancellationToken = default) =>
        (await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false)).DefaultAgentModelId;

    /// <summary>
    /// 保存用户设为默认的 AI 模型。
    /// </summary>
    /// <param name="modelId">模型标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入完成后的异步任务。</returns>
    public Task SetDefaultAgentModelIdAsync(Guid modelId, CancellationToken cancellationToken = default) =>
        _settingsStore.UpdateAsync(current => current with { DefaultAgentModelId = modelId }, cancellationToken);

    /// <summary>
    /// 重新加载环境列表与代理池列表。
    /// </summary>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 最新环境列表与代理列表元组。
    /// </returns>
    public async Task<(IReadOnlyList<BrowserProfile> Profiles, IReadOnlyList<ProxyServer> Proxies)> RefreshListsAsync(
        CancellationToken cancellationToken = default)
    {
        var profiles = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
        var proxies = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        return (profiles, proxies);
    }

    /// <summary>按环境 ID 查询单个浏览器环境元数据。</summary>
    /// <param name="profileId">环境 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>环境记录或 <see langword="null"/>。</returns>
    public Task<BrowserProfile?> GetProfileByIdAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        _profiles.GetByIdAsync(profileId, cancellationToken);

    /// <summary>按当前持久化设置探测本机 Chromium 内核元数据。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已定位内核信息或 <see langword="null"/>。</returns>
    public async Task<KernelInfo?> LocateConfiguredKernelAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        return _kernelLocator.Locate(settings.KernelPath);
    }

    /// <summary>
    /// 创建浏览器环境并返回刷新后的环境列表。
    /// </summary>
    /// <param name="draft">
    /// 环境创建草稿。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 新建的环境记录及最新列表。
    /// </returns>
    public async Task<(BrowserProfile Created, IReadOnlyList<BrowserProfile> Profiles)> CreateProfileAsync(
        ProfileDraft draft,
        CancellationToken cancellationToken = default)
    {
        var created = await _profiles.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
        var updated = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
        DesktopLog.ProfileCreated(_logger, created.Id);
        return (created, updated);
    }

    /// <summary>
    /// 预检并持久化指定浏览器环境的基础信息与细粒度自定义指纹覆写，返回更新后的记录与最新环境列表。
    /// 保存前会使用完整 <see cref="FingerprintPersonaGenerator.ValidateKernelJson"/> 执行 C++ 规则镜像预检，
    /// 并通过可选 <paramref name="expectedUpdatedAt"/> 乐观并发令牌防止旧编辑草稿静默覆盖较新的 API/跨进程修改。
    /// </summary>
    /// <param name="profileId">
    /// 目标环境唯一标识。
    /// </param>
    /// <param name="draft">
    /// 包含最新基础字段与可选 <see cref="FingerprintOverrides"/> 的环境草稿。
    /// </param>
    /// <param name="kernelVersion">
    /// 可选当前已定位内核版本号（用于镜像预检）。
    /// </param>
    /// <param name="expectedUpdatedAt">
    /// 可选乐观并发版本令牌（原记录的 <see cref="BrowserProfile.UpdatedAt"/>）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 更新后的环境记录及刷新后的完整环境列表。
    /// </returns>
    public async Task<(BrowserProfile Updated, IReadOnlyList<BrowserProfile> Profiles)> UpdateProfileAsync(
        Guid profileId,
        ProfileDraft draft,
        string? kernelVersion = null,
        DateTimeOffset? expectedUpdatedAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var clean = draft.NormalizeAndValidate();

        using var opGuard = await _operationGate.AcquireAsync(profileId, cancellationToken).ConfigureAwait(false);
        var existing = await _profiles.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Profile '{profileId}' was not found.");

        if (expectedUpdatedAt.HasValue && existing.UpdatedAt != expectedUpdatedAt.Value)
        {
            throw new ProfileConcurrencyException(profileId, expectedUpdatedAt.Value, existing.UpdatedAt);
        }

        var candidateProfile = existing with
        {
            Name = clean.Name,
            GroupName = clean.GroupName,
            ProxyId = clean.ProxyId,
            Notes = clean.Notes,
            FingerprintOverrides = clean.FingerprintOverrides,
            StartupUrls = clean.StartupUrls,
            Bookmarks = clean.Bookmarks,
            ExtensionPaths = clean.ExtensionPaths,
        };

        var persona = FingerprintPersonaGenerator.Generate(candidateProfile, kernelVersion ?? string.Empty);
        var kernelJson = FingerprintPersonaGenerator.ToKernelJson(persona);
        if (!FingerprintPersonaGenerator.ValidateKernelJson(kernelJson, out var validationError))
        {
            throw new ArgumentException(validationError ?? "Custom fingerprint failed kernel validation.", nameof(draft));
        }

        var saved = await _profiles.UpdateAsync(profileId, clean, expectedUpdatedAt, cancellationToken).ConfigureAwait(false);
        var list = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
        DesktopLog.ProfileUpdated(_logger, saved.Id, saved.FingerprintOverrides is { IsEmpty: false });
        return (saved, list);
    }

    /// <summary>
    /// 在不修改数据库的前提下，实时生成并按内核规则预检候选自定义指纹覆写的最终生效人格摘要。
    /// </summary>
    /// <param name="profile">
    /// 目标浏览器环境。
    /// </param>
    /// <param name="form">
    /// 当前编辑中的表单状态。
    /// </param>
    /// <param name="kernelVersion">
    /// 可选当前内核版本号。
    /// </param>
    /// <returns>
    /// 通过校验时返回有效人格与 <see langword="null"/> 错误，否则返回 <see langword="null"/> 人格与具体错误信息。
    /// </returns>
    public static (FingerprintPersona? Persona, string? Error) PreviewEffectivePersona(
        BrowserProfile profile,
        FingerprintFormState form,
        string? kernelVersion = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(form);

        try
        {
            var overrides = form.BuildOverrides();
            var previewProfile = profile with
            {
                Name = string.IsNullOrWhiteSpace(form.Name) ? profile.Name : form.Name.Trim(),
                FingerprintOverrides = overrides,
            };
            var persona = FingerprintPersonaGenerator.Generate(previewProfile, kernelVersion ?? string.Empty);
            var json = FingerprintPersonaGenerator.ToKernelJson(persona);
            return FingerprintPersonaGenerator.ValidateKernelJson(json, out var err)
                ? (persona, null)
                : (null, err);
        }
        catch (ArgumentException ex)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// 安全删除指定浏览器环境：与启动流程共享按环境 ID 的互斥区，拦截运行中或启动中的环境，
    /// 删除数据库记录并同步清理本地 <c>profiles/&lt;guid&gt;/</c> 目录；若磁盘清理失败则明确回传错误供界面告警。
    /// </summary>
    /// <param name="profileId">
    /// 待删除的环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 删除状态、刷新后的环境列表以及可选磁盘清理告警。
    /// </returns>
    public async Task<ProfileDeleteResult> DeleteProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var result = await DeleteProfileCoreAsync(profileId, cancellationToken).ConfigureAwait(false);
        return result.Status == ProfileDeleteStatus.Deleted
            ? result with { UpdatedProfiles = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false) }
            : result;
    }

    /// <summary>
    /// 在互斥区内删除单个环境的记录与本地目录，不读取刷新后的列表。
    /// </summary>
    /// <param name="profileId">待删除的环境唯一标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>删除状态与可选磁盘清理告警。</returns>
    private async Task<ProfileDeleteResult> DeleteProfileCoreAsync(Guid profileId, CancellationToken cancellationToken)
    {
        using var opGuard = _operationGate.TryAcquire(profileId);
        if (opGuard is null)
        {
            return new ProfileDeleteResult(ProfileDeleteStatus.Launching);
        }

        if (_launcher.IsRunning(profileId))
        {
            return new ProfileDeleteResult(ProfileDeleteStatus.Running);
        }

        if (_launcher.IsLaunching(profileId))
        {
            return new ProfileDeleteResult(ProfileDeleteStatus.Launching);
        }

        using var lease = _leaseManager.TryAcquire(profileId);
        if (lease is null)
        {
            return new ProfileDeleteResult(ProfileDeleteStatus.Running);
        }

        var deleted = await _profiles.DeleteAsync(profileId, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            return new ProfileDeleteResult(ProfileDeleteStatus.NotFound);
        }

        string? diskCleanupError = null;
        try
        {
            _profileDataStore.DeleteProfileData(profileId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diskCleanupError = ex.Message;
            DesktopLog.ProfileDiskCleanupFailed(_logger, ex, profileId);
        }

        DesktopLog.ProfileDeleted(_logger, profileId);
        return new ProfileDeleteResult(ProfileDeleteStatus.Deleted, DiskCleanupError: diskCleanupError);
    }

    /// <summary>
    /// 针对已从数据库删除但本地隔离目录清理失败的环境，单独重试清理 <c>profiles/&lt;guid&gt;/</c> 磁盘目录。
    /// </summary>
    /// <param name="profileId">
    /// 待重试清理的环境唯一标识。
    /// </param>
    /// <returns>
    /// 清理成功返回 <see langword="null"/>；若环境仍在占用或磁盘清理再次失败则返回错误说明。
    /// </returns>
    public string? RetryProfileDiskCleanup(Guid profileId)
    {
        using var opGuard = _operationGate.TryAcquire(profileId);
        if (opGuard is null)
        {
            return "Profile operation is currently in progress.";
        }

        try
        {
            if (_launcher.IsRunning(profileId) || _launcher.IsLaunching(profileId))
            {
                return "Profile is currently running or launching.";
            }

            using var lease = _leaseManager.TryAcquire(profileId);
            if (lease is null)
            {
                return "Profile is currently active or locked by another Isles Browser process.";
            }

            _profileDataStore.DeleteProfileData(profileId);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DesktopLog.ProfileDiskCleanupFailed(_logger, ex, profileId);
            return ex.Message;
        }
    }

    /// <summary>
    /// 新增单条上游代理并返回最新代理池列表。
    /// </summary>
    /// <param name="draft">
    /// 代理创建草稿。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 新建的代理记录及最新列表。
    /// </returns>
    public async Task<(ProxyServer Created, IReadOnlyList<ProxyServer> Proxies)> CreateProxyAsync(
        ProxyDraft draft,
        CancellationToken cancellationToken = default)
    {
        var created = await _proxies.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
        var updated = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        DesktopLog.ProxyCreated(_logger, created.Id, created.Protocol);
        return (created, updated);
    }

    /// <summary>
    /// 从持久化存储读取当前直接绑定指定代理的全部环境标识（用于在打开删除确认弹窗前获取最新绑定范围）。
    /// </summary>
    /// <param name="proxyId">
    /// 代理唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 按稳定顺序排列的绑定环境唯一标识列表。
    /// </returns>
    public Task<IReadOnlyList<Guid>> GetBoundProfileIdsAsync(
        Guid proxyId,
        CancellationToken cancellationToken = default) =>
        _proxies.ListBoundProfileIdsAsync(proxyId, cancellationToken);

    /// <summary>
    /// 在单个写事务内核对目标代理当前绑定环境集合与确认快照完全一致后再执行删除；
    /// 若期间其他客户端变更了绑定则中止删除并返回最新绑定集合与工作区列表，供界面要求用户重新确认。
    /// </summary>
    /// <param name="proxyId">
    /// 代理唯一标识。
    /// </param>
    /// <param name="expectedBoundProfileIds">
    /// 用户在确认弹窗中所看到的绑定环境标识集合。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 包含执行状态、最新绑定集合及刷新后列表的 <see cref="ProxyDeleteResult"/>。
    /// </returns>
    public async Task<ProxyDeleteResult> DeleteProxyIfBindingsMatchAsync(
        Guid proxyId,
        IReadOnlyCollection<Guid> expectedBoundProfileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedBoundProfileIds);
        var check = await _proxies.DeleteIfBindingsMatchAsync(proxyId, expectedBoundProfileIds, cancellationToken).ConfigureAwait(false);
        var updatedProxies = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        var updatedProfiles = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
        if (check.Status == ProxyDeleteStatus.Deleted)
        {
            DesktopLog.ProxyDeleted(_logger, proxyId);
        }

        return new ProxyDeleteResult(check.Status, check.CurrentBoundProfileIds, updatedProxies, updatedProfiles);
    }

    /// <summary>
    /// 原子更新内核路径与出口 IP 查询地址并立即重新探测可用内核。
    /// </summary>
    /// <param name="kernelPath">
    /// 用户输入的内核路径。
    /// </param>
    /// <param name="ipLookupUrl">
    /// 用户输入的出口 IP 查询接口地址。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 探测到的内核元数据（未找到时为 <see langword="null"/>）。
    /// </returns>
    public async Task<KernelInfo?> SaveKernelAndLookupSettingsAsync(
        string? kernelPath,
        string ipLookupUrl,
        CancellationToken cancellationToken = default)
    {
        var saved = await _settingsStore.UpdateAsync(
            existing => existing with
            {
                KernelPath = kernelPath,
                IpLookupUrl = ipLookupUrl,
            },
            cancellationToken).ConfigureAwait(false);

        return _kernelLocator.Locate(saved.KernelPath);
    }

    /// <summary>
    /// 原子保存本地 CDP 与自动化控制 API 配置，并在不重启桌面端的情况下动态启停本地回环 API 服务。
    /// </summary>
    /// <param name="enableRemoteDebugging">
    /// 启动环境时是否默认开启仅绑定 <c>127.0.0.1</c> 的本地 CDP 调试接口。
    /// </param>
    /// <param name="enableAutomationApi">
    /// 是否开启本地回环认证自动化 HTTP API 服务。
    /// </param>
    /// <param name="automationApiPort">
    /// 期望监听回环端口（<c>0</c> 表示自动分配，<c>1..65535</c> 表示显式端口）。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 生效后的本地自动化 API 基础地址；停用时为 <see langword="null"/>。
    /// </returns>
    public async Task<string?> SaveAutomationSettingsAsync(
        bool enableRemoteDebugging,
        bool enableAutomationApi,
        int automationApiPort,
        CancellationToken cancellationToken = default)
    {
        if (automationApiPort is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(
                nameof(automationApiPort),
                automationApiPort,
                "Automation API port must be between 0 and 65535.");
        }

        string? resultingBaseUrl = null;
        if (_automationApiHost is not null)
        {
            var wasRunning = _automationApiHost.IsRunning;
            var previousPort = _automationApiHost.ListeningPort ?? 0;

            if (!enableAutomationApi)
            {
                await _automationApiHost.StopAsync(cancellationToken).ConfigureAwait(false);
                resultingBaseUrl = null;
            }
            else if (wasRunning && (automationApiPort == 0 || previousPort == automationApiPort))
            {
                resultingBaseUrl = _automationApiHost.BaseUrl;
            }
            else
            {
                await _automationApiHost.StopAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var discovery = await _automationApiHost.StartAsync(
                        automationApiPort,
                        mode: "desktop",
                        writeDiscoveryFile: true,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    resultingBaseUrl = discovery.BaseUrl;
                }
                catch
                {
                    // 端口绑定或发布冲突时尽力恢复原监听状态，绝不将不可用端口持久化落盘。
                    if (wasRunning && previousPort > 0)
                    {
                        try
                        {
                            await _automationApiHost.StartAsync(
                                previousPort,
                                mode: "desktop",
                                writeDiscoveryFile: true,
                                cancellationToken: CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception restoreEx) when (restoreEx is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
                        {
                            DesktopLog.AutomationApiFailed(_logger, restoreEx);
                        }
                    }

                    throw;
                }
            }
        }

        await _settingsStore.UpdateAsync(
            existing => existing with
            {
                EnableRemoteDebugging = enableRemoteDebugging,
                EnableAutomationApi = enableAutomationApi,
                AutomationApiPort = automationApiPort,
            },
            cancellationToken).ConfigureAwait(false);

        return resultingBaseUrl;
    }

    /// <summary>
    /// 原子持久化深浅主题偏好，磁盘写盘失败时记录告警不阻断 UI。
    /// </summary>
    /// <param name="isDark">
    /// 是否启用深色主题。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 持久化完成后的异步任务。
    /// </returns>
    public async Task PersistThemeAsync(bool isDark, CancellationToken cancellationToken = default)
    {
        try
        {
            await _settingsStore.UpdateAsync(
                current => current with { PreferDarkTheme = isDark },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DesktopLog.PersistThemeFailed(_logger, ex);
        }
    }

    /// <summary>
    /// 原子持久化界面语言偏好，磁盘写盘失败时记录告警不阻断 UI。
    /// </summary>
    /// <param name="languagePreference">
    /// 归一化后的语言偏好代码。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 持久化完成后的异步任务。
    /// </returns>
    public async Task PersistLanguageAsync(string languagePreference, CancellationToken cancellationToken = default)
    {
        try
        {
            await _settingsStore.UpdateAsync(
                current => current with { Language = languagePreference },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DesktopLog.PersistLanguageFailed(_logger, ex);
        }
    }

    /// <summary>
    /// 原子持久化“关闭窗口时最小化到系统托盘”偏好，磁盘写盘失败时记录告警不阻断 UI。
    /// </summary>
    /// <param name="minimizeToTrayOnClose">是否启用关闭时最小化到托盘。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>持久化完成后的异步任务。</returns>
    public async Task PersistMinimizeToTrayAsync(bool minimizeToTrayOnClose, CancellationToken cancellationToken = default)
    {
        try
        {
            await _settingsStore.UpdateAsync(
                current => current with { MinimizeToTrayOnClose = minimizeToTrayOnClose },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DesktopLog.PersistTrayPreferenceFailed(_logger, ex);
        }
    }

    /// <summary>
    /// 批量解析并导入多行代理文本。
    /// </summary>
    /// <param name="rawLines">
    /// 多行代理输入文本。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 导入统计结果与刷新后的代理列表。
    /// </returns>
    public async Task<(BatchProxyImportOutcome Outcome, IReadOnlyList<ProxyServer> Proxies)> ImportBatchProxiesAsync(
        string rawLines,
        CancellationToken cancellationToken = default)
    {
        var outcome = await _transferService.ImportProxiesFromTextAsync(rawLines, cancellationToken).ConfigureAwait(false);
        var updatedProxies = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        return (outcome, updatedProxies);
    }

    /// <summary>
    /// 导出工作区加密备份并通过临时文件原子写入目标路径（拒绝覆盖已有目录；目标文件已存在时须由用户明确同意才覆盖）。
    /// </summary>
    /// <param name="filePath">
    /// 目标备份文件绝对路径。
    /// </param>
    /// <param name="passphrase">
    /// 加密口令。
    /// </param>
    /// <param name="includeProxyPasswords">
    /// 是否包含已解密的代理密码。
    /// </param>
    /// <param name="overwriteExisting">
    /// 用户是否已同意覆盖同名文件。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 本次写入的备份包内环境数与代理数；目标文件已存在而用户尚未同意覆盖时不写入任何内容并返回 <see langword="null"/>。
    /// </returns>
    public async Task<(int ProfileCount, int ProxyCount)?> ExportBackupToFileAsync(
        string filePath,
        string passphrase,
        bool includeProxyPasswords,
        bool overwriteExisting = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (Directory.Exists(filePath))
        {
            throw new ArgumentException("Backup target path points to an existing directory.", nameof(filePath));
        }

        if (!overwriteExisting && File.Exists(filePath))
        {
            return null;
        }

        var archiveJson = await _transferService.ExportEncryptedBackupAsync(passphrase, includeProxyPasswords, cancellationToken).ConfigureAwait(false);

        // 在触碰目标文件之前先核验最终密文归档可被本机 Decrypt 无损解回并取得准确统计，绝不在超限或异常时覆盖已有备份。
        var verified = BackupArchiveCrypto.Decrypt(archiveJson, passphrase);

        var parentDir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, archiveJson, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, filePath, overwriteExisting);
        }
        catch (IOException) when (!overwriteExisting && File.Exists(filePath))
        {
            // 导出期间别的程序写入了同名文件：同样交给用户决定，不替用户覆盖。
            File.Delete(tempPath);
            return null;
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            throw;
        }

        return (verified.Profiles.Count, verified.Proxies.Count);
    }

    /// <summary>
    /// 从磁盘读取加密备份文件并原子导入至本机 SQLite；先校验文件大小上限防 OOM，提交成功后若刷新列表发生异常则保留已提交结果并返回告警，避免用户误判失败后重复导入。
    /// </summary>
    /// <param name="filePath">
    /// 备份文件路径。
    /// </param>
    /// <param name="passphrase">
    /// 解密口令。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 包含已提交统计与可选刷新告警的结果对象。
    /// </returns>
    public async Task<WorkspaceImportOutcome> ImportBackupFromFileAsync(
        string filePath,
        string passphrase,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fileInfo = new FileInfo(filePath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("Backup file was not found.", filePath);
        }

        if (fileInfo.Length > BackupArchiveCrypto.MaxArchiveBytes)
        {
            throw new FormatException($"Backup file exceeds maximum supported size ({BackupArchiveCrypto.MaxArchiveBytes} bytes).");
        }

        var archiveJson = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
        var result = await _transferService.ImportEncryptedBackupAsync(archiveJson, passphrase, cancellationToken).ConfigureAwait(false);

        try
        {
            var updatedProfiles = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
            var updatedProxies = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
            return new WorkspaceImportOutcome(result, updatedProfiles, updatedProxies);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DesktopLog.RefreshListsFailed(_logger, ex);
            return new WorkspaceImportOutcome(result, null, null, ex.Message);
        }
    }

    /// <summary>
    /// 在按环境 ID 的互斥区内复核环境记录仍存在，随后读取最新设置并拉起指定浏览器环境（杜绝启动与删除竞态重建已删目录）。
    /// </summary>
    /// <param name="profile">
    /// 目标环境元数据。
    /// </param>
    /// <param name="kernel">
    /// 已定位的内核信息。
    /// </param>
    /// <param name="initialUrl">
    /// 可选初始打开页面地址。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 启动结果对象。
    /// </returns>
    public async Task<ProfileLaunchResult> LaunchProfileAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        string? initialUrl = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        using var opGuard = await _operationGate.AcquireAsync(profile.Id, cancellationToken).ConfigureAwait(false);
        var latest = await _profiles.GetByIdAsync(profile.Id, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new ProfileLaunchResult(false, null, "Profile no longer exists.");
        }

        var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        latest = await _profiles.GetByIdAsync(profile.Id, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new ProfileLaunchResult(false, null, "Profile no longer exists.");
        }

        var options = new ProfileLaunchOptions(
            InitialUrl: initialUrl,
            EnableRemoteDebugging: settings.EnableRemoteDebugging);
        return await _launcher.LaunchAsync(latest, kernel, settings, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在按环境 ID 的互斥区内复核环境记录仍存在，并使用调用方指定的完整 <see cref="ProfileLaunchOptions"/>
    /// （如 Agent 受控出网模式或浏览器内置侧边栏扩展）启动隔离浏览器环境。
    /// </summary>
    /// <param name="profile">目标浏览器环境。</param>
    /// <param name="kernel">已定位的 Chromium 内核信息。</param>
    /// <param name="options">完整启动选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>启动结果。</returns>
    public async Task<ProfileLaunchResult> LaunchProfileWithOptionsAsync(
        BrowserProfile profile,
        KernelInfo kernel,
        ProfileLaunchOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        using var opGuard = await _operationGate.AcquireAsync(profile.Id, cancellationToken).ConfigureAwait(false);
        var latest = await _profiles.GetByIdAsync(profile.Id, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new ProfileLaunchResult(false, null, "Profile no longer exists.");
        }

        var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        latest = await _profiles.GetByIdAsync(profile.Id, cancellationToken).ConfigureAwait(false);
        if (latest is null)
        {
            return new ProfileLaunchResult(false, null, "Profile no longer exists.");
        }

        return await _launcher.LaunchAsync(latest, kernel, settings, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 停止运行中的单个浏览器环境。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 确认停止返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    public Task<bool> StopProfileAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        _launcher.StopAsync(profileId, cancellationToken);

    /// <summary>
    /// 停止运行中的单个浏览器环境，并返回区分“已停止 / 未运行 / 停机失败”的详细状态结果。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="cancellationToken">
    /// 取消令牌。
    /// </param>
    /// <returns>
    /// 详细停机结果枚举值。
    /// </returns>
    public Task<ProfileStopOutcome> StopProfileWithOutcomeAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        _launcher.StopWithOutcomeAsync(profileId, expectedSessionId: null, cancellationToken);

    /// <summary>
    /// 克隆指定浏览器环境（生成全新 <see cref="Guid"/>，若原环境设置了显式微扰种子则自动重摇，避免克隆体产生相同指纹噪声）。
    /// </summary>
    /// <param name="profileId">源环境唯一标识。</param>
    /// <param name="newName">可选新环境显示名称（留空自动追加 <c>(Copy)</c> 后缀）。</param>
    /// <param name="includeProxy">是否沿用源环境代理。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新建克隆环境记录与刷新后的环境列表。</returns>
    public async Task<(BrowserProfile Cloned, IReadOnlyList<BrowserProfile> Profiles)> CloneProfileAsync(
        Guid profileId,
        string? newName = null,
        bool includeProxy = true,
        CancellationToken cancellationToken = default)
    {
        using var opGuard = await _operationGate.AcquireAsync(profileId, cancellationToken).ConfigureAwait(false);
        var source = await _profiles.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Profile '{profileId}' was not found.");

        var cloneOverrides = source.FingerprintOverrides;
        if (cloneOverrides is not null &&
            (cloneOverrides.CanvasSeed.HasValue || cloneOverrides.ClientRectsSeed.HasValue || cloneOverrides.AudioSeed.HasValue))
        {
            Span<byte> bytes = stackalloc byte[12];
            RandomNumberGenerator.Fill(bytes);
            cloneOverrides = cloneOverrides with
            {
                CanvasSeed = cloneOverrides.CanvasSeed.HasValue ? BitConverter.ToInt32(bytes[..4]) : null,
                ClientRectsSeed = cloneOverrides.ClientRectsSeed.HasValue ? BitConverter.ToInt32(bytes[4..8]) : null,
                AudioSeed = cloneOverrides.AudioSeed.HasValue ? BitConverter.ToInt32(bytes[8..12]) : null,
            };
        }

        var cloneName = string.IsNullOrWhiteSpace(newName) ? $"{source.Name} (Copy)" : newName.Trim();
        var draft = new ProfileDraft(
            cloneName,
            source.GroupName,
            includeProxy ? source.ProxyId : null,
            source.Notes,
            cloneOverrides,
            source.StartupUrls,
            source.Bookmarks,
            source.ExtensionPaths);
        var cloned = await _profiles.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
        var updated = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
        DesktopLog.ProfileCloned(_logger, source.Id, cloned.Id);
        return (cloned, updated);
    }

    /// <summary>
    /// 列出全部已保存的环境与指纹预设模板。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>模板只读列表。</returns>
    public Task<IReadOnlyList<ProfileTemplate>> ListTemplatesAsync(CancellationToken cancellationToken = default) =>
        _templates is null
            ? Task.FromResult<IReadOnlyList<ProfileTemplate>>([])
            : _templates.ListAsync(cancellationToken);

    /// <summary>
    /// 创建环境与指纹预设模板并返回刷新后的模板列表。
    /// </summary>
    /// <param name="draft">模板草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新建模板及最新模板列表。</returns>
    public async Task<(ProfileTemplate Created, IReadOnlyList<ProfileTemplate> Templates)> CreateTemplateAsync(
        ProfileTemplateDraft draft,
        CancellationToken cancellationToken = default)
    {
        if (_templates is null)
        {
            throw new InvalidOperationException("Profile template repository is not configured.");
        }

        var created = await _templates.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
        var updated = await _templates.ListAsync(cancellationToken).ConfigureAwait(false);
        return (created, updated);
    }

    /// <summary>
    /// 删除指定环境预设模板并返回刷新后的模板列表。
    /// </summary>
    /// <param name="templateId">模板标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>最新模板列表。</returns>
    public async Task<IReadOnlyList<ProfileTemplate>> DeleteTemplateAsync(
        Guid templateId,
        CancellationToken cancellationToken = default)
    {
        if (_templates is null)
        {
            return [];
        }

        await _templates.DeleteAsync(templateId, cancellationToken).ConfigureAwait(false);
        return await _templates.ListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 批量原子换绑多个环境的上游代理并返回刷新后的环境列表。
    /// </summary>
    /// <param name="profileIds">待更新的环境标识集合。</param>
    /// <param name="proxyId">目标代理标识（<see langword="null"/> 表示切回直连）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>实际更新行数及刷新后的环境列表。</returns>
    public async Task<(int UpdatedCount, IReadOnlyList<BrowserProfile> Profiles)> BulkUpdateProxyAsync(
        IReadOnlyCollection<Guid> profileIds,
        Guid? proxyId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        using var opGuard = await _operationGate.AcquireManyAsync(profileIds, cancellationToken).ConfigureAwait(false);
        var count = await _profiles.BulkUpdateProxyAsync(profileIds, proxyId, cancellationToken).ConfigureAwait(false);
        var updated = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
        return (count, updated);
    }

    /// <summary>
    /// 批量原子修改多个环境的分组名并返回刷新后的环境列表。
    /// </summary>
    /// <param name="profileIds">待更新的环境标识集合。</param>
    /// <param name="groupName">目标分组名（留空表示清除分组）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>实际更新行数及刷新后的环境列表。</returns>
    public async Task<(int UpdatedCount, IReadOnlyList<BrowserProfile> Profiles)> BulkUpdateGroupAsync(
        IReadOnlyCollection<Guid> profileIds,
        string? groupName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        using var opGuard = await _operationGate.AcquireManyAsync(profileIds, cancellationToken).ConfigureAwait(false);
        var count = await _profiles.BulkUpdateGroupAsync(profileIds, groupName, cancellationToken).ConfigureAwait(false);
        var updated = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
        return (count, updated);
    }

    /// <summary>
    /// 按错峰间隔顺序批量启动选中的未运行浏览器环境。
    /// </summary>
    /// <param name="profiles">待启动的环境列表。</param>
    /// <param name="kernel">已定位内核信息。</param>
    /// <param name="staggerDelayMs">相邻两个环境启动之间的错峰间隔毫秒数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功、失败、因已在运行跳过的数量，以及成功者中出口信息没查全的数量。</returns>
    public async Task<(int Succeeded, int Failed, int Skipped, int Warned)> BulkLaunchProfilesAsync(
        IReadOnlyList<BrowserProfile> profiles,
        KernelInfo kernel,
        int staggerDelayMs = 400,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(kernel);

        var succeeded = 0;
        var failed = 0;
        var skipped = 0;
        var warned = 0;
        var delay = Math.Clamp(staggerDelayMs, 0, 5000);
        var firstAttempted = false;

        foreach (var profile in profiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_launcher.IsRunning(profile.Id) || _launcher.IsLaunching(profile.Id))
            {
                skipped++;
                continue;
            }

            if (firstAttempted && delay > 0)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            firstAttempted = true;
            var res = await LaunchProfileAsync(profile, kernel, initialUrl: null, cancellationToken).ConfigureAwait(false);
            if (res.Succeeded)
            {
                succeeded++;
                if (res.Session?.StartupWarning is not null)
                {
                    warned++;
                }
            }
            else
            {
                failed++;
            }
        }

        return (succeeded, failed, skipped, warned);
    }

    /// <summary>
    /// 批量停止选中的运行中浏览器环境。
    /// </summary>
    /// <param name="profileIds">环境标识集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>已停止数量与失败数量。</returns>
    public async Task<(int Stopped, int Failed)> BulkStopProfilesAsync(
        IReadOnlyCollection<Guid> profileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var stopped = 0;
        var failed = 0;
        foreach (var id in profileIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await _launcher.StopWithOutcomeAsync(id, expectedSessionId: null, cancellationToken).ConfigureAwait(false);
            if (outcome == ProfileStopOutcome.Stopped)
            {
                stopped++;
            }
            else if (outcome == ProfileStopOutcome.Failed)
            {
                failed++;
            }
        }

        return (stopped, failed);
    }

    /// <summary>
    /// 批量安全删除选中的已停止环境（自动跳过运行中或启动中环境并同步清理隔离磁盘目录）；单个环境失败不影响其余环境。
    /// </summary>
    /// <param name="profileIds">环境标识集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>逐个环境的处理结果。</returns>
    public async Task<BulkProfileDeleteResult> BulkDeleteProfilesAsync(
        IReadOnlyCollection<Guid> profileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profileIds);
        var deleted = 0;
        var skipped = 0;
        var failures = new Dictionary<Guid, string>();
        var diskCleanupErrors = new Dictionary<Guid, string>();

        foreach (var id in profileIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var res = await DeleteProfileCoreAsync(id, cancellationToken).ConfigureAwait(false);
                if (res.Status is ProfileDeleteStatus.Running or ProfileDeleteStatus.Launching)
                {
                    skipped++;
                    continue;
                }

                // 已被其他操作删掉的环境与刚删除的一样：结果就是用户想要的。
                deleted++;
                if (res.DiskCleanupError is not null)
                {
                    diskCleanupErrors[id] = res.DiskCleanupError;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                DesktopLog.BulkOperationFailed(_logger, ex);
                failures[id] = ex.Message;
            }
        }

        return new BulkProfileDeleteResult(deleted, skipped, failures, diskCleanupErrors);
    }

    /// <summary>
    /// 对单条上游代理执行连通性与出口延迟检测并刷新代理池列表。
    /// </summary>
    /// <param name="proxyId">代理唯一标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>健康检查结果与刷新后的代理列表。</returns>
    public async Task<(ProxyHealthCheckResult Result, IReadOnlyList<ProxyServer> Proxies)> CheckProxyHealthAsync(
        Guid proxyId,
        CancellationToken cancellationToken = default)
    {
        if (_proxyHealthChecker is null)
        {
            throw new InvalidOperationException("Proxy health checker is not configured.");
        }

        var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var result = await _proxyHealthChecker.CheckAsync(proxyId, settings.IpLookupUrl, cancellationToken).ConfigureAwait(false);
        var updated = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        return (result, updated);
    }

    /// <summary>
    /// 并发批量检测全部上游代理的连通性与出口延迟，并刷新代理池列表。
    /// </summary>
    /// <param name="maxConcurrency">最大并发度。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>全部检测结果与刷新后的代理列表。</returns>
    public async Task<(IReadOnlyList<ProxyHealthCheckResult> Results, IReadOnlyList<ProxyServer> Proxies)> CheckAllProxiesHealthAsync(
        int maxConcurrency = 4,
        CancellationToken cancellationToken = default)
    {
        if (_proxyHealthChecker is null)
        {
            throw new InvalidOperationException("Proxy health checker is not configured.");
        }

        var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var current = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        var results = await _proxyHealthChecker.CheckManyAsync(
            current.Select(p => p.Id).ToList(),
            settings.IpLookupUrl,
            maxConcurrency,
            cancellationToken).ConfigureAwait(false);
        var updated = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
        return (results, updated);
    }

    /// <summary>
    /// 按指定布局模式一键排布当前运行中的受管浏览器窗口。
    /// </summary>
    /// <param name="mode">排布模式。</param>
    /// <param name="preferredColumns">可选指定列数。</param>
    /// <param name="profileIds">可选限定的环境 ID 集合。</param>
    /// <returns>排布执行结果摘要。</returns>
    public WindowArrangeResult ArrangeRunningWindows(
        WindowLayoutMode mode = WindowLayoutMode.Grid,
        int? preferredColumns = null,
        IReadOnlyCollection<Guid>? profileIds = null)
    {
        if (_windowLayoutService is null)
        {
            return new WindowArrangeResult(0, 0, mode, 0, 0);
        }

        return _windowLayoutService.ArrangeRunningWindows(mode, preferredColumns, profileIds);
    }

    /// <summary>
    /// 获取多窗口受控 CDP 同步器的当前运行状态快照。
    /// </summary>
    /// <returns>同步状态。</returns>
    public WindowSyncStatus GetWindowSyncStatus() =>
        _windowSynchronizer?.GetStatus() ?? new WindowSyncStatus(false, null, [], 0, 20, 120, null);

    /// <summary>
    /// 启动受控 CDP 多窗口同步器（主控窗口操作自动附带 CSPRNG 拟人抖动同步至从属窗口）。
    /// </summary>
    /// <param name="masterProfileId">主控运行中环境标识。</param>
    /// <param name="followerProfileIds">从属环境标识列表。</param>
    /// <param name="jitterMinMs">拟人随机延迟下限（毫秒）。</param>
    /// <param name="jitterMaxMs">拟人随机延迟上限（毫秒）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>启动后的同步状态。</returns>
    public Task<WindowSyncStatus> StartWindowSyncAsync(
        Guid masterProfileId,
        IReadOnlyList<Guid> followerProfileIds,
        int jitterMinMs = 20,
        int jitterMaxMs = 120,
        CancellationToken cancellationToken = default)
    {
        if (_windowSynchronizer is null)
        {
            throw new InvalidOperationException("Controlled CDP window synchronizer is not configured.");
        }

        return _windowSynchronizer.StartAsync(masterProfileId, followerProfileIds, jitterMinMs, jitterMaxMs, cancellationToken);
    }

    /// <summary>
    /// 停止受控 CDP 多窗口同步器。
    /// </summary>
    /// <returns>停机后的同步状态。</returns>
    public async Task<WindowSyncStatus> StopWindowSyncAsync()
    {
        if (_windowSynchronizer is not null)
        {
            await _windowSynchronizer.StopAsync().ConfigureAwait(false);
        }

        return GetWindowSyncStatus();
    }

    /// <summary>
    /// 启动轻量级本机定时自动化任务后台轮询器（幂等；仅在桌面主界面挂载后激活）。
    /// </summary>
    public void StartAutomationScheduler() => _automationScheduler?.Start();

    /// <summary>
    /// 扫描本地 <c>artifacts/</c> 目录返回最近的自动化脚本与批量执行回执历史。
    /// </summary>
    /// <param name="maxCount">最多返回的回执条数。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按时间倒序排列的运行回执列表。</returns>
    public Task<IReadOnlyList<AutomationRunRecord>> ListAutomationRunsAsync(
        int maxCount = 50,
        CancellationToken cancellationToken = default) =>
        _automationReceipts is null
            ? Task.FromResult<IReadOnlyList<AutomationRunRecord>>([])
            : _automationReceipts.ListRecentRunsAsync(maxCount, cancellationToken);

    /// <summary>
    /// 列出全部本地自动化定时任务定义。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>定时任务只读列表。</returns>
    public Task<IReadOnlyList<AutomationSchedule>> ListAutomationSchedulesAsync(CancellationToken cancellationToken = default) =>
        _automationSchedules is null
            ? Task.FromResult<IReadOnlyList<AutomationSchedule>>([])
            : _automationSchedules.ListAsync(cancellationToken);

    /// <summary>
    /// 创建一条本地自动化定时任务并返回刷新后的列表。
    /// </summary>
    /// <param name="draft">定时任务草稿。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新建任务与最新列表。</returns>
    public async Task<(AutomationSchedule Created, IReadOnlyList<AutomationSchedule> Schedules)> CreateAutomationScheduleAsync(
        AutomationScheduleDraft draft,
        CancellationToken cancellationToken = default)
    {
        if (_automationSchedules is null)
        {
            throw new InvalidOperationException("Automation schedule repository is not configured.");
        }

        var created = await _automationSchedules.CreateAsync(draft, cancellationToken).ConfigureAwait(false);
        var updated = await _automationSchedules.ListAsync(cancellationToken).ConfigureAwait(false);
        return (created, updated);
    }

    /// <summary>
    /// 启用或暂停指定自动化定时任务并返回刷新后的列表。
    /// </summary>
    /// <param name="scheduleId">定时任务标识。</param>
    /// <param name="enabled">目标启用状态。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>最新定时任务列表。</returns>
    public async Task<IReadOnlyList<AutomationSchedule>> ToggleAutomationScheduleAsync(
        Guid scheduleId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (_automationSchedules is null)
        {
            return [];
        }

        var existing = await _automationSchedules.GetByIdAsync(scheduleId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Automation schedule '{scheduleId}' was not found.");
        var draft = new AutomationScheduleDraft(
            existing.Name,
            existing.ScriptPath,
            existing.TargetProfileId,
            existing.TargetGroupName,
            existing.IntervalMinutes,
            existing.Headless,
            enabled);
        await _automationSchedules.UpdateAsync(scheduleId, draft, cancellationToken).ConfigureAwait(false);
        return await _automationSchedules.ListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 删除指定自动化定时任务并返回刷新后的列表。
    /// </summary>
    /// <param name="scheduleId">定时任务标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>最新定时任务列表。</returns>
    public async Task<IReadOnlyList<AutomationSchedule>> DeleteAutomationScheduleAsync(
        Guid scheduleId,
        CancellationToken cancellationToken = default)
    {
        if (_automationSchedules is null)
        {
            return [];
        }

        await _automationSchedules.DeleteAsync(scheduleId, cancellationToken).ConfigureAwait(false);
        return await _automationSchedules.ListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 立即对单个指定环境执行自动化脚本（支持从运行历史一键重跑）。
    /// </summary>
    /// <param name="scriptPath">目标脚本绝对路径。</param>
    /// <param name="profileId">目标环境唯一标识。</param>
    /// <param name="headless">是否无头运行。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功标记、退出码与摘要。</returns>
    public async Task<(bool Succeeded, int ExitCode, string Summary)> RunAutomationScriptAsync(
        string scriptPath,
        Guid profileId,
        bool headless = false,
        CancellationToken cancellationToken = default)
    {
        if (_automationTaskRunner is null && _automationScheduler is null)
        {
            throw new InvalidOperationException("Automation task runner is not configured.");
        }

        return _automationScheduler is not null
            ? await _automationScheduler
                .RunScriptForProfileAsync(scriptPath, profileId, headless, cancellationToken)
                .ConfigureAwait(false)
            : await _automationTaskRunner!
                .RunScriptForProfileAsync(scriptPath, profileId, headless, cancellationToken)
                .ConfigureAwait(false);
    }

    /// <summary>
    /// 立即触发执行指定定时任务（与定时轮询共享单飞闸门与停机追踪）。
    /// </summary>
    /// <param name="scheduleId">定时任务标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功标记、退出码与摘要。</returns>
    public async Task<(bool Succeeded, int ExitCode, string Summary)> RunAutomationScheduleNowAsync(
        Guid scheduleId,
        CancellationToken cancellationToken = default)
    {
        if (_automationSchedules is null || (_automationTaskRunner is null && _automationScheduler is null))
        {
            throw new InvalidOperationException("Automation task runner is not configured.");
        }

        var schedule = await _automationSchedules.GetByIdAsync(scheduleId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Automation schedule '{scheduleId}' was not found.");
        return _automationScheduler is not null
            ? await _automationScheduler.RunScheduleNowAsync(schedule, cancellationToken).ConfigureAwait(false)
            : await _automationTaskRunner!.RunScheduleAsync(schedule, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在客户端主窗口关闭时，限时优雅关闭定时调度器与在途手动脚本、多窗口同步器、自动化 API、全部受管浏览器窗口及本地代理中继。
    /// </summary>
    /// <returns>
    /// 全部受管会话停止（或超时收尾）后的异步任务。
    /// </returns>
    public async Task ShutdownAllSessionsAsync()
    {
        using var cts = new CancellationTokenSource(ShutdownTimeout);
        if (_automationScheduler is not null)
        {
            await RunShutdownStepAsync(ct => _automationScheduler.StopAsync(ct), cts.Token).ConfigureAwait(false);
        }

        if (_windowSynchronizer is not null)
        {
            await RunShutdownStepAsync(ct => _windowSynchronizer.StopAsync().WaitAsync(ct), cts.Token).ConfigureAwait(false);
        }

        if (_automationApiHost is not null)
        {
            await RunShutdownStepAsync(ct => _automationApiHost.StopAsync(ct), cts.Token).ConfigureAwait(false);
        }

        await RunShutdownStepAsync(ct => _launcher.StopAllAsync(ct), cts.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// 执行一个停机步骤；超时或失败只记录日志，保证后面的步骤（尤其是停止浏览器会话）仍会执行。
    /// </summary>
    /// <param name="step">停机步骤。</param>
    /// <param name="sharedToken">全部步骤共用的总时限令牌。</param>
    /// <returns>该步骤结束后的异步任务。</returns>
    private async Task RunShutdownStepAsync(Func<CancellationToken, Task> step, CancellationToken sharedToken)
    {
        // 前面的步骤已用完总时限时，再单独给这一步一点时间。
        using var graceCts = sharedToken.IsCancellationRequested ? new CancellationTokenSource(ShutdownGracePeriod) : null;
        try
        {
            await step(graceCts?.Token ?? sharedToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            DesktopLog.ShutdownTimedOut(_logger);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DesktopLog.ShutdownError(_logger, ex);
        }
    }
}

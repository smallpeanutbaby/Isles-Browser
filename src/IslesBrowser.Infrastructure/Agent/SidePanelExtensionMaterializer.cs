using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Storage;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 浏览器内零侵入 MV3 Side Panel 扩展（形态 2）的会话级隔离物化器与连接归属校验器：
/// <list type="bullet">
/// <item><description>每次启用均校验静态扩展清单零指纹表面约束，再物化到 <c>&lt;dataDir&gt;\profiles\&lt;profileId&gt;\runtime-sidepanel\&lt;sessionId&gt;\</c>。</description></item>
/// <item><description>为每条会话生成独立 <c>session-config.json</c>（含绑定 <c>ProfileId + SessionId + PipeName + ConnectionNonce</c>、随浏览器会话失效的 <c>Audience=SidePanel</c> HMAC 能力令牌）。</description></item>
/// <item><description>校验命名管道对端由操作系统内核报告的真实客户端 PID，并沿 Windows 进程快照核验其父进程谱系确属目标 Profile 的 Chromium 主进程（防跨 Profile 令牌盗用）。</description></item>
/// </list>
/// 这些校验挡住其他用户与其他环境的连接，但挡不住以同一 Windows 用户身份运行的恶意程序：它能读取会话配置，也能伪造父进程。
/// </summary>
public sealed partial class SidePanelExtensionMaterializer : ISidePanelSessionProvisioner
{
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int ErrorNoMoreFiles = 18;
    private const int MaxAncestryDepth = 16;
    private const string RuntimeDirectoryName = "runtime-sidepanel";

    private static readonly string[] RequiredAssetFiles =
    [
        "manifest.json",
        "background.js",
        "sidepanel.html",
        "sidepanel.css",
        "sidepanel.js",
    ];

    private readonly AppPaths _paths;
    private readonly IAgentCapabilityAuthority _capabilityAuthority;
    private readonly string _hostNonce;
    private readonly string _ownerId;
    private readonly string _pipeName;
    private readonly string? _sourceExtensionDirectoryOverride;
    private readonly Func<int, long> _processStartTicksReader;
    private readonly Func<int, int, long, bool> _ancestryVerifier;
    private readonly IAgentAuditSink? _auditSink;
    private readonly Func<string>? _language;
    private readonly DateTime _createdAtUtc = DateTime.UtcNow;
    private readonly ConcurrentDictionary<Guid, SidePanelSessionRecord> _sessions = new();

    /// <summary>
    /// 初始化 Side Panel 会话物化与身份校验器。
    /// </summary>
    /// <param name="paths">本地数据目录路径。</param>
    /// <param name="capabilityAuthority">宿主 HMAC 能力令牌签发与验签机构。</param>
    /// <param name="hostNonce">宿主实例唯一 Nonce。</param>
    /// <param name="ownerId">宿主归属标识。</param>
    /// <param name="pipeName">宿主监听的命名管道名（须以 <c>isles-sidepanel-</c> 开头）。</param>
    /// <param name="sourceExtensionDirectoryOverride">可选静态扩展源码目录覆盖（供单元测试指定）。</param>
    /// <param name="processStartTicksReader">可选进程启动时间读取委托（供单元测试注入）。</param>
    /// <param name="ancestryVerifier">可选进程谱系核验委托（参数：<c>clientPid, expectedBrowserPid, expectedBrowserStartTicks</c>）。</param>
    /// <param name="auditSink">可选脱敏审计接收器（记录受限 ACL 设置告警）。</param>
    /// <param name="language">可选读取应用界面语言代码的委托；未提供时侧边栏跟随浏览器语言。</param>
    public SidePanelExtensionMaterializer(
        AppPaths paths,
        IAgentCapabilityAuthority capabilityAuthority,
        string hostNonce,
        string ownerId,
        string pipeName,
        string? sourceExtensionDirectoryOverride = null,
        Func<int, long>? processStartTicksReader = null,
        Func<int, int, long, bool>? ancestryVerifier = null,
        IAgentAuditSink? auditSink = null,
        Func<string>? language = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _capabilityAuthority = capabilityAuthority ?? throw new ArgumentNullException(nameof(capabilityAuthority));
        ArgumentException.ThrowIfNullOrWhiteSpace(hostNonce);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _hostNonce = hostNonce;
        _ownerId = ownerId;
        _pipeName = pipeName;
        _sourceExtensionDirectoryOverride = sourceExtensionDirectoryOverride;
        _processStartTicksReader = processStartTicksReader ?? ReadProcessStartTicks;
        _ancestryVerifier = ancestryVerifier ?? VerifyWindowsProcessAncestry;
        _auditSink = auditSink;
        _language = language;
    }

    /// <summary>获取当前宿主归属标识。</summary>
    public string OwnerId => _ownerId;

    /// <summary>获取当前宿主监听的命名管道名。</summary>
    public string PipeName => _pipeName;

    /// <summary>按会话 ID 查询已登记的 Side Panel 会话绑定记录。</summary>
    /// <param name="sessionId">会话 ID。</param>
    /// <returns>会话绑定记录或 <see langword="null"/>。</returns>
    public SidePanelSessionRecord? TryGetSession(Guid sessionId) =>
        _sessions.TryGetValue(sessionId, out var rec) ? rec : null;

    /// <inheritdoc />
    public string? ProvisionSessionExtension(Guid profileId, Guid sessionId, string? relayIdentity, long sessionGeneration = 1)
    {
        var effectiveGeneration = sessionGeneration > 0 ? sessionGeneration : 1;
        var sourceDir = ResolveSourceExtensionDirectory();
        if (sourceDir is null)
        {
            return null;
        }

        var manifestPath = Path.Combine(sourceDir, "manifest.json");
        var manifestJson = File.ReadAllText(manifestPath, Encoding.UTF8);
        if (!SidePanelExtensionConstants.ValidateZeroFootprintManifest(manifestJson, out var manifestError))
        {
            throw new InvalidOperationException(manifestError ?? "Side Panel manifest failed zero-footprint validation.");
        }

        var targetDir = Path.Combine(
            _paths.ProfilesDirectory,
            profileId.ToString("D"),
            RuntimeDirectoryName,
            sessionId.ToString("D"));

        Directory.CreateDirectory(targetDir);
        TryApplyCurrentUserDirectoryAcl(targetDir);

        foreach (var fileName in RequiredAssetFiles)
        {
            var src = Path.Combine(sourceDir, fileName);
            if (!File.Exists(src))
            {
                throw new FileNotFoundException($"Missing required Side Panel asset '{fileName}'.", src);
            }

            File.Copy(src, Path.Combine(targetDir, fileName), overwrite: true);
        }

        var connectionNonce = Guid.NewGuid().ToString("N");
        var effectiveRelay = string.IsNullOrWhiteSpace(relayIdentity) ? $"sidepanel-session-{sessionId:N}" : relayIdentity;

        // 令牌不按时间到期：侧边栏随时可能重连，限时只会让长时间开着的浏览器再也连不上。
        // 它的有效期就是浏览器会话：会话一释放，TryVerifyClientBinding 便查不到登记而拒绝。
        var token = _capabilityAuthority.Issue(new AgentCapabilityClaims(
            $"sp_{Guid.NewGuid():N}",
            AgentToolManifest.CurrentVersion,
            AgentToolTier.Tier2ApprovalRequired,
            profileId,
            effectiveGeneration,
            effectiveRelay,
            _hostNonce,
            _ownerId,
            AgentCapabilityAudience.SidePanel,
            connectionNonce,
            InteractiveAuthorized: false,
            DateTimeOffset.UtcNow.AddSeconds(-5),
            DateTimeOffset.MaxValue));

        WriteSessionConfigJson(
            Path.Combine(targetDir, "session-config.json"),
            profileId,
            sessionId,
            _pipeName,
            connectionNonce,
            token,
            _paths.DataDirectory,
            _language?.Invoke());

        var record = new SidePanelSessionRecord(
            profileId,
            sessionId,
            effectiveRelay,
            _pipeName,
            connectionNonce,
            targetDir,
            BrowserProcessId: 0,
            BrowserStartTicks: 0,
            CdpWebSocketUrl: null,
            SessionGeneration: effectiveGeneration);
        _sessions[sessionId] = record;
        return targetDir;
    }

    /// <inheritdoc />
    public void BindSessionProcess(Guid profileId, Guid sessionId, int browserProcessId, string? cdpWebSocketUrl)
    {
        if (browserProcessId <= 0)
        {
            return;
        }

        var startTicks = _processStartTicksReader(browserProcessId);
        _sessions.AddOrUpdate(
            sessionId,
            _ => new SidePanelSessionRecord(profileId, sessionId, null, _pipeName, string.Empty, string.Empty, browserProcessId, startTicks, cdpWebSocketUrl),
            (_, existing) => existing with
            {
                BrowserProcessId = browserProcessId,
                BrowserStartTicks = startTicks,
                CdpWebSocketUrl = cdpWebSocketUrl,
            });
    }

    /// <inheritdoc />
    public void ReleaseSession(Guid profileId, Guid sessionId)
    {
        _ = profileId;
        if (_sessions.TryRemove(sessionId, out var removed) &&
            !string.IsNullOrWhiteSpace(removed.MaterializedDirectory) &&
            Directory.Exists(removed.MaterializedDirectory))
        {
            try
            {
                Directory.Delete(removed.MaterializedDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// 删除上次程序异常退出时留下的会话扩展目录。它们的令牌已随旧进程失效，留着只占空间。
    /// 须在启动任何浏览器之前调用；仍被占用的目录留到下次清理。
    /// </summary>
    public void DeleteLeftoverSessions()
    {
        try
        {
            if (!Directory.Exists(_paths.ProfilesDirectory))
            {
                return;
            }

            foreach (var profileDirectory in Directory.EnumerateDirectories(_paths.ProfilesDirectory))
            {
                var runtimeDirectory = Path.Combine(profileDirectory, RuntimeDirectoryName);
                if (Directory.Exists(runtimeDirectory))
                {
                    DeleteLeftoversIn(runtimeDirectory);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 对命名管道客户端发来的握手凭据执行三重核验：
    /// 1) 会话登记存在且 <c>ProfileId</c> 与 <c>ConnectionNonce</c> 精确一致；
    /// 2) HMAC 能力令牌通过 <c>Audience=SidePanel</c> 全字段验签；
    /// 3) 操作系统内核报告的管道客户端 PID 的父进程谱系确属该 Profile 的真实 Chromium 主进程（含启动时间防 PID 复用）。
    /// </summary>
    /// <param name="clientPipePid">内核通过 <c>GetNamedPipeClientProcessId</c> 返回的真实对端 PID。</param>
    /// <param name="claimedProfileId">握手声明的目标环境 ID。</param>
    /// <param name="claimedSessionId">握手声明的会话 ID。</param>
    /// <param name="claimedConnectionNonce">握手声明的连接 Nonce。</param>
    /// <param name="capabilityToken">握手携带的 HMAC 能力令牌。</param>
    /// <param name="verifiedSession">校验通过时输出已核实的会话记录。</param>
    /// <param name="failureReason">校验失败时的拒绝原因。</param>
    /// <returns>全部三重校验通过返回 <see langword="true"/>。</returns>
    public bool TryVerifyClientBinding(
        int clientPipePid,
        Guid claimedProfileId,
        Guid claimedSessionId,
        string? claimedConnectionNonce,
        string? capabilityToken,
        out SidePanelSessionRecord? verifiedSession,
        out string? failureReason)
    {
        verifiedSession = null;
        if (clientPipePid <= 0)
        {
            failureReason = "Invalid pipe client process ID.";
            return false;
        }

        if (!_sessions.TryGetValue(claimedSessionId, out var record))
        {
            failureReason = $"Side Panel session '{claimedSessionId:D}' is unknown or already released.";
            return false;
        }

        if (record.ProfileId != claimedProfileId)
        {
            failureReason = $"Cross-profile mismatch: session '{claimedSessionId:D}' belongs to profile '{record.ProfileId:D}', not '{claimedProfileId:D}'.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(claimedConnectionNonce) ||
            !string.Equals(record.ConnectionNonce, claimedConnectionNonce, StringComparison.Ordinal))
        {
            failureReason = "Side Panel connection nonce mismatch.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(capabilityToken))
        {
            failureReason = "Missing Side Panel capability token.";
            return false;
        }

        var capCheck = _capabilityAuthority.Verify(
            capabilityToken,
            new AgentCapabilityVerificationRequest(
                ExpectedAudience: AgentCapabilityAudience.SidePanel,
                ExpectedHostInstanceNonce: _hostNonce,
                ExpectedOwnerId: _ownerId,
                ExpectedConnectionNonce: record.ConnectionNonce,
                RequiredTier: AgentToolTier.Tier2ApprovalRequired,
                ExpectedProfileId: record.ProfileId,
                ExpectedSessionGeneration: record.SessionGeneration,
                ExpectedRelayIdentity: record.RelayIdentity,
                RequireInteractiveAuthorization: false));
        if (!capCheck.IsValid)
        {
            failureReason = $"Side Panel capability token rejected: {capCheck.ErrorMessage}";
            return false;
        }

        if (record.BrowserProcessId <= 0 || record.BrowserStartTicks <= 0)
        {
            failureReason = "Side Panel session has not been bound to an active browser process yet.";
            return false;
        }

        if (!_ancestryVerifier(clientPipePid, record.BrowserProcessId, record.BrowserStartTicks))
        {
            failureReason = $"Process ancestry verification failed: pipe client PID {clientPipePid} is not a descendant of bound browser PID {record.BrowserProcessId}.";
            return false;
        }

        verifiedSession = record;
        failureReason = null;
        return true;
    }

    /// <summary>定位静态 Side Panel 扩展目录。</summary>
    /// <returns>目录绝对路径或 <see langword="null"/>。</returns>
    public string? ResolveSourceExtensionDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_sourceExtensionDirectoryOverride) &&
            File.Exists(Path.Combine(_sourceExtensionDirectoryOverride, "manifest.json")))
        {
            return _sourceExtensionDirectoryOverride;
        }

        var baseDir = AppContext.BaseDirectory;
        var candidate = Path.Combine(baseDir, "extensions", "isles-agent-sidepanel");
        if (File.Exists(Path.Combine(candidate, "manifest.json")))
        {
            return candidate;
        }

        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 6 && dir is not null; i++)
        {
            var probe = Path.Combine(dir.FullName, "extensions", "isles-agent-sidepanel");
            if (File.Exists(Path.Combine(probe, "manifest.json")))
            {
                return probe;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>删除一个环境留下的会话目录，跳过本进程创建的。</summary>
    /// <param name="runtimeDirectory">环境的侧边栏运行目录。</param>
    private void DeleteLeftoversIn(string runtimeDirectory)
    {
        foreach (var sessionDirectory in Directory.EnumerateDirectories(runtimeDirectory))
        {
            if (Directory.GetCreationTimeUtc(sessionDirectory) >= _createdAtUtc)
            {
                continue;
            }

            try
            {
                Directory.Delete(sessionDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>使用零反射 <see cref="Utf8JsonWriter"/> 写出每会话隔离的 <c>session-config.json</c>。</summary>
    /// <param name="path">输出文件路径。</param>
    /// <param name="profileId">环境 ID。</param>
    /// <param name="sessionId">会话 ID。</param>
    /// <param name="pipeName">命名管道名。</param>
    /// <param name="connectionNonce">连接 Nonce。</param>
    /// <param name="capabilityToken">HMAC 能力令牌。</param>
    /// <param name="dataDirectory">当前工作区数据目录路径。</param>
    /// <param name="language">可选应用界面语言代码。</param>
    private static void WriteSessionConfigJson(
        string path,
        Guid profileId,
        Guid sessionId,
        string pipeName,
        string connectionNonce,
        string capabilityToken,
        string dataDirectory,
        string? language)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("profileId", profileId.ToString("D"));
            writer.WriteString("sessionId", sessionId.ToString("D"));
            writer.WriteString("pipeName", pipeName);
            writer.WriteString("connectionNonce", connectionNonce);
            writer.WriteString("capabilityToken", capabilityToken);
            writer.WriteString("dataDirectory", dataDirectory);
            if (!string.IsNullOrWhiteSpace(language))
            {
                writer.WriteString("language", language);
            }

            writer.WriteEndObject();
        }

        File.WriteAllBytes(path, ms.ToArray());
    }

    /// <summary>尝试在 Windows 上将隔离扩展目录收紧为仅当前用户拥有访问权限（失败时写入脱敏审计事件）。</summary>
    /// <param name="directoryPath">目录路径。</param>
    private void TryApplyCurrentUserDirectoryAcl(string directoryPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var user = WindowsIdentity.GetCurrent().User;
            if (user is null)
            {
                return;
            }

            var di = new DirectoryInfo(directoryPath);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                user,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            di.SetAccessControl(security);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException or IdentityNotMappedException)
        {
            _auditSink?.Record(new AgentAuditRecord(
                DateTimeOffset.UtcNow,
                Guid.Empty,
                0,
                null,
                AgentCapabilityAudience.SidePanel,
                _ownerId,
                "sidepanel_dir_acl",
                AgentToolTier.Tier2ApprovalRequired,
                "error",
                "acl_apply_failed",
                [],
                $"Failed to enforce current-user ACL on runtime sidepanel directory: {ex.GetType().Name}"));
        }
    }

    /// <summary>读取指定 OS 进程的启动 UTC FILETIME 刻度（失败返回 0）。</summary>
    /// <param name="pid">进程 PID。</param>
    /// <returns>UTC FILETIME 刻度。</returns>
    public static long ReadProcessStartTicks(int pid)
    {
        if (pid <= 0)
        {
            return 0;
        }

        if (OperatingSystem.IsWindows())
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
            if (handle == nint.Zero)
            {
                return 0;
            }

            try
            {
                if (GetProcessTimes(handle, out var creation, out _, out _, out _))
                {
                    return ((long)creation.HighDateTime << 32) | creation.LowDateTime;
                }

                return 0;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.StartTime.ToFileTimeUtc();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// 通过 Windows <c>CreateToolhelp32Snapshot</c> 完整进程树快照核验 <paramref name="clientPid"/>
    /// 是否确为 <paramref name="expectedBrowserPid"/>（且其启动时间精确等于 <paramref name="expectedBrowserStartTicks"/>）的后代进程。
    /// </summary>
    /// <param name="clientPid">内核验证的管道客户端 PID。</param>
    /// <param name="expectedBrowserPid">期望的 Chromium 浏览器主进程 PID。</param>
    /// <param name="expectedBrowserStartTicks">期望的 Chromium 浏览器主进程启动时间戳。</param>
    /// <returns>谱系与启动时间全部匹配返回 <see langword="true"/>。</returns>
    public static bool VerifyWindowsProcessAncestry(int clientPid, int expectedBrowserPid, long expectedBrowserStartTicks)
    {
        if (!OperatingSystem.IsWindows() || clientPid <= 0 || expectedBrowserPid <= 0 || expectedBrowserStartTicks <= 0)
        {
            return false;
        }

        var actualBrowserTicks = ReadProcessStartTicks(expectedBrowserPid);
        if (actualBrowserTicks != expectedBrowserStartTicks)
        {
            return false;
        }

        if (clientPid == expectedBrowserPid)
        {
            return true;
        }

        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == nint.Zero || snapshot == new nint(-1))
        {
            return false;
        }

        var parentMap = new Dictionary<int, int>();
        try
        {
            var entry = new ProcessEntry32W { Size = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (!Process32FirstW(snapshot, ref entry))
            {
                return false;
            }

            do
            {
                parentMap[(int)entry.ProcessId] = (int)entry.ParentProcessId;
            }
            while (Process32NextW(snapshot, ref entry));

            if (Marshal.GetLastWin32Error() != ErrorNoMoreFiles)
            {
                return false;
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var current = clientPid;
        var visited = new HashSet<int>();
        for (var depth = 0; depth < MaxAncestryDepth; depth++)
        {
            if (!visited.Add(current) || !parentMap.TryGetValue(current, out var parent) || parent <= 0)
            {
                return false;
            }

            if (parent == expectedBrowserPid)
            {
                return ReadProcessStartTicks(expectedBrowserPid) == expectedBrowserStartTicks;
            }

            current = parent;
        }

        return false;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint hSnapshot, ref ProcessEntry32W lppe);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint hSnapshot, ref ProcessEntry32W lppe);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint hProcess, out Win32FileTime creation, out Win32FileTime exit, out Win32FileTime kernel, out Win32FileTime user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    /// <summary>Win32 <c>FILETIME</c> 双 32 位字段布局。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Win32FileTime
    {
        /// <summary>低 32 位时间戳。</summary>
        public uint LowDateTime;

        /// <summary>高 32 位时间戳。</summary>
        public uint HighDateTime;
    }

    /// <summary>Win32 <c>PROCESSENTRY32W</c> 快照结构。</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct ProcessEntry32W
    {
        /// <summary>结构体字节大小。</summary>
        public uint Size;

        /// <summary>保留字段。</summary>
        public uint Usage;

        /// <summary>进程 PID。</summary>
        public uint ProcessId;

        /// <summary>默认堆 ID。</summary>
        public nuint DefaultHeapId;

        /// <summary>模块 ID。</summary>
        public uint ModuleId;

        /// <summary>线程数。</summary>
        public uint Threads;

        /// <summary>父进程 PID。</summary>
        public uint ParentProcessId;

        /// <summary>优先级基数。</summary>
        public int PriClassBase;

        /// <summary>标志位。</summary>
        public uint Flags;

        /// <summary>可执行文件名缓冲。</summary>
        public fixed char ExeFile[260];
    }
}

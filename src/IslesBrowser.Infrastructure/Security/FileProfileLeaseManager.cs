using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Storage;

namespace IslesBrowser.Infrastructure.Security;

/// <summary>
/// 基于操作系统独占文件锁（<c>FileShare.None</c>）、预写启动意图标记（<c>state=launching</c>）以及受管子进程身份校验
/// （PID + 内核创建时间 + 进程树后代探测）的跨进程浏览器环境租约管理器。
/// 锁文件位于 <c>&lt;dataDir&gt;/locks/&lt;profileId&gt;.lock</c>（独立于 <c>profiles/&lt;profileId&gt;/</c> 目录之外），
/// 无论宿主在子进程创建后尚未登记时中断、登记 I/O 失败还是强杀失败后退出，均可防止误删活跃环境，并在全部子进程确认退出后自动安全恢复。
/// </summary>
public sealed partial class FileProfileLeaseManager : IProfileLeaseManager
{
    private const string StateHolding = "holding";
    private const string StateLaunching = "launching";
    private const string StateAttached = "attached";

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitTimeout = 0x00000102;
    private const uint StillActiveExitCode = 259;
    private const uint Th32csSnapProcess = 0x00000002;
    private const int ErrorAccessDenied = 5;
    private const int ErrorNoMoreFiles = 18;
    private const int ErrorInvalidParameter = 87;

    private static readonly nint InvalidHandleValue = new(-1);

    private readonly string _locksDirectory;

    /// <summary>
    /// 使用存储路径契约初始化跨进程租约管理器。
    /// </summary>
    /// <param name="paths">
    /// 客户端本机存储路径接口。
    /// </param>
    public FileProfileLeaseManager(IAppStoragePaths paths)
        : this(paths?.LocksDirectory ?? throw new ArgumentNullException(nameof(paths)))
    {
    }

    /// <summary>
    /// 使用指定锁文件根目录初始化跨进程租约管理器。
    /// </summary>
    /// <param name="locksDirectory">
    /// 跨进程锁文件目录绝对路径。
    /// </param>
    public FileProfileLeaseManager(string locksDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locksDirectory);
        _locksDirectory = Path.GetFullPath(locksDirectory);
    }

    /// <inheritdoc />
    public IProfileLease? TryAcquire(Guid profileId)
    {
        Directory.CreateDirectory(_locksDirectory);
        var lockPath = Path.Combine(_locksDirectory, $"{profileId:D}.lock");

        try
        {
            var stream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 256,
                FileOptions.None);

            try
            {
                // 正常释放会清空锁文件；若打开时文件非空，说明前序宿主未正常释放，必须严格核验后方可接管。
                if (stream.Length > 0 && IsExistingLeaseStillProtectingActiveProcess(stream, profileId))
                {
                    stream.Dispose();
                    return null;
                }

                var (_, hostStartTicks) = TrySnapshotProcess(Environment.ProcessId);
                WriteLeaseMarker(
                    stream,
                    StateHolding,
                    Environment.ProcessId,
                    hostStartTicks,
                    childProcessId: null,
                    childStartTicks: null);
            }
            catch
            {
                stream.Dispose();
                throw;
            }

            return new FileProfileLease(profileId, stream, lockPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 核验非空残留锁文件是否仍在保护存活中的受管进程或中断启动产生的存活子进程（无法判断时保守返回 <see langword="true"/>）。
    /// </summary>
    /// <param name="stream">已打开的独占锁文件流。</param>
    /// <param name="profileId">目标环境唯一标识。</param>
    /// <returns>仍处于占用保护或无法确认安全恢复返回 <see langword="true"/>；已确认全部相关进程退出返回 <see langword="false"/>。</returns>
    private static bool IsExistingLeaseStillProtectingActiveProcess(FileStream stream, Guid profileId)
    {
        var marker = ReadLeaseMarker(stream);
        if (!marker.IsValid)
        {
            // 写入方只产生不含 NUL 的文本：出现 NUL 说明系统断电或崩溃时内容未落盘，当时的进程必已随系统终止。
            // 其余损坏内容来源不明，不可按空闲处理（Fail-Closed）。
            return !ContainsNulByte(stream);
        }

        if (marker.ChildPid is > 0)
        {
            return IsTrackedProcessStillAliveOrUnknown(marker.ChildPid.Value, marker.ChildStartTicks);
        }

        if (string.Equals(marker.State, StateAttached, StringComparison.Ordinal))
        {
            // 标记为 attached 却缺少合法 childPid：视为不完整记录，保守拒绝接管。
            return true;
        }

        // 非空 holding / launching / 缺省状态锁文件均须具备可信宿主身份（pid + hostStartTicks），缺失或无法解析一律 Fail-Closed。
        if (marker.HostPid is <= 0 or null || !marker.HostStartTicks.HasValue)
        {
            return true;
        }

        if (string.Equals(marker.State, StateHolding, StringComparison.Ordinal))
        {
            // holding 阶段尚未进入 MarkLaunching / CreateProcess，绝不会产生受管子进程，确认前序宿主已退出即可安全接管。
            return IsTrackedProcessStillAliveOrUnknown(marker.HostPid.Value, marker.HostStartTicks.Value);
        }

        return IsHostOrDescendantStillAliveOrUnknown(marker.HostPid.Value, marker.HostStartTicks.Value, profileId);
    }

    /// <summary>
    /// 检查锁文件开头 4 KiB 内是否含有 NUL 字节。
    /// </summary>
    /// <param name="stream">独占锁文件流。</param>
    /// <returns>含有 NUL 字节返回 <see langword="true"/>。</returns>
    private static bool ContainsNulByte(FileStream stream)
    {
        stream.Seek(0, SeekOrigin.Begin);
        Span<byte> buffer = stackalloc byte[4096];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return buffer[..read].Contains((byte)0);
    }

    /// <summary>
    /// 严格逐行解析锁文件中的状态、宿主身份与子进程身份字段；遇到未知键、重复冲突或非法数值即判定无效（Fail-Closed）。
    /// </summary>
    /// <param name="stream">独占锁文件流。</param>
    /// <returns>解析结果结构。</returns>
    private static LeaseMarker ReadLeaseMarker(FileStream stream)
    {
        stream.Seek(0, SeekOrigin.Begin);
        var bytesToRead = (int)Math.Min(stream.Length, 4096);
        var buffer = new byte[bytesToRead];
        var total = 0;
        while (total < bytesToRead)
        {
            var read = stream.Read(buffer, total, bytesToRead - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        if (total == 0)
        {
            return new LeaseMarker(false, null, null, null, null, null);
        }

        var text = Encoding.UTF8.GetString(buffer, 0, total);
        string? state = null;
        int? hostPid = null;
        long? hostStartTicks = null;
        int? childPid = null;
        long? childStartTicks = null;
        var parsedAny = false;

        foreach (var rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eqIdx = rawLine.IndexOf('=', StringComparison.Ordinal);
            if (eqIdx <= 0)
            {
                return new LeaseMarker(false, null, null, null, null, null);
            }

            var key = rawLine[..eqIdx];
            var value = rawLine[(eqIdx + 1)..];

            switch (key)
            {
                case "state":
                    if (state is not null || value is not (StateHolding or StateLaunching or StateAttached))
                    {
                        return new LeaseMarker(false, null, null, null, null, null);
                    }

                    state = value;
                    parsedAny = true;
                    break;

                case "pid":
                    if (hostPid.HasValue ||
                        !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedHostPid) ||
                        parsedHostPid <= 0)
                    {
                        return new LeaseMarker(false, null, null, null, null, null);
                    }

                    hostPid = parsedHostPid;
                    parsedAny = true;
                    break;

                case "hostStartTicks":
                    if (hostStartTicks.HasValue ||
                        !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedHostTicks) ||
                        parsedHostTicks <= 0)
                    {
                        return new LeaseMarker(false, null, null, null, null, null);
                    }

                    hostStartTicks = parsedHostTicks;
                    parsedAny = true;
                    break;

                case "childPid":
                    if (childPid.HasValue ||
                        !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedChildPid) ||
                        parsedChildPid <= 0)
                    {
                        return new LeaseMarker(false, null, null, null, null, null);
                    }

                    childPid = parsedChildPid;
                    parsedAny = true;
                    break;

                case "childStartTicks":
                    if (childStartTicks.HasValue ||
                        !long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedChildTicks) ||
                        parsedChildTicks <= 0)
                    {
                        return new LeaseMarker(false, null, null, null, null, null);
                    }

                    childStartTicks = parsedChildTicks;
                    parsedAny = true;
                    break;

                case "acquiredAtUtc":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        return new LeaseMarker(false, null, null, null, null, null);
                    }

                    parsedAny = true;
                    break;

                default:
                    return new LeaseMarker(false, null, null, null, null, null);
            }
        }

        return new LeaseMarker(parsedAny, state, hostPid, hostStartTicks, childPid, childStartTicks);
    }

    /// <summary>
    /// 非破坏性地将租约状态与宿主/子进程身份写入锁文件（先写完整新字节再收紧长度，避免写失败留下零字节空文件）。
    /// </summary>
    /// <param name="stream">独占锁文件流。</param>
    /// <param name="state">租约状态标记。</param>
    /// <param name="hostProcessId">当前宿主 PID。</param>
    /// <param name="hostStartTicks">当前宿主内核创建时间。</param>
    /// <param name="childProcessId">可选受管子进程 PID。</param>
    /// <param name="childStartTicks">可选受管子进程内核创建时间。</param>
    private static void WriteLeaseMarker(
        FileStream stream,
        string state,
        int hostProcessId,
        long? hostStartTicks,
        int? childProcessId,
        long? childStartTicks)
    {
        var sb = new StringBuilder(192);
        sb.Append("state=").Append(state).Append('\n');
        sb.Append("pid=").Append(hostProcessId.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (hostStartTicks.HasValue)
        {
            sb.Append("hostStartTicks=").Append(hostStartTicks.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        if (childProcessId is > 0)
        {
            sb.Append("childPid=").Append(childProcessId.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (childStartTicks.HasValue)
            {
                sb.Append("childStartTicks=").Append(childStartTicks.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        sb.Append("acquiredAtUtc=").Append(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)).Append('\n');
        var marker = Encoding.UTF8.GetBytes(sb.ToString());

        stream.Seek(0, SeekOrigin.Begin);
        stream.Write(marker, 0, marker.Length);
        stream.SetLength(marker.Length);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>
    /// 探测指定 PID 是否对应真实存在的操作系统进程并采集其内核创建时间标识（Windows 为 FILETIME，Linux 为 <c>/proc/&lt;pid&gt;/stat</c> 启动滴答，macOS 为进程启动 UTC 滴答）。
    /// </summary>
    /// <param name="processId">目标进程 PID。</param>
    /// <returns>是否真实存在及可选内核创建时间标识。</returns>
    private static (bool IsRealProcess, long? CreationTimeTicks) TrySnapshotProcess(int processId)
    {
        if (processId <= 0)
        {
            return (false, null);
        }

        if (!OperatingSystem.IsWindows())
        {
            return TrySnapshotPosixProcess(processId);
        }

        var handle = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);
        if (handle == nint.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            return err == ErrorInvalidParameter ? (false, null) : (true, null);
        }

        try
        {
            var gotTimes = GetProcessTimes(handle, out var creationTime, out _, out _, out _);
            return (true, gotTimes ? creationTime : null);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// 在 Linux / macOS 上采集指定 PID 的存活状态与可校验启动时间戳（Linux 优先解析 <c>/proc/&lt;pid&gt;/stat</c> 第 22 字段，回退 <see cref="Process.StartTime"/>）。
    /// </summary>
    /// <param name="processId">目标进程 PID。</param>
    /// <returns>进程存活状态及可选正数启动时间戳。</returns>
    private static (bool IsRealProcess, long? CreationTimeTicks) TrySnapshotPosixProcess(int processId)
    {
        if (OperatingSystem.IsLinux())
        {
            var statPath = $"/proc/{processId.ToString(CultureInfo.InvariantCulture)}/stat";
            try
            {
                if (!File.Exists(statPath))
                {
                    return (false, null);
                }

                var raw = File.ReadAllText(statPath);
                if (TryParseLinuxProcStat(raw, out _, out var startTicks, out var procState))
                {
                    // 'Z' (zombie) 或 'X' (dead) 代表进程主体已结束退出。
                    if (procState is 'Z' or 'X')
                    {
                        return (false, null);
                    }

                    return (true, startTicks > 0 ? startTicks : null);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return (false, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (true, null);
            }
        }

        try
        {
            using var proc = Process.GetProcessById(processId);
            if (proc.HasExited)
            {
                return (false, null);
            }

            try
            {
                var ticks = proc.StartTime.ToUniversalTime().Ticks;
                return (true, ticks > 0 ? ticks : null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                return (true, null);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return (false, null);
        }
    }

    /// <summary>
    /// 解析 Linux <c>/proc/&lt;pid&gt;/stat</c> 单行内容，安全跨越带空格或括号的 <c>(comm)</c> 字段，提取进程状态、父进程 PID 与启动时钟滴答。
    /// </summary>
    /// <param name="statContent"><c>/proc/&lt;pid&gt;/stat</c> 原始文本。</param>
    /// <param name="parentPid">输出父进程 PID（第 4 字段）。</param>
    /// <param name="startTicks">输出自开机起的启动时钟滴答（第 22 字段）。</param>
    /// <param name="state">输出单字符状态码（第 3 字段）。</param>
    /// <returns>解析成功返回 <see langword="true"/>。</returns>
    internal static bool TryParseLinuxProcStat(string statContent, out int parentPid, out long startTicks, out char state)
    {
        parentPid = 0;
        startTicks = 0;
        state = '\0';
        if (string.IsNullOrWhiteSpace(statContent))
        {
            return false;
        }

        var closeParen = statContent.LastIndexOf(')');
        if (closeParen < 0 || closeParen + 2 >= statContent.Length)
        {
            return false;
        }

        var fields = statContent[(closeParen + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // fields[0] = state (field 3), fields[1] = ppid (field 4), ..., fields[19] = starttime (field 22).
        if (fields.Length < 20 || fields[0].Length == 0)
        {
            return false;
        }

        state = fields[0][0];
        if (!int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out parentPid) ||
            !long.TryParse(fields[19], NumberStyles.Integer, CultureInfo.InvariantCulture, out startTicks) ||
            startTicks <= 0)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 判断 POSIX 进程列表中是否存在与已退出宿主或其目标环境相匹配的存活子进程（跨平台可单测纯函数）。
    /// </summary>
    /// <param name="processes">系统活跃进程快照集合（PID、父 PID、可选命令行）。</param>
    /// <param name="deadHostPid">已退出的前序宿主 PID。</param>
    /// <param name="profileId">目标浏览器环境唯一标识。</param>
    /// <param name="currentPid">当前检测宿主 PID（排除自身）。</param>
    /// <returns>发现匹配活跃子进程返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
    internal static bool HasPosixMatchingDescendant(
        IEnumerable<(int Pid, int ParentPid, string? CommandLine)> processes,
        int deadHostPid,
        Guid profileId,
        int currentPid)
    {
        var profileToken = profileId.ToString("D");
        foreach (var (pid, ppid, cmdLine) in processes)
        {
            if (pid <= 0 || pid == currentPid)
            {
                continue;
            }

            if (ppid == deadHostPid)
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(cmdLine) &&
                cmdLine.Contains(profileToken, StringComparison.OrdinalIgnoreCase) &&
                cmdLine.Contains("--user-data-dir", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 校验中断启动或异常退出前序宿主自身及其任意后代子进程是否仍然存活（遇权限受限或快照失败均 Fail-Closed 返回 <see langword="true"/>）。
    /// </summary>
    /// <param name="hostPid">前序宿主 PID。</param>
    /// <param name="hostStartTicks">前序宿主内核创建时间。</param>
    /// <param name="profileId">目标环境唯一标识。</param>
    /// <returns>若宿主或任一后代仍存活或无法确认安全退出返回 <see langword="true"/>；确认全部退出返回 <see langword="false"/>。</returns>
    private static bool IsHostOrDescendantStillAliveOrUnknown(int hostPid, long hostStartTicks, Guid profileId)
    {
        if (IsTrackedProcessStillAliveOrUnknown(hostPid, hostStartTicks))
        {
            return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            return IsPosixLaunchingDescendantAliveOrUnknown(hostPid, profileId);
        }

        if (!TryCaptureProcessEdges(out var childrenByParent))
        {
            // 无法枚举系统进程快照时保守按占用处理，绝不误删。
            return true;
        }

        var currentPid = (uint)Environment.ProcessId;
        var visited = new HashSet<uint> { (uint)hostPid };
        var queue = new Queue<uint>();
        queue.Enqueue((uint)hostPid);

        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            if (!childrenByParent.TryGetValue(parent, out var children))
            {
                continue;
            }

            foreach (var childPid in children)
            {
                if (!visited.Add(childPid) || childPid == currentPid)
                {
                    continue;
                }

                var probe = ProbeDescendantProcess(childPid, hostStartTicks);
                if (probe == DescendantProbeResult.AliveOrUnknown)
                {
                    return true;
                }

                if (probe == DescendantProbeResult.ExitedMatch)
                {
                    queue.Enqueue(childPid);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 通过 Win32 <c>CreateToolhelp32Snapshot</c> 采集系统当前进程父子关系映射。
    /// </summary>
    /// <param name="childrenByParent">输出按父进程 PID 分组的子进程列表。</param>
    /// <returns>采集成功返回 <see langword="true"/>。</returns>
    private static unsafe bool TryCaptureProcessEdges(out Dictionary<uint, List<uint>> childrenByParent)
    {
        childrenByParent = new Dictionary<uint, List<uint>>();
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == nint.Zero || snapshot == InvalidHandleValue)
        {
            return false;
        }

        try
        {
            var entry = new ProcessEntry32W
            {
                Size = (uint)Marshal.SizeOf<ProcessEntry32W>(),
            };

            if (!Process32FirstW(snapshot, &entry))
            {
                return false;
            }

            do
            {
                if (entry.ProcessId != 0 && entry.ParentProcessId != 0 && entry.ProcessId != entry.ParentProcessId)
                {
                    if (!childrenByParent.TryGetValue(entry.ParentProcessId, out var list))
                    {
                        list = [];
                        childrenByParent[entry.ParentProcessId] = list;
                    }

                    list.Add(entry.ProcessId);
                }

                entry.Size = (uint)Marshal.SizeOf<ProcessEntry32W>();
            }
            while (Process32NextW(snapshot, &entry));

            // 仅当枚举正常到达末尾（ERROR_NO_MORE_FILES）时才视为完整进程快照；其他错误一律按快照失败处理（Fail-Closed）。
            return Marshal.GetLastWin32Error() == ErrorNoMoreFiles;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <summary>
    /// 探测疑似由前序宿主创建的候选后代进程是否属于本次启动且仍处于运行态。
    /// </summary>
    /// <param name="candidatePid">候选后代进程 PID。</param>
    /// <param name="hostStartTicks">前序宿主内核创建时间。</param>
    /// <returns>探测结果。</returns>
    private static DescendantProbeResult ProbeDescendantProcess(uint candidatePid, long hostStartTicks)
    {
        var hasSynchronize = true;
        var handle = OpenProcess(ProcessQueryLimitedInformation | Synchronize, inheritHandle: false, candidatePid);
        if (handle == nint.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == ErrorInvalidParameter)
            {
                return DescendantProbeResult.NotFound;
            }

            if (err == ErrorAccessDenied)
            {
                hasSynchronize = false;
                handle = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, candidatePid);
                if (handle == nint.Zero)
                {
                    var retryErr = Marshal.GetLastWin32Error();
                    return retryErr == ErrorInvalidParameter
                        ? DescendantProbeResult.NotFound
                        : DescendantProbeResult.AliveOrUnknown;
                }
            }
            else
            {
                return DescendantProbeResult.AliveOrUnknown;
            }
        }

        try
        {
            if (GetProcessTimes(handle, out var creationTime, out _, out _, out _))
            {
                if (creationTime < hostStartTicks)
                {
                    // 该进程创建早于前序宿主自身，属于更早的 PID 复用遗留而非本宿主启动的子进程。
                    return DescendantProbeResult.UnrelatedOlderProcess;
                }
            }

            if (hasSynchronize)
            {
                var wait = WaitForSingleObject(handle, 0);
                if (wait == WaitObject0)
                {
                    return DescendantProbeResult.ExitedMatch;
                }

                if (wait == WaitTimeout)
                {
                    return DescendantProbeResult.AliveOrUnknown;
                }
            }

            if (GetExitCodeProcess(handle, out var exitCode))
            {
                return exitCode == StillActiveExitCode
                    ? DescendantProbeResult.AliveOrUnknown
                    : DescendantProbeResult.ExitedMatch;
            }

            return DescendantProbeResult.AliveOrUnknown;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// 在 Linux（扫描 <c>/proc/*/stat</c> + <c>cmdline</c>）或 macOS（只读 <c>ps -axo pid=,ppid=,args=</c>）上检查
    /// 已退出宿主是否遗留属于本次启动的活跃浏览器子进程；枚举失败时保守 Fail-Closed 返回 <see langword="true"/>。
    /// </summary>
    /// <param name="deadHostPid">已退出的前序宿主 PID。</param>
    /// <param name="profileId">目标环境唯一标识。</param>
    /// <returns>发现存活子进程或无法枚举返回 <see langword="true"/>；确认无残留子进程返回 <see langword="false"/>。</returns>
    private static bool IsPosixLaunchingDescendantAliveOrUnknown(int deadHostPid, Guid profileId)
    {
        var currentPid = Environment.ProcessId;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (!Directory.Exists("/proc"))
                {
                    return true;
                }

                var snapshot = new List<(int Pid, int ParentPid, string? CommandLine)>();
                foreach (var dir in Directory.EnumerateDirectories("/proc"))
                {
                    var name = Path.GetFileName(dir);
                    if (!int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                    {
                        continue;
                    }

                    try
                    {
                        var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                        if (!TryParseLinuxProcStat(stat, out var ppid, out _, out var procState) || procState is 'Z' or 'X')
                        {
                            continue;
                        }

                        string? cmdLine = null;
                        try
                        {
                            var rawCmd = File.ReadAllBytes(Path.Combine(dir, "cmdline"));
                            if (rawCmd.Length > 0)
                            {
                                cmdLine = Encoding.UTF8.GetString(rawCmd).Replace('\0', ' ');
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                        }

                        snapshot.Add((pid, ppid, cmdLine));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }

                return HasPosixMatchingDescendant(snapshot, deadHostPid, profileId, currentPid);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        if (OperatingSystem.IsMacOS())
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "/bin/ps",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-ww");
                psi.ArgumentList.Add("-axo");
                psi.ArgumentList.Add("pid=,ppid=,state=,args=");
                using var ps = Process.Start(psi);
                if (ps is null)
                {
                    return true;
                }

                var output = ps.StandardOutput.ReadToEnd();
                if (!ps.WaitForExit(2000) || ps.ExitCode != 0)
                {
                    try
                    {
                        if (!ps.HasExited)
                        {
                            ps.Kill(entireProcessTree: true);
                        }
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    return true;
                }

                var snapshot = ParseMacOsPsOutput(output);
                return HasPosixMatchingDescendant(snapshot, deadHostPid, profileId, currentPid);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return true;
            }
        }

        return true;
    }

    /// <summary>
    /// 解析 macOS <c>/bin/ps -ww -axo pid=,ppid=,state=,args=</c> 输出为跨平台进程快照列表，并自动过滤僵尸态（<c>Z</c>）进程。
    /// </summary>
    /// <param name="output"><c>ps</c> 命令标准输出文本。</param>
    /// <returns>活跃进程快照列表。</returns>
    internal static IReadOnlyList<(int Pid, int ParentPid, string? CommandLine)> ParseMacOsPsOutput(string output)
    {
        var snapshot = new List<(int Pid, int ParentPid, string? CommandLine)>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return snapshot;
        }

        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var firstSpace = line.IndexOfAny([' ', '\t']);
            if (firstSpace <= 0)
            {
                continue;
            }

            var afterPid = line[(firstSpace + 1)..].TrimStart();
            var secondSpace = afterPid.IndexOfAny([' ', '\t']);
            if (secondSpace <= 0)
            {
                continue;
            }

            var afterPpid = afterPid[(secondSpace + 1)..].TrimStart();
            var thirdSpace = afterPpid.IndexOfAny([' ', '\t']);
            var stateText = thirdSpace > 0 ? afterPpid[..thirdSpace] : afterPpid;
            var argsText = thirdSpace > 0 ? afterPpid[(thirdSpace + 1)..].TrimStart() : null;

            if (stateText.Length > 0 && (stateText[0] == 'Z' || stateText[0] == 'z'))
            {
                continue;
            }

            if (int.TryParse(line[..firstSpace], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) &&
                int.TryParse(afterPid[..secondSpace], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ppid))
            {
                snapshot.Add((pid, ppid, argsText));
            }
        }

        return snapshot;
    }

    /// <summary>
    /// 校验锁文件记录的目标进程是否仍处于存活态或无法确认退出（遇拒绝访问等未知状态时保守按占用处理）。
    /// </summary>
    /// <param name="processId">锁文件记录的目标 PID。</param>
    /// <param name="expectedStartTicks">锁文件记录的预期内核创建时间。</param>
    /// <returns>仍存活或无法确认退出返回 <see langword="true"/>；已明确退出或 PID 已被新进程复用返回 <see langword="false"/>。</returns>
    private static bool IsTrackedProcessStillAliveOrUnknown(int processId, long? expectedStartTicks)
    {
        if (!OperatingSystem.IsWindows())
        {
            var (isReal, actualStartTicks) = TrySnapshotPosixProcess(processId);
            if (!isReal)
            {
                return false;
            }

            if (expectedStartTicks.HasValue &&
                actualStartTicks.HasValue &&
                actualStartTicks.Value != expectedStartTicks.Value)
            {
                // OS 已将该 PID 分配给新进程：原进程已确认退出。
                return false;
            }

            return true;
        }

        var hasSynchronize = true;
        var handle = OpenProcess(ProcessQueryLimitedInformation | Synchronize, inheritHandle: false, (uint)processId);
        if (handle == nint.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == ErrorInvalidParameter)
            {
                return false;
            }

            if (err == ErrorAccessDenied)
            {
                hasSynchronize = false;
                handle = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);
                if (handle == nint.Zero)
                {
                    var retryErr = Marshal.GetLastWin32Error();
                    return retryErr != ErrorInvalidParameter;
                }
            }
            else
            {
                return true;
            }
        }

        try
        {
            if (expectedStartTicks.HasValue &&
                GetProcessTimes(handle, out var creationTime, out _, out _, out _) &&
                creationTime != expectedStartTicks.Value)
            {
                // OS 已将该 PID 分配给另一个创建时刻不同的进程：原进程已确定退出。
                return false;
            }

            if (hasSynchronize)
            {
                var wait = WaitForSingleObject(handle, 0);
                if (wait == WaitObject0)
                {
                    return false;
                }

                if (wait == WaitTimeout)
                {
                    return true;
                }
            }

            if (GetExitCodeProcess(handle, out var exitCode))
            {
                return exitCode == StillActiveExitCode;
            }

            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// 调用 Win32 <c>CreateToolhelp32Snapshot</c> 获取当前系统进程列表快照。
    /// </summary>
    /// <param name="flags">快照标志位。</param>
    /// <param name="processId">目标进程 ID（枚举全系统进程时为 0）。</param>
    /// <returns>快照句柄或无效句柄。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    /// <summary>
    /// 调用 Win32 <c>Process32FirstW</c> 读取进程快照首条记录。
    /// </summary>
    /// <param name="snapshot">快照句柄。</param>
    /// <param name="entry">输出进程条目结构体指针。</param>
    /// <returns>读取成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32FirstW(nint snapshot, ProcessEntry32W* entry);

    /// <summary>
    /// 调用 Win32 <c>Process32NextW</c> 读取进程快照下一条记录。
    /// </summary>
    /// <param name="snapshot">快照句柄。</param>
    /// <param name="entry">输出进程条目结构体指针。</param>
    /// <returns>读取成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32NextW(nint snapshot, ProcessEntry32W* entry);

    /// <summary>
    /// 调用 Win32 <c>OpenProcess</c> 打开目标进程句柄以查询存活与创建时间。
    /// </summary>
    /// <param name="desiredAccess">所需访问权限掩码。</param>
    /// <param name="inheritHandle">是否允许句柄继承。</param>
    /// <param name="processId">目标进程 PID。</param>
    /// <returns>成功返回进程句柄，失败返回零。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    /// <summary>
    /// 调用 Win32 <c>GetProcessTimes</c> 获取目标进程内核创建时间戳（用于防 PID 复用误判）。
    /// </summary>
    /// <param name="processHandle">目标进程句柄。</param>
    /// <param name="creationTime">输出创建时间戳（FILETIME）。</param>
    /// <param name="exitTime">输出退出时间戳。</param>
    /// <param name="kernelTime">输出内核态耗时。</param>
    /// <param name="userTime">输出用户态耗时。</param>
    /// <returns>查询成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        nint processHandle,
        out long creationTime,
        out long exitTime,
        out long kernelTime,
        out long userTime);

    /// <summary>
    /// 调用 Win32 <c>GetExitCodeProcess</c> 查询进程退出码。
    /// </summary>
    /// <param name="processHandle">目标进程句柄。</param>
    /// <param name="exitCode">输出进程退出码。</param>
    /// <returns>查询成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint processHandle, out uint exitCode);

    /// <summary>
    /// 调用 Win32 <c>WaitForSingleObject</c> 非阻塞检测进程对象是否已进入终止信号态。
    /// </summary>
    /// <param name="handle">等待内核对象句柄。</param>
    /// <param name="milliseconds">等待超时毫秒数（0 表示立即探测）。</param>
    /// <returns>等待状态码。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    /// <summary>
    /// 调用 Win32 <c>CloseHandle</c> 关闭操作系统内核句柄。
    /// </summary>
    /// <param name="handle">待关闭的句柄。</param>
    /// <returns>关闭成功返回 <see langword="true"/>。</returns>
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>
    /// 表示候选后代进程的存活探测结论。
    /// </summary>
    private enum DescendantProbeResult
    {
        /// <summary>进程不存在。</summary>
        NotFound = 0,

        /// <summary>进程创建早于前序宿主，与本次启动无关。</summary>
        UnrelatedOlderProcess = 1,

        /// <summary>属于本次启动后代且已退出。</summary>
        ExitedMatch = 2,

        /// <summary>属于本次启动后代且仍存活或无法确认退出。</summary>
        AliveOrUnknown = 3,
    }

    /// <summary>
    /// 对应 Win32 <c>PROCESSENTRY32W</c> 结构。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ProcessEntry32W
    {
        /// <summary>结构体字节大小。</summary>
        public uint Size;

        /// <summary>已废弃引用计数。</summary>
        public uint Usage;

        /// <summary>进程 ID。</summary>
        public uint ProcessId;

        /// <summary>默认堆标识。</summary>
        public nuint DefaultHeapId;

        /// <summary>模块标识。</summary>
        public uint ModuleId;

        /// <summary>线程数。</summary>
        public uint Threads;

        /// <summary>创建该进程的父进程 ID。</summary>
        public uint ParentProcessId;

        /// <summary>基础优先级。</summary>
        public int PriClassBase;

        /// <summary>保留标志位。</summary>
        public uint Flags;

        /// <summary>进程映像名称缓冲区。</summary>
        public fixed char ExeFile[260];
    }

    /// <summary>
    /// 封装从锁文件解析出的结构化元数据。
    /// </summary>
    /// <param name="IsValid">文件格式是否有效可解析。</param>
    /// <param name="State">租约状态字符串。</param>
    /// <param name="HostPid">宿主进程 PID。</param>
    /// <param name="HostStartTicks">宿主进程内核创建时间。</param>
    /// <param name="ChildPid">受管子进程 PID。</param>
    /// <param name="ChildStartTicks">受管子进程内核创建时间。</param>
    private readonly record struct LeaseMarker(
        bool IsValid,
        string? State,
        int? HostPid,
        long? HostStartTicks,
        int? ChildPid,
        long? ChildStartTicks);

    /// <summary>
    /// 表示持有独占文件流句柄并支持两阶段启动标记与子进程登记的单个环境跨进程租约。
    /// </summary>
    private sealed class FileProfileLease : IProfileLease
    {
        private readonly Lock _sync = new();
        private readonly string _lockPath;
        private FileStream? _stream;

        /// <summary>
        /// 初始化独占租约句柄。
        /// </summary>
        /// <param name="profileId">环境标识。</param>
        /// <param name="stream">已打开的独占锁文件流。</param>
        /// <param name="lockPath">锁文件路径。</param>
        public FileProfileLease(Guid profileId, FileStream stream, string lockPath)
        {
            ProfileId = profileId;
            _stream = stream;
            _lockPath = lockPath;
        }

        /// <inheritdoc />
        public Guid ProfileId { get; }

        /// <inheritdoc />
        public void MarkLaunching()
        {
            var (_, hostStartTicks) = TrySnapshotProcess(Environment.ProcessId);
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_stream is null, this);
                WriteLeaseMarker(
                    _stream,
                    StateLaunching,
                    Environment.ProcessId,
                    hostStartTicks,
                    childProcessId: null,
                    childStartTicks: null);
            }
        }

        /// <inheritdoc />
        public void AttachProcess(int processId)
        {
            var (isReal, startTicks) = TrySnapshotProcess(processId);
            if (!isReal)
            {
                return;
            }

            var (_, hostStartTicks) = TrySnapshotProcess(Environment.ProcessId);
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_stream is null, this);
                WriteLeaseMarker(
                    _stream,
                    StateAttached,
                    Environment.ProcessId,
                    hostStartTicks,
                    processId,
                    startTicks);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            FileStream? stream;
            lock (_sync)
            {
                stream = _stream;
                _stream = null;
            }

            if (stream is null)
            {
                return;
            }

            try
            {
                try
                {
                    // 仅在确认安全释放租约时才清空记录，防止残留陈旧标记。
                    stream.Seek(0, SeekOrigin.Begin);
                    stream.SetLength(0);
                    stream.Flush();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                }

                stream.Dispose();
            }
            finally
            {
                // 只在 Windows 上删除：若已被下一位持有者打开，系统会拒绝。其他系统允许删除正被占用的文件，
                // 删掉后新旧两个文件可同时被两个进程各自锁住，因此保留清空后的锁文件。
                if (OperatingSystem.IsWindows())
                {
                    TryDeleteLockFile();
                }
            }
        }

        /// <summary>
        /// 尝试删除锁文件；文件已被其他进程占用时保留。
        /// </summary>
        private void TryDeleteLockFile()
        {
            try
            {
                File.Delete(_lockPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}

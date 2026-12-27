using System.ComponentModel;
using System.Runtime.InteropServices;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Storage;
using Microsoft.Win32.SafeHandles;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 沙箱化 Agent 运行产物存储实现：
/// 严格隔离在 <c>&lt;dataDir&gt;\agent-artifacts\&lt;runId&gt;\</c> 下；
/// 在 Windows 上直接以 <c>FILE_FLAG_OPEN_REPARSE_POINT</c> 打开文件与目录句柄，
/// 对已打开句柄执行原子 <c>GetFileInformationByHandle</c>（拒绝重解析点与硬链接 <c>NumberOfLinks &gt; 1</c>）
/// 以及 <c>GetFinalPathNameByHandleW</c> 规范边界核验（彻底消除路径先检后用 TOCTOU），
/// 删除操作亦采用不跟随重解析点的逐层句柄校验清理，配额统计遇 I/O 异常严格 Fail-Closed。
/// </summary>
public sealed partial class FileAgentArtifactStore : IAgentArtifactStore
{
    private const long DefaultMaxRunBytes = 64L * 1024 * 1024;
    private const long DefaultMaxTotalBytes = 512L * 1024 * 1024;

    private const uint DeleteAccess = 0x00010000;
    private const uint FileListDirectory = 0x00000001;
    private const uint FileReadAttributes = 0x00000080;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareNone = 0x00000000;
    private const uint FileShareReadWrite = FileShareRead | FileShareWrite;
    private const uint FileShareReadWriteDelete = 0x00000007;
    private const uint CreateNew = 1;
    private const uint OpenExisting = 3;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileNameNormalized = 0x0;
    private const int FileDispositionInfoClass = 4;

    private readonly long _maxRunBytes;
    private readonly long _maxTotalBytes;
    private readonly Lock _quotaGate = new();

    /// <summary>
    /// 初始化沙箱产物存储。
    /// </summary>
    /// <param name="paths">应用存储路径解析器。</param>
    /// <param name="maxRunBytes">单个任务允许占用的最大磁盘字节数（默认 64 MiB）。</param>
    /// <param name="maxTotalBytes">全局产物目录允许占用的最大磁盘字节数（默认 512 MiB）。</param>
    public FileAgentArtifactStore(
        IAppStoragePaths paths,
        long maxRunBytes = DefaultMaxRunBytes,
        long maxTotalBytes = DefaultMaxTotalBytes)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArtifactsRootDirectory = Path.GetFullPath(Path.Combine(paths.DataDirectory, "agent-artifacts"));
        _maxRunBytes = maxRunBytes > 0 ? maxRunBytes : DefaultMaxRunBytes;
        _maxTotalBytes = maxTotalBytes > 0 ? maxTotalBytes : DefaultMaxTotalBytes;
    }

    /// <inheritdoc />
    public string ArtifactsRootDirectory { get; }

    /// <inheritdoc />
    public Task<string> SaveArtifactAsync(
        Guid runId,
        string category,
        string extension,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("RunId must not be empty.", nameof(runId));
        }

        var safeCategory = ValidateTokenSegment(category, nameof(category));
        var safeExt = ValidateExtension(extension);

        lock (_quotaGate)
        {
            Directory.CreateDirectory(ArtifactsRootDirectory);
            var rootFinalPath = VerifyDirectoryHandleAndGetFinalPath(ArtifactsRootDirectory, expectedRootFinalPath: null);

            var runDir = Path.Combine(ArtifactsRootDirectory, runId.ToString("N"));
            Directory.CreateDirectory(runDir);
            _ = VerifyDirectoryHandleAndGetFinalPath(runDir, rootFinalPath);

            var catDir = Path.Combine(runDir, safeCategory);
            Directory.CreateDirectory(catDir);
            _ = VerifyDirectoryHandleAndGetFinalPath(catDir, rootFinalPath);

            var runBytes = ComputeDirectoryBytesStrict(runDir, rootFinalPath);
            if (runBytes + content.Length > _maxRunBytes)
            {
                throw new InvalidOperationException(
                    $"Run '{runId:D}' artifact quota exceeded ({runBytes + content.Length} > {_maxRunBytes} bytes).");
            }

            var totalBytes = ComputeDirectoryBytesStrict(ArtifactsRootDirectory, rootFinalPath);
            if (totalBytes + content.Length > _maxTotalBytes)
            {
                throw new InvalidOperationException(
                    $"Global agent artifacts quota exceeded ({totalBytes + content.Length} > {_maxTotalBytes} bytes). Clear old screenshots in the app, then try again.");
            }

            var fileName = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}{safeExt}";
            var fullPath = Path.Combine(catDir, fileName);
            EnsureConfinedPath(fullPath, ArtifactsRootDirectory);

            if (OperatingSystem.IsWindows())
            {
                // 直接以 FILE_FLAG_OPEN_REPARSE_POINT + CREATE_NEW 打开内核句柄，并对已打开句柄核验最终路径、非重解析点与硬链接计数 == 1。
                using var handle = OpenWindowsHandleNoFollow(
                    fullPath,
                    GenericWrite,
                    FileShareNone,
                    CreateNew,
                    FileAttributeNormal | FileFlagOpenReparsePoint);
                VerifyFileHandleInsideRoot(handle, fullPath, rootFinalPath);
                using var fs = new FileStream(handle, FileAccess.Write, bufferSize: 4096, isAsync: false);
                fs.Write(content.Span);
                fs.Flush(flushToDisk: true);
            }
            else
            {
                using var fs = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(content.Span);
                fs.Flush(flushToDisk: true);
                EnsureNoReparsePointOnEntry(fullPath);
            }

            var relative = Path.GetRelativePath(ArtifactsRootDirectory, fullPath).Replace('\\', '/');
            return Task.FromResult(relative);
        }
    }

    /// <inheritdoc />
    public Task<byte[]?> ReadArtifactAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("Artifact relative path must not be empty.", nameof(relativePath));
        }

        var trimmed = relativePath.Trim();
        if (Path.IsPathRooted(trimmed) ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.StartsWith('/') ||
            trimmed.StartsWith('\\'))
        {
            throw new UnauthorizedAccessException("Artifact path traversal or absolute path is forbidden.");
        }

        var normalizedRel = trimmed.Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(ArtifactsRootDirectory, normalizedRel));
        EnsureConfinedPath(fullPath, ArtifactsRootDirectory);

        if (!Directory.Exists(ArtifactsRootDirectory) || !File.Exists(fullPath))
        {
            return Task.FromResult<byte[]?>(null);
        }

        var rootFinalPath = VerifyDirectoryHandleAndGetFinalPath(ArtifactsRootDirectory, expectedRootFinalPath: null);
        _ = VerifyDirectoryHandleAndGetFinalPath(Path.GetDirectoryName(fullPath)!, rootFinalPath);

        FileStream fs;
        if (OperatingSystem.IsWindows())
        {
            var handle = OpenWindowsHandleNoFollow(
                fullPath,
                GenericRead,
                FileShareRead,
                OpenExisting,
                FileFlagOpenReparsePoint);
            try
            {
                VerifyFileHandleInsideRoot(handle, fullPath, rootFinalPath);
                fs = new FileStream(handle, FileAccess.Read, bufferSize: 4096, isAsync: false);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        else
        {
            EnsureNoReparsePointOnEntry(fullPath);
            fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        using (fs)
        {
            if (fs.Length > _maxRunBytes)
            {
                throw new InvalidOperationException($"Artifact exceeds maximum readable size ({_maxRunBytes} bytes).");
            }

            var data = new byte[fs.Length];
            var offset = 0;
            while (offset < data.Length)
            {
                var read = fs.Read(data, offset, data.Length - offset);
                if (read == 0)
                {
                    break;
                }

                offset += read;
            }

            return Task.FromResult<byte[]?>(data);
        }
    }

    /// <inheritdoc />
    public void DeleteRunArtifacts(Guid runId)
    {
        if (runId == Guid.Empty)
        {
            return;
        }

        lock (_quotaGate)
        {
            if (!Directory.Exists(ArtifactsRootDirectory))
            {
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                // 全程持有不共享 DELETE 的根目录句柄，阻断删除期间并发重命名或将根目录替换为 junction。
                using var rootHandle = OpenLockedVerifiedDirectoryHandle(
                    ArtifactsRootDirectory,
                    expectedParentFinalPath: null,
                    requestDeleteAccess: false,
                    out var rootFinalPath);
                var runDir = Path.GetFullPath(Path.Combine(rootFinalPath, runId.ToString("N")));
                EnsureConfinedPath(runDir, rootFinalPath);
                if (!Directory.Exists(runDir))
                {
                    return;
                }

                DeleteDirectoryNoFollow(runDir, rootFinalPath);
                return;
            }

            var nonWinRoot = VerifyDirectoryHandleAndGetFinalPath(ArtifactsRootDirectory, expectedRootFinalPath: null);
            var nonWinRunDir = Path.GetFullPath(Path.Combine(ArtifactsRootDirectory, runId.ToString("N")));
            EnsureConfinedPath(nonWinRunDir, ArtifactsRootDirectory);
            if (!Directory.Exists(nonWinRunDir))
            {
                return;
            }

            DeleteDirectoryNoFollow(nonWinRunDir, nonWinRoot);
        }
    }

    /// <inheritdoc />
    public int PurgeExpiredRuns(DateTimeOffset cutoffUtc)
    {
        lock (_quotaGate)
        {
            if (!Directory.Exists(ArtifactsRootDirectory))
            {
                return 0;
            }

            if (OperatingSystem.IsWindows())
            {
                using var rootHandle = OpenLockedVerifiedDirectoryHandle(
                    ArtifactsRootDirectory,
                    expectedParentFinalPath: null,
                    requestDeleteAccess: false,
                    out var rootFinalPath);
                var purged = 0;
                foreach (var dir in Directory.EnumerateDirectories(rootFinalPath))
                {
                    using var dirHandle = OpenWindowsHandleNoFollow(
                        dir,
                        FileReadAttributes | DeleteAccess,
                        FileShareReadWrite,
                        OpenExisting,
                        FileFlagBackupSemantics | FileFlagOpenReparsePoint);
                    if (!GetFileInformationByHandle(dirHandle, out var info))
                    {
                        throw new IOException($"Unable to inspect directory handle during expiration check: '{Path.GetFileName(dir)}'.");
                    }

                    if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
                    {
                        continue;
                    }

                    var finalPath = GetWindowsFinalPath(dirHandle);
                    EnsureConfinedPath(finalPath, rootFinalPath);

                    var lastWriteUtc = DateTimeOffset.FromFileTime(((long)info.LastWriteTimeHigh << 32) | info.LastWriteTimeLow).ToUniversalTime();
                    if (lastWriteUtc < cutoffUtc)
                    {
                        DeleteVerifiedDirectoryHandle(dirHandle, finalPath);
                        purged++;
                    }
                }

                return purged;
            }

            var nonWinRoot = VerifyDirectoryHandleAndGetFinalPath(ArtifactsRootDirectory, expectedRootFinalPath: null);
            var nonWinPurged = 0;
            foreach (var dir in Directory.EnumerateDirectories(ArtifactsRootDirectory))
            {
                if (IsReparsePointEntry(dir))
                {
                    continue;
                }

                var lastWrite = Directory.GetLastWriteTimeUtc(dir);
                if (lastWrite < cutoffUtc.UtcDateTime)
                {
                    DeleteDirectoryNoFollow(dir, nonWinRoot);
                    nonWinPurged++;
                }
            }

            return nonWinPurged;
        }
    }

    /// <summary>
    /// 采用不跟随重解析点且全句柄（Windows <c>SetFileInformationByHandle(FileDispositionInfo)</c> + 无 <c>FILE_SHARE_DELETE</c> 锚定父目录链）
    /// 方式递归清理目录，绝不在关闭句柄后再通过路径调用 <c>File.Delete</c> / <c>Directory.Delete</c>，彻底消除删除阶段 junction 替换 TOCTOU。
    /// </summary>
    /// <param name="directoryPath">待清理目录路径。</param>
    /// <param name="parentFinalPath">已核验且已锁定的父目录规范路径。</param>
    private static void DeleteDirectoryNoFollow(string directoryPath, string parentFinalPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            _ = VerifyDirectoryHandleAndGetFinalPath(directoryPath, parentFinalPath);
            foreach (var childFile in Directory.EnumerateFiles(directoryPath))
            {
                File.Delete(childFile);
            }

            foreach (var childDir in Directory.EnumerateDirectories(directoryPath))
            {
                if (IsReparsePointEntry(childDir))
                {
                    throw new UnauthorizedAccessException($"Refusing to traverse reparse point during artifact deletion: '{Path.GetFileName(childDir)}'.");
                }

                DeleteDirectoryNoFollow(childDir, parentFinalPath);
            }

            Directory.Delete(directoryPath, recursive: false);
            return;
        }

        using var dirHandle = OpenLockedVerifiedDirectoryHandle(
            directoryPath,
            expectedParentFinalPath: parentFinalPath,
            requestDeleteAccess: true,
            out var finalDirPath);

        DeleteVerifiedDirectoryHandle(dirHandle, finalDirPath);
    }

    /// <summary>
    /// 以 <c>FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS</c> 且不含 <c>FILE_SHARE_DELETE</c> 打开并锁定目录句柄，
    /// 阻断清理期间并发重命名或 junction 替换，同时核验非重解析点与父目录边界。
    /// </summary>
    /// <param name="directoryPath">目标目录路径。</param>
    /// <param name="expectedParentFinalPath">可选已核验父目录规范路径。</param>
    /// <param name="requestDeleteAccess">是否同时请求 <c>DELETE</c> 权限以支持直接句柄标记删除。</param>
    /// <param name="finalDirPath">输出的内核规范最终路径。</param>
    /// <returns>已校验且锁定防重命名的目录内核句柄。</returns>
    private static SafeFileHandle OpenLockedVerifiedDirectoryHandle(
        string directoryPath,
        string? expectedParentFinalPath,
        bool requestDeleteAccess,
        out string finalDirPath)
    {
        // 只请求读取属性时，Windows 不检查共享方式，起不到锁定作用；加上列目录权限才能真正挡住改名与替换。
        var access = FileReadAttributes | FileListDirectory | (requestDeleteAccess ? DeleteAccess : 0);
        var dirHandle = OpenWindowsHandleNoFollow(
            directoryPath,
            access,
            FileShareReadWrite,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint);
        try
        {
            if (!GetFileInformationByHandle(dirHandle, out var dirInfo))
            {
                throw new IOException($"Unable to inspect directory handle during deletion: '{Path.GetFileName(directoryPath)}'.");
            }

            if ((dirInfo.FileAttributes & FileAttributeReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException($"Refusing to traverse reparse point during artifact deletion: '{Path.GetFileName(directoryPath)}'.");
            }

            finalDirPath = GetWindowsFinalPath(dirHandle);
            if (expectedParentFinalPath is not null)
            {
                EnsureConfinedPath(finalDirPath, expectedParentFinalPath);
            }

            return dirHandle;
        }
        catch
        {
            dirHandle.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 在已通过非重解析点、父目录边界核验且无 <c>FILE_SHARE_DELETE</c> 锁定的目录句柄上，
    /// 逐项通过独立句柄清理全部子项并直接在原句柄上标记删除（零路径二次解析）。
    /// </summary>
    /// <param name="dirHandle">已持有 <c>DELETE</c> 权限且已完成核验与锁定的目录句柄。</param>
    /// <param name="finalDirPath">该目录的内核规范最终路径。</param>
    private static void DeleteVerifiedDirectoryHandle(SafeFileHandle dirHandle, string finalDirPath)
    {
        foreach (var childFile in Directory.EnumerateFiles(finalDirPath))
        {
            using var fileHandle = OpenWindowsHandleNoFollow(
                childFile,
                FileReadAttributes | DeleteAccess,
                FileShareRead,
                OpenExisting,
                FileFlagOpenReparsePoint);

            if (!GetFileInformationByHandle(fileHandle, out var fileInfo))
            {
                throw new IOException($"Unable to inspect file handle during deletion: '{Path.GetFileName(childFile)}'.");
            }

            if ((fileInfo.FileAttributes & FileAttributeDirectory) != 0)
            {
                throw new UnauthorizedAccessException($"Unexpected directory entry encountered while unlinking artifact file: '{Path.GetFileName(childFile)}'.");
            }

            // 确认该句柄规范路径严格位于当前已锁定的目录句柄之下，再直接在 FILE_FLAG_OPEN_REPARSE_POINT 句柄上标记删除（绝不跟随外部目标）。
            var finalFilePath = GetWindowsFinalPath(fileHandle);
            EnsureConfinedPath(finalFilePath, finalDirPath);
            MarkHandleForDeletion(fileHandle, Path.GetFileName(childFile));
        }

        foreach (var childDir in Directory.EnumerateDirectories(finalDirPath))
        {
            DeleteDirectoryNoFollow(childDir, finalDirPath);
        }

        MarkHandleForDeletion(dirHandle, Path.GetFileName(finalDirPath));
    }

    /// <summary>
    /// 通过 Win32 <c>SetFileInformationByHandle(FileDispositionInfo)</c> 直接在已验证的内核句柄上标记删除，避免释放句柄后按路径重开引入 TOCTOU。
    /// </summary>
    /// <param name="handle">已持有 <c>DELETE</c> 权限的内核句柄。</param>
    /// <param name="label">脱敏文件名标签。</param>
    private static void MarkHandleForDeletion(SafeFileHandle handle, string label)
    {
        var disposition = new FileDispositionInfoStruct { DeleteFile = 1 };
        if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, 1))
        {
            var err = Marshal.GetLastWin32Error();
            throw new IOException($"Failed to mark artifact handle '{label}' for deletion (Win32={err}).", new Win32Exception(err));
        }
    }

    /// <summary>
    /// 在 Windows 上使用 <c>FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS</c> 打开目录句柄并核验：
    /// 1) 句柄属性不含 <c>FILE_ATTRIBUTE_REPARSE_POINT</c>；
    /// 2) 当 <paramref name="expectedRootFinalPath"/> 非空时，内核返回的规范最终路径严格位于受控根目录之下。
    /// </summary>
    /// <param name="directoryPath">目标目录绝对路径。</param>
    /// <param name="expectedRootFinalPath">期望受控根目录规范最终路径（核验根目录本身时为 <see langword="null"/>）。</param>
    /// <returns>该目录的规范最终路径。</returns>
    private static string VerifyDirectoryHandleAndGetFinalPath(string directoryPath, string? expectedRootFinalPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            EnsureNoReparsePointOnEntry(directoryPath);
            var full = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar);
            if (expectedRootFinalPath is not null)
            {
                EnsureConfinedPath(full, expectedRootFinalPath);
            }

            return full;
        }

        using var dirHandle = OpenWindowsHandleNoFollow(
            directoryPath,
            GenericRead,
            FileShareReadWriteDelete,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint);

        if (!GetFileInformationByHandle(dirHandle, out var info))
        {
            throw new IOException($"Unable to inspect directory handle for '{Path.GetFileName(directoryPath)}'.");
        }

        if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException($"Refusing reparse point / junction inside agent artifacts: '{Path.GetFileName(directoryPath)}'.");
        }

        var finalPath = GetWindowsFinalPath(dirHandle);
        if (expectedRootFinalPath is not null)
        {
            EnsureConfinedPath(finalPath, expectedRootFinalPath);
        }

        return finalPath;
    }

    /// <summary>
    /// 对已打开的 Windows 文件句柄执行原子安全核验：
    /// 拒绝重解析点（<c>FILE_ATTRIBUTE_REPARSE_POINT</c>）、拒绝硬链接（<c>NumberOfLinks &gt; 1</c>）以及逃出受控根目录的最终路径。
    /// </summary>
    /// <param name="handle">已通过 <c>FILE_FLAG_OPEN_REPARSE_POINT</c> 打开的文件句柄。</param>
    /// <param name="fullPath">原始路径（仅用于错误说明）。</param>
    /// <param name="rootFinalPath">已核验的受控根目录最终路径。</param>
    private static void VerifyFileHandleInsideRoot(
        SafeFileHandle handle,
        string fullPath,
        string rootFinalPath)
    {
        if (!GetFileInformationByHandle(handle, out var info))
        {
            throw new IOException($"Unable to inspect file handle for artifact '{Path.GetFileName(fullPath)}'.");
        }

        if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
        {
            throw new UnauthorizedAccessException($"Refusing reparse point / symlink inside agent artifacts: '{Path.GetFileName(fullPath)}'.");
        }

        if (info.NumberOfLinks > 1)
        {
            throw new UnauthorizedAccessException($"Refusing hard-linked artifact file '{Path.GetFileName(fullPath)}' (links={info.NumberOfLinks}).");
        }

        var finalPath = GetWindowsFinalPath(handle);
        EnsureConfinedPath(finalPath, rootFinalPath);
    }

    /// <summary>调用 Win32 <c>CreateFileW</c> 以不跟随重解析点方式直接打开句柄。</summary>
    /// <param name="path">路径。</param>
    /// <param name="desiredAccess">访问掩码。</param>
    /// <param name="shareMode">共享模式。</param>
    /// <param name="creationDisposition">创建方式。</param>
    /// <param name="flagsAndAttributes">标志位。</param>
    /// <returns>有效内核句柄。</returns>
    private static SafeFileHandle OpenWindowsHandleNoFollow(
        string path,
        uint desiredAccess,
        uint shareMode,
        uint creationDisposition,
        uint flagsAndAttributes)
    {
        var handle = CreateFileW(path, desiredAccess, shareMode, nint.Zero, creationDisposition, flagsAndAttributes, nint.Zero);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException($"Failed to open artifact handle '{Path.GetFileName(path)}' (Win32={err}).", new Win32Exception(err));
        }

        return handle;
    }

    /// <summary>通过 <c>GetFinalPathNameByHandleW</c> 获取内核解析后的最终规范路径。</summary>
    /// <param name="handle">已打开句柄。</param>
    /// <returns>去尾部斜杠的规范路径。</returns>
    private static unsafe string GetWindowsFinalPath(SafeFileHandle handle)
    {
        var required = GetFinalPathNameByHandleW(handle, null, 0, FileNameNormalized);
        if (required == 0)
        {
            throw new IOException($"GetFinalPathNameByHandleW failed (Win32={Marshal.GetLastWin32Error()}).");
        }

        var buffer = new char[required + 1];
        fixed (char* ptr = buffer)
        {
            var written = GetFinalPathNameByHandleW(handle, ptr, (uint)buffer.Length, FileNameNormalized);
            if (written == 0 || written >= buffer.Length)
            {
                throw new IOException($"GetFinalPathNameByHandleW failed while reading path (Win32={Marshal.GetLastWin32Error()}).");
            }

            return new string(ptr, 0, (int)written).TrimEnd(Path.DirectorySeparatorChar);
        }
    }

    /// <summary>
    /// 校验目标路径严格位于受控根目录之下，杜绝路径穿越。
    /// </summary>
    /// <param name="candidateFullPath">候选绝对路径。</param>
    /// <param name="rootFullPath">受控根目录绝对路径。</param>
    private static void EnsureConfinedPath(string candidateFullPath, string rootFullPath)
    {
        var rootWithSep = rootFullPath.EndsWith(Path.DirectorySeparatorChar)
            ? rootFullPath
            : rootFullPath + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!candidateFullPath.StartsWith(rootWithSep, comparison))
        {
            throw new UnauthorizedAccessException("Artifact path escapes the sandboxed agent-artifacts root.");
        }
    }

    /// <summary>
    /// 判断文件系统项是否带有重解析点属性。
    /// </summary>
    /// <param name="path">路径。</param>
    /// <returns>是重解析点返回 <see langword="true"/>。</returns>
    private static bool IsReparsePointEntry(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>
    /// 拒绝任何带有重解析点属性（符号链接或目录联接）的文件系统项。
    /// </summary>
    /// <param name="path">文件或目录绝对路径。</param>
    private static void EnsureNoReparsePointOnEntry(string path)
    {
        if (IsReparsePointEntry(path))
        {
            throw new UnauthorizedAccessException($"Refusing reparse point / symlink inside agent artifacts: '{Path.GetFileName(path)}'.");
        }
    }

    /// <summary>
    /// 严格统计目录内普通文件累计字节数（Windows 上逐个以 <c>FILE_FLAG_OPEN_REPARSE_POINT</c> 打开句柄校验重解析点、硬链接与规范沙箱边界并直接从句柄读取大小，
    /// 彻底消除路径级 <c>FileInfo.Length</c> TOCTOU；遇 I/O 或权限异常 Fail-Closed 抛出，绝不低估配额）。
    /// </summary>
    /// <param name="dir">起始目录路径。</param>
    /// <param name="rootFinalPath">已核验根目录规范路径。</param>
    /// <returns>累计字节数。</returns>
    private long ComputeDirectoryBytesStrict(string dir, string rootFinalPath)
    {
        if (!Directory.Exists(dir))
        {
            return 0;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var isRoot = string.Equals(
            Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(ArtifactsRootDirectory).TrimEnd(Path.DirectorySeparatorChar),
            comparison);
        _ = VerifyDirectoryHandleAndGetFinalPath(dir, isRoot ? null : rootFinalPath);

        long total = 0;
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            if (OperatingSystem.IsWindows())
            {
                using var handle = OpenWindowsHandleNoFollow(
                    file,
                    FileReadAttributes,
                    FileShareReadWriteDelete,
                    OpenExisting,
                    FileFlagOpenReparsePoint);
                if (!GetFileInformationByHandle(handle, out var info))
                {
                    throw new IOException($"Unable to inspect file handle during quota computation: '{Path.GetFileName(file)}'.");
                }

                if ((info.FileAttributes & FileAttributeReparsePoint) != 0)
                {
                    throw new UnauthorizedAccessException($"Refusing reparse point inside artifact quota scope: '{Path.GetFileName(file)}'.");
                }

                if (info.NumberOfLinks > 1)
                {
                    throw new UnauthorizedAccessException($"Refusing hard-linked artifact file during quota computation: '{Path.GetFileName(file)}' (links={info.NumberOfLinks}).");
                }

                var finalFilePath = GetWindowsFinalPath(handle);
                EnsureConfinedPath(finalFilePath, rootFinalPath);
                total += ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
            }
            else
            {
                var fi = new FileInfo(file);
                if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new UnauthorizedAccessException($"Refusing reparse point inside artifact quota scope: '{fi.Name}'.");
                }

                total += fi.Length;
            }
        }

        foreach (var subDir in Directory.EnumerateDirectories(dir))
        {
            // 递归入口会立即以 FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS 打开句柄核验非重解析点与沙箱边界。
            total += ComputeDirectoryBytesStrict(subDir, rootFinalPath);
        }

        return total;
    }

    /// <summary>
    /// 校验分类目录段仅含小写 ASCII 字母、数字与连字符。
    /// </summary>
    /// <param name="segment">原始段。</param>
    /// <param name="paramName">参数名。</param>
    /// <returns>规范化小写段。</returns>
    private static string ValidateTokenSegment(string segment, string paramName)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            throw new ArgumentException("Segment must not be empty.", paramName);
        }

        var trimmed = segment.Trim().ToLowerInvariant();
        if (trimmed.Length > 32 || !trimmed.All(static c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
        {
            throw new ArgumentException($"Invalid artifact segment '{segment}'.", paramName);
        }

        return trimmed;
    }

    /// <summary>
    /// 校验文件扩展名为安全 ASCII 扩展名（如 <c>.png</c>、<c>.json</c>、<c>.txt</c>）。
    /// </summary>
    /// <param name="extension">原始扩展名。</param>
    /// <returns>带前导点的小写扩展名。</returns>
    private static string ValidateExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            throw new ArgumentException("Extension must not be empty.", nameof(extension));
        }

        var ext = extension.Trim().ToLowerInvariant();
        if (!ext.StartsWith('.'))
        {
            ext = "." + ext;
        }

        if (ext.Length is < 2 or > 12 || !ext[1..].All(static c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9')))
        {
            throw new ArgumentException($"Invalid artifact extension '{extension}'.", nameof(extension));
        }

        return ext;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        char* lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FileDispositionInfoStruct lpFileInformation,
        uint dwBufferSize);

    /// <summary>
    /// Win32 <c>FILE_DISPOSITION_INFO</c> 结构体映射（单字节布尔标志，用于在已打开句柄上直接标记删除）。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoStruct
    {
        /// <summary>非零表示句柄关闭时立即删除该目录项。</summary>
        public byte DeleteFile;
    }

    /// <summary>
    /// Win32 <c>BY_HANDLE_FILE_INFORMATION</c> 结构体映射（严格 4 字节对齐 52 字节布局，用于检查 <c>NumberOfLinks</c> 硬链接计数与重解析点属性）。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        /// <summary>文件属性位掩码。</summary>
        public uint FileAttributes;

        /// <summary>创建时间低 32 位。</summary>
        public uint CreationTimeLow;

        /// <summary>创建时间高 32 位。</summary>
        public uint CreationTimeHigh;

        /// <summary>最后访问时间低 32 位。</summary>
        public uint LastAccessTimeLow;

        /// <summary>最后访问时间高 32 位。</summary>
        public uint LastAccessTimeHigh;

        /// <summary>最后写入时间低 32 位。</summary>
        public uint LastWriteTimeLow;

        /// <summary>最后写入时间高 32 位。</summary>
        public uint LastWriteTimeHigh;

        /// <summary>卷序列号。</summary>
        public uint VolumeSerialNumber;

        /// <summary>文件大小高 32 位。</summary>
        public uint FileSizeHigh;

        /// <summary>文件大小低 32 位。</summary>
        public uint FileSizeLow;

        /// <summary>指向该文件的硬链接数量。</summary>
        public uint NumberOfLinks;

        /// <summary>文件索引高 32 位。</summary>
        public uint FileIndexHigh;

        /// <summary>文件索引低 32 位。</summary>
        public uint FileIndexLow;
    }
}

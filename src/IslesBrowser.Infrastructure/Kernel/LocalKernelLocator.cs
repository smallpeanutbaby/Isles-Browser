using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using IslesBrowser.Core.Kernel;

namespace IslesBrowser.Infrastructure.Kernel;

/// <summary>
/// 在本机定位 Isles Browser Chromium 内核可执行文件，实现壳核分离部署。
/// 查找顺序：
/// 1. 设置中显式指定的 <c>KernelPath</c>（目录或 <c>chrome.exe</c> 路径）；
/// 2. 程序目录下的 <c>kernel\chrome.exe</c>；
/// 3. 开发仓库根目录下的 <c>kernel\current\chrome.exe</c>；
/// 4. 环境变量 <c>ISLES_KERNEL_PATH</c> 指定的目录或 <c>chrome.exe</c> 路径。
/// </summary>
public sealed class LocalKernelLocator : IKernelLocator
{
    /// <summary>
    /// 用于覆盖或兜底定位 Chromium 内核路径的环境变量名。
    /// </summary>
    public const string KernelPathEnvironmentVariable = "ISLES_KERNEL_PATH";

    private static readonly string[] RequiredKernelSiblings =
    [
        "chrome.dll",
        "resources.pak",
        "icudtl.dat",
    ];

    private readonly string _appBaseDirectory;
    private readonly Func<string, string?> _environmentReader;

    /// <summary>
    /// 初始化本地内核发现服务。
    /// </summary>
    /// <param name="appBaseDirectory">
    /// 可选应用基准目录（测试时传入隔离目录；为空时默认使用 <see cref="AppContext.BaseDirectory"/>）。
    /// </param>
    /// <param name="environmentReader">
    /// 可选环境变量读取委托（测试时用于隔离宿主环境变量；为空时默认调用 <see cref="Environment.GetEnvironmentVariable(string)"/>）。
    /// </param>
    public LocalKernelLocator(
        string? appBaseDirectory = null,
        Func<string, string?>? environmentReader = null)
    {
        _appBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(appBaseDirectory);
        _environmentReader = environmentReader ?? Environment.GetEnvironmentVariable;
    }

    /// <inheritdoc />
    public KernelInfo? Locate(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var custom = TryResolveCandidate(configuredPath.Trim(), KernelSourceKind.Settings);
            if (custom is not null)
            {
                return custom;
            }
        }

        var localKernel = TryResolveCandidate(Path.Combine(_appBaseDirectory, "kernel"), KernelSourceKind.AppDirectory);
        if (localKernel is not null)
        {
            return localKernel;
        }

        var dir = new DirectoryInfo(_appBaseDirectory);
        for (var depth = 0; depth < 6 && dir is not null; depth++, dir = dir.Parent)
        {
            var devKernel = TryResolveCandidate(Path.Combine(dir.FullName, "kernel", "current"), KernelSourceKind.RepoCurrent);
            if (devKernel is not null)
            {
                return devKernel;
            }
        }

        var envPath = _environmentReader(KernelPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            var fromEnv = TryResolveCandidate(envPath.Trim(), KernelSourceKind.EnvironmentVariable);
            if (fromEnv is not null)
            {
                return fromEnv;
            }
        }

        return null;
    }

    /// <summary>
    /// 校验单个候选路径是否为有效的 Chromium 内核可执行文件（通过 <see cref="PEReader"/> 校验完整 PE 结构及必需同级运行时文件），并读取版本与编解码清单信息。
    /// </summary>
    /// <param name="candidatePath">
    /// 候选目录或可执行文件路径。
    /// </param>
    /// <param name="source">
    /// 强类型命中来源枚举。
    /// </param>
    /// <returns>
    /// 解析成功返回 <see cref="KernelInfo"/>，不存在或未通过内核校验时返回 <see langword="null"/>。
    /// </returns>
    private static KernelInfo? TryResolveCandidate(string candidatePath, KernelSourceKind source)
    {
        string exePath;
        try
        {
            if (File.Exists(candidatePath))
            {
                exePath = Path.GetFullPath(candidatePath);
            }
            else if (Directory.Exists(candidatePath))
            {
                exePath = Path.Combine(Path.GetFullPath(candidatePath), "chrome.exe");
                if (!File.Exists(exePath))
                {
                    return null;
                }
            }
            else
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UnauthorizedAccessException)
        {
            return null;
        }

        if (!IsValidKernelExecutable(exePath))
        {
            return null;
        }

        var folder = Path.GetDirectoryName(exePath) ?? string.Empty;
        var (manifestVersion, codecProfile) = ReadKernelManifest(Path.Combine(folder, "kernel.json"));
        var fileVersion = TryReadFileVersion(exePath);
        var version = !string.IsNullOrWhiteSpace(fileVersion)
            ? fileVersion
            : (!string.IsNullOrWhiteSpace(manifestVersion) ? manifestVersion : "unknown");

        return new KernelInfo(exePath, version, codecProfile, source);
    }

    /// <summary>
    /// 通过 <see cref="PEReader"/> 验证候选文件为完整合法的 Windows PE 可执行映像（非 DLL），
    /// 并校验同目录存在 Chromium 必需的内核运行时文件（<c>chrome.dll</c>、<c>resources.pak</c>、<c>icudtl.dat</c>）。
    /// </summary>
    /// <param name="exePath">
    /// 候选可执行文件绝对路径。
    /// </param>
    /// <returns>
    /// 通过完整 PE 结构与 Chromium 内核同级文件检查返回 <see langword="true"/>，否则返回 <see langword="false"/>。
    /// </returns>
    private static bool IsValidKernelExecutable(string exePath)
    {
        if (!Path.GetExtension(exePath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var folder = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(folder))
        {
            return false;
        }

        foreach (var sibling in RequiredKernelSiblings)
        {
            var siblingPath = Path.Combine(folder, sibling);
            if (!File.Exists(siblingPath))
            {
                return false;
            }
        }

        try
        {
            using var stream = File.OpenRead(exePath);
            using var peReader = new PEReader(stream, PEStreamOptions.Default);
            var headers = peReader.PEHeaders;
            return headers.PEHeader is not null &&
                   headers.CoffHeader is not null &&
                   !headers.IsDll &&
                   headers.SectionHeaders.Length > 0;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 读取可执行文件的 PE <c>FileVersion</c> 元数据。
    /// </summary>
    /// <param name="exePath">
    /// 可执行文件绝对路径。
    /// </param>
    /// <returns>
    /// 版本字符串；无法读取或为空时返回 <see langword="null"/>。
    /// </returns>
    private static string? TryReadFileVersion(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            return string.IsNullOrWhiteSpace(info.FileVersion) ? null : info.FileVersion.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 从内核同目录下的 <c>kernel.json</c>（由 <c>sync-kernel.ps1</c> 生成）读取版本号与编解码类型。
    /// </summary>
    /// <param name="manifestPath">
    /// <c>kernel.json</c> 文件路径。
    /// </param>
    /// <returns>
    /// 包含清单版本号与 <see cref="KernelCodecProfile"/> 的元组；非 JSON 对象或读取失败时返回未知。
    /// </returns>
    private static (string? Version, KernelCodecProfile CodecProfile) ReadKernelManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return (null, KernelCodecProfile.Unknown);
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, KernelCodecProfile.Unknown);
            }

            string? version = root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;

            var profile = KernelCodecProfile.Unknown;
            if (root.TryGetProperty("codecProfile", out var c) && c.ValueKind == JsonValueKind.String)
            {
                profile = c.GetString()?.ToLowerInvariant() switch
                {
                    "oss" => KernelCodecProfile.Oss,
                    "full" => KernelCodecProfile.Full,
                    _ => KernelCodecProfile.Unknown,
                };
            }

            return (version, profile);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return (null, KernelCodecProfile.Unknown);
        }
    }
}

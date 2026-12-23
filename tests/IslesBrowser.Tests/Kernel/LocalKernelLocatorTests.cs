using System.Buffers.Binary;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Infrastructure.Kernel;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// <see cref="LocalKernelLocator"/> 内核查找优先级、强类型来源枚举、<c>ISLES_KERNEL_PATH</c> 环境变量兜底、
/// 完整 PE 结构校验、Chromium 同级运行时校验与清单解析的单元测试。
/// </summary>
public sealed class LocalKernelLocatorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-kernel-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证自定义内核目录中包含真实合法 PE 可执行文件、Chromium 必需同级文件与 <c>kernel.json</c> 清单时能被正确识别。
    /// </summary>
    [Fact]
    public void Locate_ReadsCustomDirectoryAndKernelManifest()
    {
        var kernelDir = Path.Combine(_tempDir, "custom-kernel");
        var exe = CreateValidKernelDirectory(kernelDir);
        File.WriteAllText(
            Path.Combine(kernelDir, "kernel.json"),
            """{"version":"159.0.8154.59","codecProfile":"oss"}""");

        var locator = new LocalKernelLocator(Path.Combine(_tempDir, "empty-app"), _ => null);
        var found = locator.Locate(kernelDir);

        Assert.NotNull(found);
        Assert.Equal(Path.GetFullPath(exe), found.ExecutablePath);
        Assert.False(string.IsNullOrWhiteSpace(found.Version));
        Assert.Equal(KernelCodecProfile.Oss, found.CodecProfile);
        Assert.Equal(KernelSourceKind.Settings, found.Source);
    }

    /// <summary>
    /// 验证在配置路径、程序目录与仓库目录均未命中时，能够通过环境变量 <c>ISLES_KERNEL_PATH</c> 兜底定位并标记对应来源。
    /// </summary>
    [Fact]
    public void Locate_FallsBackToIslesKernelPathEnvironmentVariable()
    {
        var envKernelDir = Path.Combine(_tempDir, "env-kernel");
        var exe = CreateValidKernelDirectory(envKernelDir);

        var locator = new LocalKernelLocator(
            Path.Combine(_tempDir, "empty-app"),
            name => string.Equals(name, LocalKernelLocator.KernelPathEnvironmentVariable, StringComparison.Ordinal)
                ? envKernelDir
                : null);

        var found = locator.Locate(null);

        Assert.NotNull(found);
        Assert.Equal(Path.GetFullPath(exe), found.ExecutablePath);
        Assert.Equal(KernelSourceKind.EnvironmentVariable, found.Source);
    }

    /// <summary>
    /// 验证非可执行文件、仅含 68 字节头部的伪造 PE 以及缺少 Chromium 同级文件的普通 PE 程序（如桌面壳子本身）均被拒绝。
    /// </summary>
    [Fact]
    public void Locate_RejectsNonExecutableTruncatedPeAndNonChromiumExecutables()
    {
        Directory.CreateDirectory(_tempDir);
        var readme = Path.Combine(_tempDir, "README.md");
        var json = Path.Combine(_tempDir, "stylecop.json");
        var fakeExe = Path.Combine(_tempDir, "fake.exe");
        var headerOnlyPeDir = Path.Combine(_tempDir, "header-only-pe");
        var desktopExe = Path.Combine(AppContext.BaseDirectory, "IslesBrowser.Desktop.exe");

        File.WriteAllText(readme, "# readme");
        File.WriteAllText(json, "{}");
        File.WriteAllText(fakeExe, "not a pe binary");

        Directory.CreateDirectory(headerOnlyPeDir);
        File.WriteAllBytes(Path.Combine(headerOnlyPeDir, "chrome.exe"), CreateHeaderOnlyInvalidPeBytes());
        File.WriteAllText(Path.Combine(headerOnlyPeDir, "chrome.dll"), "x");
        File.WriteAllText(Path.Combine(headerOnlyPeDir, "resources.pak"), "x");
        File.WriteAllText(Path.Combine(headerOnlyPeDir, "icudtl.dat"), "x");

        var standalonePe = Path.Combine(_tempDir, "standalone.exe");
        File.Copy(desktopExe, standalonePe, overwrite: true);

        var locator = new LocalKernelLocator(Path.Combine(_tempDir, "empty-app"), _ => null);

        Assert.Null(locator.Locate(readme));
        Assert.Null(locator.Locate(json));
        Assert.Null(locator.Locate(fakeExe));
        Assert.Null(locator.Locate(headerOnlyPeDir));
        Assert.Null(locator.Locate(standalonePe));
        Assert.Null(locator.Locate(desktopExe));
    }

    /// <summary>
    /// 验证 <c>kernel.json</c> 根节点为数组或原始值时不会抛出异常，而是安全回退为未知编解码类型。
    /// </summary>
    [Fact]
    public void Locate_HandlesNonObjectKernelManifestGracefully()
    {
        var kernelDir = Path.Combine(_tempDir, "array-manifest");
        CreateValidKernelDirectory(kernelDir);
        File.WriteAllText(Path.Combine(kernelDir, "kernel.json"), "[1, 2, 3]");

        var locator = new LocalKernelLocator(Path.Combine(_tempDir, "empty-app"), _ => null);
        var found = locator.Locate(kernelDir);

        Assert.NotNull(found);
        Assert.Equal(KernelCodecProfile.Unknown, found.CodecProfile);
    }

    /// <summary>
    /// 验证候选目录与环境变量均无内核时返回 <see langword="null"/>。
    /// </summary>
    [Fact]
    public void Locate_ReturnsNullWhenNoKernelExists()
    {
        var locator = new LocalKernelLocator(Path.Combine(_tempDir, "missing-app"), _ => null);
        var found = locator.Locate(Path.Combine(_tempDir, "nonexistent"));

        Assert.Null(found);
    }

    /// <summary>
    /// 清理测试创建的临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 在指定目录中使用真实有效的 Windows PE 可执行映像和 Chromium 必需同级文件构造测试内核目录。
    /// </summary>
    /// <param name="directory">目标内核目录路径。</param>
    /// <returns>生成的 <c>chrome.exe</c> 路径。</returns>
    private static string CreateValidKernelDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        var realPe = Path.Combine(AppContext.BaseDirectory, "IslesBrowser.Desktop.exe");
        Assert.True(File.Exists(realPe), $"Expected real PE fixture at '{realPe}'.");

        var exe = Path.Combine(directory, "chrome.exe");
        File.Copy(realPe, exe, overwrite: true);
        File.WriteAllText(Path.Combine(directory, "chrome.dll"), "stub");
        File.WriteAllText(Path.Combine(directory, "resources.pak"), "stub");
        File.WriteAllText(Path.Combine(directory, "icudtl.dat"), "stub");
        return exe;
    }

    /// <summary>
    /// 生成仅含 DOS 头与 <c>PE\0\0</c> 签名、但缺少后续 COFF/Optional/Section 结构的 68 字节非法 PE 样本（应被 <c>PEReader</c> 拒绝）。
    /// </summary>
    /// <returns>68 字节不完整 PE 头数组。</returns>
    private static byte[] CreateHeaderOnlyInvalidPeBytes()
    {
        var bytes = new byte[68];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(60, 4), 64);
        bytes[64] = (byte)'P';
        bytes[65] = (byte)'E';
        bytes[66] = 0;
        bytes[67] = 0;
        return bytes;
    }
}

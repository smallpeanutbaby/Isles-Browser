using System.Diagnostics;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 针对 <c>kernel/scripts/sync-kernel.ps1</c> 与 <c>kernel/scripts/fetch-chromium.ps1</c> 的隔离自动化脚本测试。
/// </summary>
public sealed class KernelScriptsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-scripts-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <c>sync-kernel.ps1</c> 完整同步与回滚主流程，并拒绝缺 <c>ffmpeg.dll</c>、非对象清单、非字符串版本与版本不匹配的回滚目录。
    /// </summary>
    [Fact]
    public void SyncKernelScript_ValidatesSyncAndRejectsInvalidRollbackManifests()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "sync-kernel.ps1");
        var kernelRoot = Path.Combine(_tempDir, "kernel-root");
        var sourceOut = Path.Combine(_tempDir, "build-out");
        Directory.CreateDirectory(kernelRoot);
        Directory.CreateDirectory(sourceOut);

        var realExe = Path.Combine(AppContext.BaseDirectory, "IslesBrowser.Desktop.exe");
        var fileVersion = FileVersionInfo.GetVersionInfo(realExe).FileVersion!.Trim();

        // 1. 构造完整源目录并执行一次同步 -> 应成功生成 kernel\current
        PopulateKernelDir(sourceOut, realExe, fileVersion);
        File.WriteAllText(Path.Combine(sourceOut, "args.gn"), "proprietary_codecs = false\n");

        var (rcSync, outSync) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rcSync == 0, outSync);
        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "ffmpeg.dll")));

        // 2. 缺 ffmpeg.dll 的构建目录必须同步失败
        var missingFfmpeg = Path.Combine(_tempDir, "build-missing-ffmpeg");
        PopulateKernelDir(missingFfmpeg, realExe, fileVersion);
        File.Delete(Path.Combine(missingFfmpeg, "ffmpeg.dll"));
        var (rcMissing, _) = RunPowerShell(scriptPath, $"-From \"{missingFfmpeg}\" -KernelRoot \"{kernelRoot}\"");
        Assert.NotEqual(0, rcMissing);

        // 3. 回滚目录的 kernel.json 分别测试：数组根、数字 version、与 EXE 不一致的版本 -> 全部拒绝
        var previousDir = Path.Combine(kernelRoot, "previous");
        PopulateKernelDir(previousDir, realExe, fileVersion);
        string[] badManifests =
        [
            """[{"version":"1.0.0.0"}]""",
            """{"version":42}""",
            """{"version":"999.0.0.0"}""",
        ];

        foreach (var manifest in badManifests)
        {
            File.WriteAllText(Path.Combine(previousDir, "kernel.json"), manifest);
            var (rcBad, outBad) = RunPowerShell(scriptPath, $"-Rollback -KernelRoot \"{kernelRoot}\"");
            Assert.True(rcBad != 0, $"Expected rollback to reject manifest {manifest}, output: {outBad}");
        }

        // 4. 补回匹配版本的合法 JSON 对象后回滚应成功
        File.WriteAllText(Path.Combine(previousDir, "kernel.json"), $"{{\"version\":\"{fileVersion}\"}}");
        var (rcOk, outOk) = RunPowerShell(scriptPath, $"-Rollback -KernelRoot \"{kernelRoot}\"");
        Assert.True(rcOk == 0, outOk);
    }

    /// <summary>
    /// 验证 <c>fetch-chromium.ps1</c> 拒绝非法版本标签，且未传 <c>-ForceReset</c> 时不会生成破坏性 <c>gclient</c> 强制重置参数。
    /// </summary>
    [Fact]
    public void FetchChromiumScript_RejectsInvalidTagAndGatesDestructiveSyncFlags()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "fetch-chromium.ps1");

        var (rcInvalid, _) = RunPowerShell(scriptPath, "-Tag \"not-a-version\"");
        Assert.NotEqual(0, rcInvalid);

        // 直接检查脚本中仅在 $switched -and $ForceReset 同时成立时附加 --reset --force -D。
        var text = File.ReadAllText(scriptPath);
        Assert.Contains("if ($switched -and $ForceReset)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("if ($switched) { \"--nohooks --no-history -j 8 --reset --force -D\" }", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// 清理测试临时目录。
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// 在目标目录填充 <c>sync-kernel.ps1</c> 所需的全套非空必需文件。
    /// </summary>
    /// <param name="dir">
    /// 目标目录。
    /// </param>
    /// <param name="realExe">
    /// 真实 PE 可执行文件来源。
    /// </param>
    /// <param name="fileVersion">
    /// 可执行文件版本号，用于生成对应 manifest 文件名。
    /// </param>
    private static void PopulateKernelDir(string dir, string realExe, string fileVersion)
    {
        Directory.CreateDirectory(dir);
        File.Copy(realExe, Path.Combine(dir, "chrome.exe"), overwrite: true);
        string[] requiredFiles =
        [
            "chrome.dll",
            "chrome_elf.dll",
            "ffmpeg.dll",
            $"{fileVersion}.manifest",
            "resources.pak",
            "chrome_100_percent.pak",
            "chrome_200_percent.pak",
            "icudtl.dat",
            "v8_context_snapshot.bin",
        ];

        foreach (var file in requiredFiles)
        {
            File.WriteAllText(Path.Combine(dir, file), "stub");
        }
    }

    /// <summary>
    /// 使用本地 Windows PowerShell 执行指定脚本并返回退出码与合并输出。
    /// </summary>
    /// <param name="scriptPath">
    /// 脚本绝对路径。
    /// </param>
    /// <param name="arguments">
    /// 传给脚本的命令行参数字符串。
    /// </param>
    /// <returns>
    /// 包含退出码与标准输出/错误合并文本的元组。
    /// </returns>
    private static (int ExitCode, string Output) RunPowerShell(string scriptPath, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" {arguments}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start powershell.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout + "\n" + stderr);
    }

    /// <summary>
    /// 从测试输出目录向上查找仓库根目录（包含 <c>IslesBrowser.sln</c>）。
    /// </summary>
    /// <returns>
    /// 仓库根目录绝对路径。
    /// </returns>
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "IslesBrowser.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate IslesBrowser.sln from test output directory.");
    }
}

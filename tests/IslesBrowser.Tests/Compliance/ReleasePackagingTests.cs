using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace IslesBrowser.Tests.Compliance;

/// <summary>
/// 自动化发布资源打包脚本（<c>scripts/package-release.ps1</c>）与 GitHub Release 工作流
/// （<c>.github/workflows/release.yml</c>）的端到端合规门禁、校验和及供应链安全守卫测试。
/// </summary>
public sealed partial class ReleasePackagingTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-release-test-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <c>scripts/package-release.ps1</c> 正确打包便携版 ZIP、剔除 <c>.pdb</c> 调试符号、
    /// 生成可自验的 <c>SHA256SUMS.txt</c>、<c>release-notes.md</c> 与归档内 <c>RELEASE-MANIFEST.json</c>，
    /// 并在遇到非法版本号、缺失必需合规文件或含 <c>widevinecdm.dll</c> 时严格 Fail-Closed 拒绝打包。
    /// </summary>
    [Fact]
    public void PackageReleaseScript_ValidatesComplianceStripsPdbsAndProducesVerifiedArchives()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "scripts", "package-release.ps1");
        Assert.True(File.Exists(scriptPath));

        var fakeDesktop = Path.Combine(_tempDir, "fake-desktop");
        var fakeCli = Path.Combine(_tempDir, "fake-cli");
        var outDir = Path.Combine(_tempDir, "out-valid");
        PopulateFakePublishTrees(fakeDesktop, fakeCli);

        // 放入 .pdb 与程序集 XML 文档验证打包时被自动剔除，绝不进入发行包。
        File.WriteAllText(Path.Combine(fakeDesktop, "IslesBrowser.Desktop.pdb"), "debug-symbols");
        File.WriteAllText(Path.Combine(fakeDesktop, "IslesBrowser.Desktop.xml"), "<doc />");
        File.WriteAllText(Path.Combine(fakeCli, "isles.xml"), "<doc />");

        // 1. 合法打包
        var (rcOk, outOk) = RunPowerShell(
            scriptPath,
            $"-Version v0.2.0 -Flavor aot -OutputDir \"{outDir}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.True(rcOk == 0, outOk);

        var zipPath = Path.Combine(outDir, "IslesBrowser-0.2.0-win-x64-portable.zip");
        var sumsPath = Path.Combine(outDir, "SHA256SUMS.txt");
        var notesPath = Path.Combine(outDir, "release-notes.md");
        Assert.True(File.Exists(zipPath));
        Assert.True(File.Exists(sumsPath));
        Assert.True(File.Exists(notesPath));

        // 核对 SHA256SUMS.txt 与实际 zip 哈希一致
        var expectedHash = ComputeSha256Lower(zipPath);
        var sumsText = File.ReadAllText(sumsPath).Trim();
        Assert.Equal($"{expectedHash}  IslesBrowser-0.2.0-win-x64-portable.zip", sumsText);
        Assert.Contains(expectedHash, File.ReadAllText(notesPath), StringComparison.Ordinal);

        // 核对 ZIP 内容：必需文件齐全、含合法 RELEASE-MANIFEST.json、不含 .pdb
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var names = archive.Entries.Select(e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("IslesBrowser.Desktop.exe", names);
            Assert.Contains("isles.exe", names);
            Assert.Contains("e_sqlite3.dll", names);
            Assert.Contains("LICENSE", names);
            Assert.Contains("NOTICE", names);
            Assert.Contains("THIRD-PARTY-NOTICES.md", names);
            Assert.Contains("automation/isles-runtime.mjs", names);
            Assert.Contains("automation/runner.mjs", names);
            Assert.Contains("docs/AUTOMATION.md", names);
            Assert.Contains("docs/ROADMAP.md", names);
            Assert.Contains("docs/ROADMAP.en.md", names);
            Assert.Contains("docs/openapi.yaml", names);
            Assert.Contains("docs/assets/hero-dark.svg", names);
            Assert.Contains("docs/assets/hero-light.svg", names);
            Assert.Contains("sdk/typescript/isles-client.mjs", names);
            Assert.Contains("sdk/typescript/isles-client.d.ts", names);
            Assert.Contains("sdk/python/isles_browser/client.py", names);
            Assert.Contains("extensions/isles-agent-sidepanel/manifest.json", names);
            Assert.Contains("extensions/isles-agent-sidepanel/sidepanel.js", names);
            Assert.Contains("RELEASE-MANIFEST.json", names);
            Assert.DoesNotContain(names, n => n.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("IslesBrowser.Desktop.xml", names);
            Assert.DoesNotContain("isles.xml", names);

            var manifestEntry = archive.GetEntry("RELEASE-MANIFEST.json")!;
            using var reader = new StreamReader(manifestEntry.Open());
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            Assert.Equal("0.2.0", doc.RootElement.GetProperty("version").GetString());
            Assert.Equal("portable-nativeaot", doc.RootElement.GetProperty("flavor").GetString());
            Assert.True(doc.RootElement.GetProperty("fileCount").GetInt32() >= 10);
        }

        // 2. 拒绝非法 SemVer 版本号（含尾随连字符、+build 元数据与全角数字）
        var (rcBadVer, _) = RunPowerShell(
            scriptPath,
            $"-Version \"not-a-semver\" -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-badver")}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.NotEqual(0, rcBadVer);

        var (rcTrailingDash, _) = RunPowerShell(
            scriptPath,
            $"-Version \"0.2.0-\" -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-baddash")}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.NotEqual(0, rcTrailingDash);

        var (rcBuildMeta, _) = RunPowerShell(
            scriptPath,
            $"-Version \"1.2.3+build.7\" -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-buildmeta")}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.NotEqual(0, rcBuildMeta);

        var (rcFullWidth, _) = RunPowerShell(
            scriptPath,
            $"-Version \"1.0.2\uFF11\" -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-fullwidth")}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.NotEqual(0, rcFullWidth);

        // 3. 拒绝包含专有 widevinecdm.dll 的暂存目录（Fail-Closed 合规拦截）
        var poisonedDesktop = Path.Combine(_tempDir, "poisoned-desktop");
        var poisonedCli = Path.Combine(_tempDir, "poisoned-cli");
        PopulateFakePublishTrees(poisonedDesktop, poisonedCli);
        Directory.CreateDirectory(Path.Combine(poisonedDesktop, "sub"));
        File.WriteAllText(Path.Combine(poisonedDesktop, "sub", "widevinecdm.dll"), "forbidden");

        var (rcWidevine, outWidevine) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-widevine")}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopAotDir \"{poisonedDesktop}\" -PrebuiltCliAotDir \"{poisonedCli}\"");
        Assert.NotEqual(0, rcWidevine);
        Assert.Contains("widevinecdm", outWidevine, StringComparison.OrdinalIgnoreCase);

        // 4. 拒绝缺少 e_sqlite3.dll 的 AOT 暂存目录
        var missingSqliteDesktop = Path.Combine(_tempDir, "missing-sqlite-desktop");
        var missingSqliteCli = Path.Combine(_tempDir, "missing-sqlite-cli");
        PopulateFakePublishTrees(missingSqliteDesktop, missingSqliteCli);
        File.Delete(Path.Combine(missingSqliteDesktop, "e_sqlite3.dll"));

        var (rcMissingDll, outMissingDll) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-missing")}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopAotDir \"{missingSqliteDesktop}\" -PrebuiltCliAotDir \"{missingSqliteCli}\"");
        Assert.NotEqual(0, rcMissingDll);
        Assert.Contains("e_sqlite3.dll", outMissingDll, StringComparison.OrdinalIgnoreCase);

        // 5. 验证 framework-dependent（standard）变体必须完整包含入口 .dll/.runtimeconfig.json/.deps.json 与 runtimes/win-x64/native/e_sqlite3.dll
        var stdDesktop = Path.Combine(_tempDir, "std-desktop");
        var stdCli = Path.Combine(_tempDir, "std-cli");
        PopulateFakeStandardPublishTrees(stdDesktop, stdCli);
        File.Delete(Path.Combine(stdDesktop, "IslesBrowser.Desktop.deps.json"));
        var stdOutMissingDeps = Path.Combine(_tempDir, "out-std-missing-deps");
        var (rcStdMissingDeps, outStdMissingDeps) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor standard -OutputDir \"{stdOutMissingDeps}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopStdDir \"{stdDesktop}\" -PrebuiltCliStdDir \"{stdCli}\"");
        Assert.NotEqual(0, rcStdMissingDeps);
        Assert.Contains("IslesBrowser.Desktop.deps.json", outStdMissingDeps, StringComparison.OrdinalIgnoreCase);

        File.WriteAllText(Path.Combine(stdDesktop, "IslesBrowser.Desktop.deps.json"), "{}");
        var stdOutOk = Path.Combine(_tempDir, "out-std-ok");
        var (rcStdOk, outStdOk) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor standard -OutputDir \"{stdOutOk}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopStdDir \"{stdDesktop}\" -PrebuiltCliStdDir \"{stdCli}\"");
        Assert.True(rcStdOk == 0, outStdOk);
        Assert.True(File.Exists(Path.Combine(stdOutOk, "IslesBrowser-0.2.0-win-x64-framework-dependent.zip")));

        // 6. 验证同卷批次原子性：第一变体成功但第二变体失败时，目标输出目录原有内容必须完好无损，绝不留混合版本或旧校验文件
        var atomicOut = Path.Combine(_tempDir, "out-atomic");
        Directory.CreateDirectory(atomicOut);
        var sentinelZip = Path.Combine(atomicOut, "IslesBrowser-0.2.0-win-x64-framework-dependent.zip");
        var sentinelSums = Path.Combine(atomicOut, "SHA256SUMS.txt");
        File.WriteAllText(sentinelZip, "previous-release-zip");
        File.WriteAllText(sentinelSums, "previous-sums");

        var (rcMixedFail, _) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor all -OutputDir \"{atomicOut}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopStdDir \"{stdDesktop}\" -PrebuiltCliStdDir \"{stdCli}\" -PrebuiltDesktopAotDir \"{missingSqliteDesktop}\" -PrebuiltCliAotDir \"{missingSqliteCli}\"");
        Assert.NotEqual(0, rcMixedFail);
        Assert.Equal("previous-release-zip", File.ReadAllText(sentinelZip));
        Assert.Equal("previous-sums", File.ReadAllText(sentinelSums));
        Assert.False(File.Exists(Path.Combine(atomicOut, "IslesBrowser-0.2.0-win-x64-portable.zip")));

        // 7. 验证提交阶段中故障注入回滚：锁定第二个目的 ZIP 后执行 -Flavor all 必须回滚已替换的第一个 ZIP，保持原批次完整无残留
        var rollbackOut = Path.Combine(_tempDir, "out-midcommit-rollback");
        Directory.CreateDirectory(rollbackOut);
        var prevStdZip = Path.Combine(rollbackOut, "IslesBrowser-0.2.0-win-x64-framework-dependent.zip");
        var prevAotZip = Path.Combine(rollbackOut, "IslesBrowser-0.2.0-win-x64-portable.zip");
        var prevSums = Path.Combine(rollbackOut, "SHA256SUMS.txt");
        File.WriteAllText(prevStdZip, "old-std-zip");
        File.WriteAllText(prevAotZip, "old-aot-zip");
        File.WriteAllText(prevSums, "old-sums");

        using (var lockStream = new FileStream(prevAotZip, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var (rcCommitFail, _) = RunPowerShell(
                scriptPath,
                $"-Version 0.2.0 -Flavor all -OutputDir \"{rollbackOut}\" -RepoRoot \"{repoRoot}\" -PrebuiltDesktopStdDir \"{stdDesktop}\" -PrebuiltCliStdDir \"{stdCli}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
            Assert.NotEqual(0, rcCommitFail);
        }

        Assert.Equal("old-std-zip", File.ReadAllText(prevStdZip));
        Assert.Equal("old-aot-zip", File.ReadAllText(prevAotZip));
        Assert.Equal("old-sums", File.ReadAllText(prevSums));
        Assert.Empty(Directory.GetDirectories(rollbackOut, ".rollback-*"));
        Assert.Empty(Directory.GetDirectories(rollbackOut, ".staging-*"));

        // 8. 验证预构建模式绝不会误删他人/调用方已有的 obj/aot.lock.json（同时补全必需 OpenAPI 与 SDK 契约文件）
        var fakeRepo = Path.Combine(_tempDir, "fake-repo");
        Directory.CreateDirectory(Path.Combine(fakeRepo, "src", "IslesBrowser.Desktop", "obj"));
        Directory.CreateDirectory(Path.Combine(fakeRepo, "docs"));
        Directory.CreateDirectory(Path.Combine(fakeRepo, "sdk", "typescript"));
        Directory.CreateDirectory(Path.Combine(fakeRepo, "sdk", "python", "isles_browser"));
        Directory.CreateDirectory(Path.Combine(fakeRepo, "extensions", "isles-agent-sidepanel"));
        File.Copy(Path.Combine(repoRoot, "LICENSE"), Path.Combine(fakeRepo, "LICENSE"));
        File.Copy(Path.Combine(repoRoot, "NOTICE"), Path.Combine(fakeRepo, "NOTICE"));
        File.Copy(Path.Combine(repoRoot, "THIRD-PARTY-NOTICES.md"), Path.Combine(fakeRepo, "THIRD-PARTY-NOTICES.md"));
        File.Copy(Path.Combine(repoRoot, "docs", "ROADMAP.md"), Path.Combine(fakeRepo, "docs", "ROADMAP.md"));
        File.Copy(Path.Combine(repoRoot, "docs", "ROADMAP.en.md"), Path.Combine(fakeRepo, "docs", "ROADMAP.en.md"));
        File.Copy(Path.Combine(repoRoot, "docs", "openapi.yaml"), Path.Combine(fakeRepo, "docs", "openapi.yaml"));
        File.Copy(Path.Combine(repoRoot, "sdk", "typescript", "isles-client.mjs"), Path.Combine(fakeRepo, "sdk", "typescript", "isles-client.mjs"));
        File.Copy(Path.Combine(repoRoot, "sdk", "typescript", "isles-client.d.ts"), Path.Combine(fakeRepo, "sdk", "typescript", "isles-client.d.ts"));
        File.Copy(Path.Combine(repoRoot, "sdk", "typescript", "package.json"), Path.Combine(fakeRepo, "sdk", "typescript", "package.json"));
        File.Copy(Path.Combine(repoRoot, "sdk", "python", "pyproject.toml"), Path.Combine(fakeRepo, "sdk", "python", "pyproject.toml"));
        File.Copy(Path.Combine(repoRoot, "sdk", "python", "isles_browser", "__init__.py"), Path.Combine(fakeRepo, "sdk", "python", "isles_browser", "__init__.py"));
        File.Copy(Path.Combine(repoRoot, "sdk", "python", "isles_browser", "client.py"), Path.Combine(fakeRepo, "sdk", "python", "isles_browser", "client.py"));
        foreach (var extFile in new[] { "manifest.json", "background.js", "sidepanel.html", "sidepanel.css", "sidepanel.js" })
        {
            File.Copy(
                Path.Combine(repoRoot, "extensions", "isles-agent-sidepanel", extFile),
                Path.Combine(fakeRepo, "extensions", "isles-agent-sidepanel", extFile));
        }

        var sentinelLock = Path.Combine(fakeRepo, "src", "IslesBrowser.Desktop", "obj", "aot.lock.json");
        File.WriteAllText(sentinelLock, "{\"sentinel\":true}");

        var (rcLockSafe, outLockSafe) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-locksafe")}\" -RepoRoot \"{fakeRepo}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.True(rcLockSafe == 0, outLockSafe);
        Assert.True(File.Exists(sentinelLock));

        // 9. Fail-Closed 校验：仓库缺失必需路线图或 OpenAPI/SDK 文件时必须拒绝打包而非静默跳过
        File.Delete(Path.Combine(fakeRepo, "docs", "ROADMAP.md"));
        var (rcMissingRoadmapZh, outMissingRoadmapZh) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-missing-roadmap-zh")}\" -RepoRoot \"{fakeRepo}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.NotEqual(0, rcMissingRoadmapZh);
        Assert.Contains("ROADMAP.md", outMissingRoadmapZh, StringComparison.OrdinalIgnoreCase);

        File.Copy(Path.Combine(repoRoot, "docs", "ROADMAP.md"), Path.Combine(fakeRepo, "docs", "ROADMAP.md"));
        File.Delete(Path.Combine(fakeRepo, "docs", "ROADMAP.en.md"));
        var (rcMissingRoadmapEn, outMissingRoadmapEn) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-missing-roadmap-en")}\" -RepoRoot \"{fakeRepo}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.NotEqual(0, rcMissingRoadmapEn);
        Assert.Contains("ROADMAP.en.md", outMissingRoadmapEn, StringComparison.OrdinalIgnoreCase);

        File.Copy(Path.Combine(repoRoot, "docs", "ROADMAP.en.md"), Path.Combine(fakeRepo, "docs", "ROADMAP.en.md"));
        File.Delete(Path.Combine(fakeRepo, "docs", "openapi.yaml"));
        var (rcMissingOpenApi, outMissingOpenApi) = RunPowerShell(
            scriptPath,
            $"-Version 0.2.0 -Flavor aot -OutputDir \"{Path.Combine(_tempDir, "out-missing-openapi")}\" -RepoRoot \"{fakeRepo}\" -PrebuiltDesktopAotDir \"{fakeDesktop}\" -PrebuiltCliAotDir \"{fakeCli}\"");
        Assert.NotEqual(0, rcMissingOpenApi);
        Assert.Contains("openapi.yaml", outMissingOpenApi, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 验证 <c>.github/workflows/release.yml</c> 中所有 <c>uses:</c> Action 均固定为 40 位提交 SHA、
    /// 遵循最小权限分离（顶层 <c>contents: read</c>，仅最终发布作业授予 <c>contents: write</c>）且无未隔离的 shell 插值注入。
    /// </summary>
    [Fact]
    public void ReleaseWorkflow_EnforcesPinnedActionShasLeastPrivilegeAndChecksumVerification()
    {
        var repoRoot = FindRepoRoot();
        var workflowPath = Path.Combine(repoRoot, ".github", "workflows", "release.yml");
        Assert.True(File.Exists(workflowPath));
        var yaml = File.ReadAllText(workflowPath);

        var usesMatches = UsesLineRegex().Matches(yaml);
        Assert.True(usesMatches.Count >= 5, "Expected at least 5 pinned GitHub Actions in release.yml.");
        foreach (Match match in usesMatches)
        {
            var refValue = match.Groups[1].Value;
            Assert.Matches("^[0-9a-f]{40}$", refValue);
        }

        Assert.Contains("contents: read", yaml, StringComparison.Ordinal);
        Assert.Contains("contents: write", yaml, StringComparison.Ordinal);
        Assert.Contains("sha256sum -c SHA256SUMS.txt", yaml, StringComparison.Ordinal);
        Assert.Contains("git ls-remote --tags origin", yaml, StringComparison.Ordinal);
        Assert.Contains("git/ref/tags/${RELEASE_TAG}", yaml, StringComparison.Ordinal);
        Assert.Contains("release-publish-${{ needs.build-and-package.outputs.tag }}", yaml, StringComparison.Ordinal);
        Assert.Contains("$rawTag -ne $rawTag.Trim()", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("release-assets/*.zip", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("'${{ inputs.", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("'${{ github.ref_name }}'", yaml, StringComparison.Ordinal);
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
    /// 填充模拟的 Desktop 与 CLI NativeAOT 发布输出目录。
    /// </summary>
    /// <param name="desktopDir">模拟 Desktop 输出目录。</param>
    /// <param name="cliDir">模拟 CLI 输出目录。</param>
    private static void PopulateFakePublishTrees(string desktopDir, string cliDir)
    {
        Directory.CreateDirectory(desktopDir);
        Directory.CreateDirectory(Path.Combine(cliDir, "automation", "examples"));
        File.WriteAllText(Path.Combine(desktopDir, "IslesBrowser.Desktop.exe"), "fake-desktop-binary");
        File.WriteAllText(Path.Combine(desktopDir, "e_sqlite3.dll"), "fake-sqlite-native");
        File.WriteAllText(Path.Combine(cliDir, "isles.exe"), "fake-cli-binary");
        File.WriteAllText(Path.Combine(cliDir, "automation", "isles-runtime.mjs"), "export {};");
        File.WriteAllText(Path.Combine(cliDir, "automation", "runner.mjs"), "console.log('ok');");
        File.WriteAllText(Path.Combine(cliDir, "automation", "examples", "check-fingerprint.mjs"), "export default async () => ({});");
    }

    /// <summary>
    /// 填充模拟的 framework-dependent（standard）Desktop 与 CLI 发布输出目录。
    /// </summary>
    /// <param name="desktopDir">模拟 Desktop 输出目录。</param>
    /// <param name="cliDir">模拟 CLI 输出目录。</param>
    private static void PopulateFakeStandardPublishTrees(string desktopDir, string cliDir)
    {
        PopulateFakePublishTrees(desktopDir, cliDir);
        File.Delete(Path.Combine(desktopDir, "e_sqlite3.dll"));
        Directory.CreateDirectory(Path.Combine(desktopDir, "runtimes", "win-x64", "native"));
        File.WriteAllText(Path.Combine(desktopDir, "runtimes", "win-x64", "native", "e_sqlite3.dll"), "fake-sqlite-std");
        File.WriteAllText(Path.Combine(desktopDir, "IslesBrowser.Desktop.dll"), "fake-dll");
        File.WriteAllText(Path.Combine(desktopDir, "IslesBrowser.Desktop.runtimeconfig.json"), "{}");
        File.WriteAllText(Path.Combine(desktopDir, "IslesBrowser.Desktop.deps.json"), "{}");
        File.WriteAllText(Path.Combine(desktopDir, "IslesBrowser.Core.dll"), "fake-core");
        File.WriteAllText(Path.Combine(desktopDir, "IslesBrowser.Infrastructure.dll"), "fake-infra");
        File.WriteAllText(Path.Combine(cliDir, "isles.dll"), "fake-cli-dll");
        File.WriteAllText(Path.Combine(cliDir, "isles.runtimeconfig.json"), "{}");
        File.WriteAllText(Path.Combine(cliDir, "isles.deps.json"), "{}");
    }

    /// <summary>
    /// 使用 .NET SHA-256 计算文件小写 64 位十六进制摘要。
    /// </summary>
    /// <param name="filePath">目标文件路径。</param>
    /// <returns>小写 SHA-256 十六进制字符串。</returns>
    private static string ComputeSha256Lower(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// 调用 PowerShell 执行发布脚本并限时捕获完整标准输出与错误输出。
    /// </summary>
    /// <param name="scriptPath">脚本路径。</param>
    /// <param name="arguments">参数字符串。</param>
    /// <returns>进程退出码与合并输出文本。</returns>
    private static (int ExitCode, string Output) RunPowerShell(string scriptPath, string arguments)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" {arguments}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            },
        };

        process.Start();
        var stdOutTask = process.StandardOutput.ReadToEndAsync();
        var stdErrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            throw new TimeoutException($"Timed out running {scriptPath} {arguments}");
        }

        Task.WaitAll(stdOutTask, stdErrTask);
        return (process.ExitCode, stdOutTask.Result + "\n" + stdErrTask.Result);
    }

    /// <summary>
    /// 从测试输出目录向上定位仓库根目录。
    /// </summary>
    /// <returns>仓库根目录绝对路径。</returns>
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

        throw new InvalidOperationException("Unable to locate IslesBrowser.sln.");
    }

    /// <summary>
    /// 匹配 GitHub Actions <c>uses: owner/repo@ref</c> 行。
    /// </summary>
    /// <returns>编译期正则表达式。</returns>
    [GeneratedRegex(@"^\s*uses:\s*[^@\s]+@([^\s#]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex UsesLineRegex();
}

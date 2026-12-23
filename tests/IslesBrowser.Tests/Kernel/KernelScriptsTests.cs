using System.Diagnostics;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 针对 <c>kernel/scripts/sync-kernel.ps1</c>、<c>apply-patches.ps1</c> 与 <c>fetch-chromium.ps1</c> 的隔离自动化脚本测试。
/// </summary>
public sealed class KernelScriptsTests : IDisposable
{
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromSeconds(30);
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
    /// 故障注入回归测试：当 <c>kernel\current\chrome.exe</c> 正被运行中进程锁定时，
    /// <c>sync-kernel.ps1</c> 必须拒绝覆盖并完整还原既有的 <c>kernel\previous</c> 备份目录，绝不破坏回滚点。
    /// </summary>
    [Fact]
    public void SyncKernelScript_WhenCurrentLocked_PreservesPreviousBackup()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "sync-kernel.ps1");
        var kernelRoot = Path.Combine(_tempDir, "locked-root");
        var sourceOut = Path.Combine(_tempDir, "locked-source");
        Directory.CreateDirectory(kernelRoot);
        Directory.CreateDirectory(sourceOut);

        var realExe = Path.Combine(AppContext.BaseDirectory, "IslesBrowser.Desktop.exe");
        var fileVersion = FileVersionInfo.GetVersionInfo(realExe).FileVersion!.Trim();

        PopulateKernelDir(sourceOut, realExe, fileVersion);
        var (rcFirst, outFirst) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rcFirst == 0, outFirst);
        var (rcSecond, outSecond) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rcSecond == 0, outSecond);

        var previousMarker = Path.Combine(kernelRoot, "previous", "marker.txt");
        File.WriteAllText(previousMarker, "keep-previous-backup");

        // 独占锁定 current\chrome.exe，模拟正在运行的浏览器阻断目录重命名。
        using (var _ = new FileStream(Path.Combine(kernelRoot, "current", "chrome.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var (rcLocked, _) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
            Assert.NotEqual(0, rcLocked);
        }

        Assert.True(File.Exists(previousMarker), "Expected kernel\\previous backup to be restored after failed rotation.");
        Assert.Equal("keep-previous-backup", File.ReadAllText(previousMarker));
        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "chrome.exe")));
        Assert.False(Directory.Exists(Path.Combine(kernelRoot, "previous.old")));
    }

    /// <summary>
    /// 崩溃中断恢复测试：模拟进程在重命名 <c>previous -> previous.old</c> 与 <c>current -> previous</c> 后中断（此时 <c>current</c> 缺失），
    /// 再次执行 <c>sync-kernel.ps1</c> 必须先还原半轮转状态再正常完成同步，保留原先有效的回滚版本而不丢失全部旧备份。
    /// </summary>
    [Fact]
    public void SyncKernelScript_RecoversFromInterruptedPreviousOldRotation()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "sync-kernel.ps1");
        var kernelRoot = Path.Combine(_tempDir, "crash-root");
        var sourceOut = Path.Combine(_tempDir, "crash-source");
        Directory.CreateDirectory(kernelRoot);
        Directory.CreateDirectory(sourceOut);

        var realExe = Path.Combine(AppContext.BaseDirectory, "IslesBrowser.Desktop.exe");
        var fileVersion = FileVersionInfo.GetVersionInfo(realExe).FileVersion!.Trim();

        PopulateKernelDir(sourceOut, realExe, fileVersion);
        var (rc1, out1) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rc1 == 0, out1);
        var (rc2, out2) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rc2 == 0, out2);

        // 模拟崩溃现场：previous 已被移至 previous.old，原 current 已被移至 previous（带 current-marker），current 尚未落位。
        File.WriteAllText(Path.Combine(kernelRoot, "current", "marker.txt"), "was-current");
        Directory.Move(Path.Combine(kernelRoot, "previous"), Path.Combine(kernelRoot, "previous.old"));
        Directory.Move(Path.Combine(kernelRoot, "current"), Path.Combine(kernelRoot, "previous"));

        var (rcRecover, outRecover) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rcRecover == 0, outRecover);

        // 恢复后原 current（was-current）应被正确保留在 kernel\previous 中，而不是被当成废弃备份删掉。
        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "chrome.exe")));
        Assert.Equal("was-current", File.ReadAllText(Path.Combine(kernelRoot, "previous", "marker.txt")));
        Assert.False(Directory.Exists(Path.Combine(kernelRoot, "previous.old")));
    }

    /// <summary>
    /// 首次升级中断恢复测试：仅初始化安装过 v1（此时仅有 <c>current</c>、尚无 <c>previous</c>），
    /// 首次升级到 v2 在 <c>current -&gt; previous</c> 之后、<c>current.new -&gt; current</c> 之前中断（磁盘无 <c>previous.old</c>）；
    /// 再次执行 <c>sync-kernel.ps1</c> 必须先将有效 <c>previous</c> 还原为 <c>current</c> 再完成同步，完整保留 v1 回滚点；
    /// 若缺失 <c>current</c> 且 <c>previous</c> 内容不完整则必须保留现场并报错中止。
    /// </summary>
    [Fact]
    public void SyncKernelScript_FirstUpgradeInterruptedWithoutPreviousOld_PreservesV1Rollback()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "sync-kernel.ps1");
        var kernelRoot = Path.Combine(_tempDir, "first-upgrade-root");
        var sourceOut = Path.Combine(_tempDir, "first-upgrade-source");
        Directory.CreateDirectory(kernelRoot);
        Directory.CreateDirectory(sourceOut);

        var realExe = Path.Combine(AppContext.BaseDirectory, "IslesBrowser.Desktop.exe");
        var fileVersion = FileVersionInfo.GetVersionInfo(realExe).FileVersion!.Trim();

        // 仅初始化安装一次 v1（无 previous 目录）。
        PopulateKernelDir(sourceOut, realExe, fileVersion);
        var (rc1, out1) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rc1 == 0, out1);
        Assert.False(Directory.Exists(Path.Combine(kernelRoot, "previous")));

        // 模拟首次升级到 v2 在 current -> previous 后、current.new -> current 前中断（无 previous.old）。
        File.WriteAllText(Path.Combine(kernelRoot, "current", "marker.txt"), "v1-only-backup");
        Directory.Move(Path.Combine(kernelRoot, "current"), Path.Combine(kernelRoot, "previous"));
        Directory.CreateDirectory(Path.Combine(kernelRoot, "current.new"));
        File.WriteAllText(Path.Combine(kernelRoot, "current.new", "partial.tmp"), "incomplete-v2");

        var (rcRecover, outRecover) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rcRecover == 0, outRecover);

        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "chrome.exe")));
        Assert.True(Directory.Exists(Path.Combine(kernelRoot, "previous")));
        Assert.Equal("v1-only-backup", File.ReadAllText(Path.Combine(kernelRoot, "previous", "marker.txt")));
        Assert.False(Directory.Exists(Path.Combine(kernelRoot, "previous.old")));

        // 对照：若 current 缺失且 previous 损坏（非合法内核目录），必须保留现场并中止，不可盲删 previous。
        var brokenRoot = Path.Combine(_tempDir, "broken-layout-root");
        Directory.CreateDirectory(Path.Combine(brokenRoot, "previous"));
        File.WriteAllText(Path.Combine(brokenRoot, "previous", "clue.txt"), "keep-me");
        var (rcBroken, outBroken) = RunPowerShell(scriptPath, $"-From \"{sourceOut}\" -KernelRoot \"{brokenRoot}\"");
        Assert.NotEqual(0, rcBroken);
        Assert.Contains("Anomalous", outBroken, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("keep-me", File.ReadAllText(Path.Combine(brokenRoot, "previous", "clue.txt")));
    }

    /// <summary>
    /// 真实临时 Git 仓库多补丁漂移与异常账本测试：验证两条作用于不同文件的补丁中，
    /// 即使早期补丁目标文件仍处于 dirty 状态但内容被篡改、账本补丁副本哈希不匹配、
    /// 或存在缺失/空 <c>list.txt</c> 的残缺账本目录，普通应用与 <c>-Reverse</c> 均严格报错拒绝继续。
    /// </summary>
    [Fact]
    public void ApplyPatchesScript_RealGitRepo_RejectsEarlyPatchContentDriftCopyTamperingAndOrphanLedger()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "apply-patches.ps1");
        var gitRepo = Path.Combine(_tempDir, "multi-patch-git");
        var patchesDir = Path.Combine(_tempDir, "multi-patch-dir");
        Directory.CreateDirectory(gitRepo);
        Directory.CreateDirectory(patchesDir);

        RunGit(gitRepo, "init -q");
        RunGit(gitRepo, "config user.email test@isles.local");
        RunGit(gitRepo, "config user.name IslesTest");
        var fileA = Path.Combine(gitRepo, "a.txt");
        var fileB = Path.Combine(gitRepo, "b.txt");
        File.WriteAllText(fileA, "a1\n");
        File.WriteAllText(fileB, "b1\n");
        RunGit(gitRepo, "add a.txt b.txt");
        RunGit(gitRepo, "commit -q -m init");

        const string patch1 = """
            diff --git a/a.txt b/a.txt
            --- a/a.txt
            +++ a/a.txt
            @@ -1 +1,2 @@
             a1
            +a2
            """;
        const string patch2 = """
            diff --git a/b.txt b/b.txt
            --- a/b.txt
            +++ a/b.txt
            @@ -1 +1,2 @@
             b1
            +b2
            """;
        File.WriteAllText(Path.Combine(patchesDir, "0001-a.patch"), patch1.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(patchesDir, "0002-b.patch"), patch2.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(patchesDir, "series"), "0001-a.patch\n0002-b.patch\n");

        var (rcApply, outApply) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.True(rcApply == 0, outApply);

        // 1. 早期补丁 0001 的目标文件 a.txt 仍然 dirty，但内容已不再匹配 0001（栈顶 0002 的 b.txt 仍完好）。
        File.WriteAllText(fileA, "a1\nDRIFTED_CONTENT\n");
        var (rcEarlyDrift, outEarlyDrift) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.NotEqual(0, rcEarlyDrift);
        Assert.Contains("0001-a.patch", outEarlyDrift, StringComparison.OrdinalIgnoreCase);

        // 恢复 a.txt 后应恢复幂等通过。
        File.WriteAllText(fileA, "a1\na2\n");
        var (rcIdem, outIdem) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.True(rcIdem == 0, outIdem);
        Assert.Contains("2 patch(es) already applied", outIdem, StringComparison.Ordinal);

        // 2. 篡改账本中的 000.patch 副本必须触发哈希不一致报错。
        var copy0 = Path.Combine(gitRepo, ".git", "isles-applied", "000.patch");
        var savedCopy0 = File.ReadAllText(copy0);
        File.WriteAllText(copy0, savedCopy0 + "\n# tampered\n");
        var (rcTamper, outTamper) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.NotEqual(0, rcTamper);
        Assert.Contains("hash mismatch", outTamper, StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(copy0, savedCopy0);

        // 3. 完整 -Reverse 后正常清理账本目录。
        var (rcRev, outRev) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\" -Reverse");
        Assert.True(rcRev == 0, outRev);
        Assert.False(Directory.Exists(Path.Combine(gitRepo, ".git", "isles-applied")));

        // 4. 残缺账本目录（缺失 list.txt 或空 list.txt）无论普通运行还是 -Reverse 都必须失败，绝不假报成功。
        var ledgerDir = Path.Combine(gitRepo, ".git", "isles-applied");
        Directory.CreateDirectory(ledgerDir);
        var (rcMissingListApply, _) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        var (rcMissingListRev, _) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\" -Reverse");
        Assert.NotEqual(0, rcMissingListApply);
        Assert.NotEqual(0, rcMissingListRev);

        File.WriteAllText(Path.Combine(ledgerDir, "list.txt"), "   \n");
        var (rcEmptyListApply, _) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        var (rcEmptyListRev, _) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\" -Reverse");
        Assert.NotEqual(0, rcEmptyListApply);
        Assert.NotEqual(0, rcEmptyListRev);
    }

    /// <summary>
    /// 真实临时 Git 仓库端到端测试：验证 <c>apply-patches.ps1</c> 支持单条补丁清单（不被 PowerShell 解包成字符）、
    /// 幂等重跑、<c>-Reverse</c> 完整回退，以及拒绝缺失 <c>base.txt</c>、工作树被手工回退和 <c>HEAD</c> 漂移。
    /// </summary>
    [Fact]
    public void ApplyPatchesScript_RealGitRepo_HandlesSingleEntryIdempotencyReverseAndRejectsDrift()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "apply-patches.ps1");
        var gitRepo = Path.Combine(_tempDir, "temp-git");
        var patchesDir = Path.Combine(_tempDir, "single-patch-dir");
        Directory.CreateDirectory(gitRepo);
        Directory.CreateDirectory(patchesDir);

        RunGit(gitRepo, "init -q");
        RunGit(gitRepo, "config user.email test@isles.local");
        RunGit(gitRepo, "config user.name IslesTest");
        var targetFile = Path.Combine(gitRepo, "hello.txt");
        File.WriteAllText(targetFile, "line1\n");
        RunGit(gitRepo, "add hello.txt");
        RunGit(gitRepo, "commit -q -m init");

        const string patchContent = """
            diff --git a/hello.txt b/hello.txt
            --- a/hello.txt
            +++ b/hello.txt
            @@ -1 +1,2 @@
             line1
            +line2
            """;
        File.WriteAllText(Path.Combine(patchesDir, "0001-demo.patch"), patchContent.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(patchesDir, "series"), "0001-demo.patch\n");

        // 1. 单条清单首次应用（校验不会解包为字符串首字符）
        var (rcApply, outApply) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.True(rcApply == 0, outApply);
        Assert.Contains("line2", File.ReadAllText(targetFile), StringComparison.Ordinal);

        // 2. 幂等重跑应直接通过并提示 1 patch already applied
        var (rcIdem, outIdem) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.True(rcIdem == 0, outIdem);
        Assert.Contains("1 patch(es) already applied", outIdem, StringComparison.Ordinal);

        // 3. 删掉 base.txt 后拒绝继续（即使 list.txt 仍在）
        var baseFile = Path.Combine(gitRepo, ".git", "isles-applied", "base.txt");
        var savedBase = File.ReadAllText(baseFile);
        File.Delete(baseFile);
        var (rcNoBase, outNoBase) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.NotEqual(0, rcNoBase);
        Assert.Contains("base.txt", outNoBase, StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(baseFile, savedBase);

        // 4. 手工把工作树改回原状（同 HEAD 漂移）必须报错，不得按补丁哈希误跳过
        File.WriteAllText(targetFile, "line1\n");
        var (rcDriftedTree, outDriftedTree) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.NotEqual(0, rcDriftedTree);
        Assert.Contains("drifted", outDriftedTree, StringComparison.OrdinalIgnoreCase);

        // 恢复补丁改动后执行 -Reverse 完整卸载
        File.WriteAllText(targetFile, "line1\nline2\n");
        var (rcRev, outRev) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\" -Reverse");
        Assert.True(rcRev == 0, outRev);
        Assert.Equal("line1\n", File.ReadAllText(targetFile).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(gitRepo, ".git", "isles-applied")));
    }

    /// <summary>
    /// 真实嵌套子仓库回归测试（模拟 Chromium 中的 <c>third_party/webrtc</c> 独立 Git 子仓库）：
    /// 验证补丁修改嵌套子仓库内文件时，首次应用、第二次幂等重跑以及 <c>-Reverse</c> 均能分仓识别脏文件并完整通过。
    /// </summary>
    [Fact]
    public void ApplyPatchesScript_NestedSubRepo_SupportsIdempotentReapplyAndReverse()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "apply-patches.ps1");
        var parentRepo = Path.Combine(_tempDir, "nested-parent");
        var subRepo = Path.Combine(parentRepo, "third_party", "webrtc");
        var subP2p = Path.Combine(subRepo, "p2p");
        var patchesDir = Path.Combine(_tempDir, "nested-patches");
        Directory.CreateDirectory(subP2p);
        Directory.CreateDirectory(patchesDir);

        RunGit(parentRepo, "init -q");
        RunGit(parentRepo, "config user.email test@isles.local");
        RunGit(parentRepo, "config user.name IslesTest");
        File.WriteAllText(Path.Combine(parentRepo, "DEPS"), "deps = {}\n");
        RunGit(parentRepo, "add DEPS");
        RunGit(parentRepo, "commit -q -m init-parent");

        RunGit(subRepo, "init -q");
        RunGit(subRepo, "config user.email test@isles.local");
        RunGit(subRepo, "config user.name IslesTest");
        var buildGn = Path.Combine(subP2p, "BUILD.gn");
        File.WriteAllText(buildGn, "source_set(\"p2p\") {\n}\n");
        RunGit(subRepo, "add p2p/BUILD.gn");
        RunGit(subRepo, "commit -q -m init-webrtc");

        const string subPatch = """
            diff --git a/third_party/webrtc/p2p/BUILD.gn b/third_party/webrtc/p2p/BUILD.gn
            --- a/third_party/webrtc/p2p/BUILD.gn
            +++ a/third_party/webrtc/p2p/BUILD.gn
            @@ -1,2 +1,3 @@
             source_set("p2p") {
            +  defines = [ "ISLES_SUBREPO_TEST" ]
             }
            """;
        File.WriteAllText(Path.Combine(patchesDir, "0001-webrtc.patch"), subPatch.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(patchesDir, "series"), "0001-webrtc.patch\n");

        var (rcApply, outApply) = RunPowerShell(scriptPath, $"-Src \"{parentRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.True(rcApply == 0, outApply);
        Assert.Contains("ISLES_SUBREPO_TEST", File.ReadAllText(buildGn), StringComparison.Ordinal);

        // 第二次重跑在真实父子仓库下必须保持幂等成功，不得把子仓库内文件误判为缺失。
        var (rcReapply, outReapply) = RunPowerShell(scriptPath, $"-Src \"{parentRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.True(rcReapply == 0, outReapply);
        Assert.Contains("1 patch(es) already applied", outReapply, StringComparison.Ordinal);

        // 逆序撤销必须干净还原嵌套子仓库文件并清空账本。
        var (rcRev, outRev) = RunPowerShell(scriptPath, $"-Src \"{parentRepo}\" -PatchesDir \"{patchesDir}\" -Reverse");
        Assert.True(rcRev == 0, outRev);
        Assert.DoesNotContain("ISLES_SUBREPO_TEST", File.ReadAllText(buildGn), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(parentRepo, ".git", "isles-applied")));
    }

    /// <summary>
    /// 旧账本迁移测试：当既有 Chromium 源码的账本缺失 <c>base.txt</c> 时，默认拒绝执行；
    /// 传入 <c>-MigrateLegacyLedger</c> 且工作树与全部补丁副本严格校验通过时自动补齐 <c>base.txt</c>，
    /// 但若工作树已漂移即使传入 <c>-MigrateLegacyLedger</c> 仍严格拒绝。
    /// </summary>
    [Fact]
    public void ApplyPatchesScript_LegacyLedgerWithoutBase_MigratesOnlyWhenConsistent()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "apply-patches.ps1");
        var gitRepo = Path.Combine(_tempDir, "legacy-ledger-git");
        var patchesDir = Path.Combine(_tempDir, "legacy-ledger-patches");
        Directory.CreateDirectory(gitRepo);
        Directory.CreateDirectory(patchesDir);

        RunGit(gitRepo, "init -q");
        RunGit(gitRepo, "config user.email test@isles.local");
        RunGit(gitRepo, "config user.name IslesTest");
        var targetFile = Path.Combine(gitRepo, "file.txt");
        File.WriteAllText(targetFile, "v1\n");
        RunGit(gitRepo, "add file.txt");
        RunGit(gitRepo, "commit -q -m init");

        const string patchText = """
            diff --git a/file.txt b/file.txt
            --- a/file.txt
            +++ a/file.txt
            @@ -1 +1,2 @@
             v1
            +v2
            """;
        File.WriteAllText(Path.Combine(patchesDir, "0001-v2.patch"), patchText.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        File.WriteAllText(Path.Combine(patchesDir, "series"), "0001-v2.patch\n");

        var (rcInit, outInit) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\"");
        Assert.True(rcInit == 0, outInit);

        // 模拟无 base.txt 的旧版账本且工作树漂移 -> 即使加 -MigrateLegacyLedger 也必须拒绝且不得生成 base.txt。
        var baseFile = Path.Combine(gitRepo, ".git", "isles-applied", "base.txt");
        File.Delete(baseFile);
        File.WriteAllText(targetFile, "v1\nCORRUPT\n");
        var (rcDrifted, _) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\" -MigrateLegacyLedger");
        Assert.NotEqual(0, rcDrifted);
        Assert.False(File.Exists(baseFile));

        // 恢复与补丁一致的工作树后，-MigrateLegacyLedger 应成功补写 base.txt 并幂等通过。
        File.WriteAllText(targetFile, "v1\nv2\n");
        var (rcMigrate, outMigrate) = RunPowerShell(scriptPath, $"-Src \"{gitRepo}\" -PatchesDir \"{patchesDir}\" -MigrateLegacyLedger");
        Assert.True(rcMigrate == 0, outMigrate);
        Assert.True(File.Exists(baseFile));
        Assert.Contains("Migrated legacy applied-patch ledger", outMigrate, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证 <c>sync-kernel.ps1</c> 拒绝子目录中混入的 Widevine 文件、拒绝示例 <c>about_credits.html</c>，
    /// 并在正常同步时将仓库许可与第三方声明文件一并随内核产出。
    /// </summary>
    [Fact]
    public void SyncKernelScript_RejectsWidevineInSubdirsAndSampleCreditsAndBundlesNotices()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "sync-kernel.ps1");
        var kernelRoot = Path.Combine(_tempDir, "compliance-root");
        Directory.CreateDirectory(kernelRoot);

        var realExe = Path.Combine(AppContext.BaseDirectory, "IslesBrowser.Desktop.exe");
        var fileVersion = FileVersionInfo.GetVersionInfo(realExe).FileVersion!.Trim();

        // 1. 子目录 Extensions/ 下混入 Widevine 文件必须被拦截。
        var widevineOut = Path.Combine(_tempDir, "out-widevine");
        PopulateKernelDir(widevineOut, realExe, fileVersion);
        Directory.CreateDirectory(Path.Combine(widevineOut, "Extensions"));
        File.WriteAllText(Path.Combine(widevineOut, "Extensions", "widevinecdm.dll"), "forbidden");
        var (rcWidevine, outWidevine) = RunPowerShell(scriptPath, $"-From \"{widevineOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.NotEqual(0, rcWidevine);
        Assert.Contains("Widevine", outWidevine, StringComparison.OrdinalIgnoreCase);

        // 2. 构建目录存在示例占位 about_credits.html 时必须被拦截。
        var sampleCreditsOut = Path.Combine(_tempDir, "out-sample-credits");
        PopulateKernelDir(sampleCreditsOut, realExe, fileVersion);
        var creditsDir = Path.Combine(sampleCreditsOut, "gen", "components", "resources");
        Directory.CreateDirectory(creditsDir);
        File.WriteAllText(Path.Combine(creditsDir, "about_credits.html"), "<html>This is sample credits page.</html>");
        var (rcSample, outSample) = RunPowerShell(scriptPath, $"-From \"{sampleCreditsOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.NotEqual(0, rcSample);
        Assert.Contains("about_credits.html", outSample, StringComparison.OrdinalIgnoreCase);

        // 3. 完整生成含 FFmpeg 归属的 about_credits.html 且无 Widevine 时同步成功并随包附带许可声明。
        File.WriteAllText(Path.Combine(creditsDir, "about_credits.html"), "<html><body>FFmpeg LGPL-2.1-or-later Chromium BSD-3-Clause</body></html>");
        var (rcOk, outOk) = RunPowerShell(scriptPath, $"-From \"{sampleCreditsOut}\" -KernelRoot \"{kernelRoot}\"");
        Assert.True(rcOk == 0, outOk);
        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "LICENSE")));
        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "NOTICE")));
        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "THIRD-PARTY-NOTICES.md")));
        Assert.True(File.Exists(Path.Combine(kernelRoot, "current", "FURY-PATCHES-LICENSE.txt")));
    }

    /// <summary>
    /// 验证 <c>apply-patches.ps1</c> 在补丁清单缺失、为空或包含重复条目时立即失败，且绝不误触既有已应用账本的反向撤销逻辑。
    /// </summary>
    [Fact]
    public void ApplyPatchesScript_RejectsMissingEmptyAndDuplicateSeriesWithoutTouchingLedger()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "apply-patches.ps1");
        var fakeSrc = Path.Combine(_tempDir, "fake-src");
        var ledgerDir = Path.Combine(fakeSrc, ".git", "isles-applied");
        Directory.CreateDirectory(ledgerDir);
        var ledgerList = Path.Combine(ledgerDir, "list.txt");
        File.WriteAllText(ledgerList, "demo.patch\tDEADBEAF\n");

        // 1. 缺失 series 清单
        var missingPatches = Path.Combine(_tempDir, "patches-missing");
        Directory.CreateDirectory(missingPatches);
        var (rcMissing, _) = RunPowerShell(scriptPath, $"-Src \"{fakeSrc}\" -PatchesDir \"{missingPatches}\"");
        Assert.NotEqual(0, rcMissing);
        Assert.True(File.Exists(ledgerList));

        // 2. 空 series 清单
        var emptyPatches = Path.Combine(_tempDir, "patches-empty");
        Directory.CreateDirectory(emptyPatches);
        File.WriteAllText(Path.Combine(emptyPatches, "series"), "# comment only\n\n");
        var (rcEmpty, _) = RunPowerShell(scriptPath, $"-Src \"{fakeSrc}\" -PatchesDir \"{emptyPatches}\"");
        Assert.NotEqual(0, rcEmpty);
        Assert.True(File.Exists(ledgerList));

        // 3. 含重复条目的 series 清单
        var dupPatches = Path.Combine(_tempDir, "patches-dup");
        Directory.CreateDirectory(dupPatches);
        File.WriteAllText(Path.Combine(dupPatches, "a.patch"), string.Empty);
        File.WriteAllText(Path.Combine(dupPatches, "series"), "a.patch\na.patch\n");
        var (rcDup, _) = RunPowerShell(scriptPath, $"-Src \"{fakeSrc}\" -PatchesDir \"{dupPatches}\"");
        Assert.NotEqual(0, rcDup);
        Assert.True(File.Exists(ledgerList));
    }

    /// <summary>
    /// 验证 <c>fetch-chromium.ps1</c> 拒绝非法版本标签与非法代理地址，且仅在显式 <c>-ForceReset</c> 时附加破坏性同步参数。
    /// </summary>
    [Fact]
    public void FetchChromiumScript_RejectsInvalidTagAndProxyAndGatesDestructiveSyncFlags()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "kernel", "scripts", "fetch-chromium.ps1");

        var (rcInvalidTag, _) = RunPowerShell(scriptPath, "-Tag \"not-a-version\"");
        Assert.NotEqual(0, rcInvalidTag);

        var (rcInvalidProxy, _) = RunPowerShell(scriptPath, "-Tag \"159.0.8154.59\" -Proxy \"ftp://bad-proxy\"");
        Assert.NotEqual(0, rcInvalidProxy);

        var text = File.ReadAllText(scriptPath);
        Assert.Contains("if ($switched -and $ForceReset)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("if ($switched) { \"--nohooks --no-history -j 8 --reset --force -D\" }", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// 清理测试临时目录（先清除 Git 对象文件的只读属性以避免 Windows 删除拒绝访问）。
    /// </summary>
    public void Dispose()
    {
        if (!Directory.Exists(_tempDir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(_tempDir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_tempDir, recursive: true);
    }

    /// <summary>
    /// 在目标目录填充 <c>sync-kernel.ps1</c> 所需的全套非空必需文件。
    /// </summary>
    /// <param name="dir">目标目录。</param>
    /// <param name="realExe">真实 PE 可执行文件来源。</param>
    /// <param name="fileVersion">可执行文件版本号，用于生成对应 manifest 文件名。</param>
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
    /// 使用本地 Windows PowerShell 并发读取标准输出与错误流并在超时后自动终止子进程，防止管道缓冲区满导致死锁。
    /// </summary>
    /// <param name="scriptPath">脚本绝对路径。</param>
    /// <param name="arguments">传给脚本的命令行参数字符串。</param>
    /// <returns>包含退出码与合并输出文本的元组。</returns>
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
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit((int)ScriptTimeout.TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw new TimeoutException($"PowerShell script '{Path.GetFileName(scriptPath)}' timed out after {ScriptTimeout.TotalSeconds}s.");
        }

        Task.WaitAll(stdoutTask, stderrTask);
        return (process.ExitCode, stdoutTask.Result + "\n" + stderrTask.Result);
    }

    /// <summary>
    /// 在临时目录执行 Git 命令并断言成功。
    /// </summary>
    /// <param name="workingDir">Git 仓库工作目录。</param>
    /// <param name="arguments">Git 参数字符串。</param>
    private static void RunGit(string workingDir, string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start git.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit((int)ScriptTimeout.TotalMilliseconds), $"git {arguments} timed out.");
        Task.WaitAll(stdoutTask, stderrTask);
        Assert.True(process.ExitCode == 0, $"git {arguments} failed: {stdoutTask.Result}\n{stderrTask.Result}");
    }

    /// <summary>
    /// 从测试输出目录向上查找仓库根目录（包含 <c>IslesBrowser.sln</c>）。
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

        throw new InvalidOperationException("Unable to locate IslesBrowser.sln from test output directory.");
    }
}

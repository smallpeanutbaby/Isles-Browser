using System.Security.Cryptography;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Infrastructure.Kernel;
using IslesBrowser.Infrastructure.Security;
using IslesBrowser.Infrastructure.Storage;
using Xunit;

namespace IslesBrowser.Tests.Security;

/// <summary>
/// 验证跨平台（Windows / macOS / Linux）路径解析、POSIX AES-256-GCM 本机密钥保护器（含随机密钥文件与
/// <c>ISLES_MASTER_PASSPHRASE</c> PBKDF2 模式）以及 POSIX 匿名管道启动参数拼装的单元测试集合。
/// </summary>
public sealed class CrossPlatformSupportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"isles-xplat-{Guid.NewGuid():N}");

    /// <summary>
    /// 验证 <see cref="AppPaths.ResolveDefaultDataDirectory"/> 遵循 Windows、macOS 与 Linux XDG 规范。
    /// </summary>
    [Fact]
    public void AppPaths_ResolveDefaultDataDirectory_FollowsPlatformConventions()
    {
        var win = AppPaths.ResolveDefaultDataDirectory(
            isWindows: true,
            isMacOs: false,
            _ => null,
            localAppDataDir: "/win/local",
            userProfileDir: "/win/home");
        Assert.Equal(Path.Combine("/win/local", "IslesBrowser"), win);

        var mac = AppPaths.ResolveDefaultDataDirectory(
            isWindows: false,
            isMacOs: true,
            _ => null,
            localAppDataDir: string.Empty,
            userProfileDir: "/Users/alice");
        Assert.Equal(Path.Combine("/Users/alice", "Library", "Application Support", "IslesBrowser"), mac);

        var linuxXdg = AppPaths.ResolveDefaultDataDirectory(
            isWindows: false,
            isMacOs: false,
            k => k == "XDG_DATA_HOME" ? "/var/data" : null,
            localAppDataDir: string.Empty,
            userProfileDir: "/home/bob");
        Assert.Equal(Path.Combine("/var/data", "isles-browser"), linuxXdg);

        var linuxDefault = AppPaths.ResolveDefaultDataDirectory(
            isWindows: false,
            isMacOs: false,
            _ => null,
            localAppDataDir: string.Empty,
            userProfileDir: "/home/bob");
        Assert.Equal(Path.Combine("/home/bob", ".local", "share", "isles-browser"), linuxDefault);
    }

    /// <summary>
    /// 验证 <see cref="PosixSecretProtector"/> 在随机主密钥文件模式下完成 AES-256-GCM 加密解密往返、
    /// 每次加密使用唯一随机 Nonce，并在密文任意字节被篡改时 Fail-Closed 抛出加密异常。
    /// </summary>
    [Fact]
    public void PosixSecretProtector_FileKeyMode_RoundTripsAndRejectsTampering()
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "file-key"));
        var protector = new PosixSecretProtector(paths, _ => null);

        var c1 = protector.Protect("secret-proxy-password-123");
        var c2 = protector.Protect("secret-proxy-password-123");

        Assert.True(File.Exists(paths.MasterKeyPath));
        Assert.Equal(32, File.ReadAllBytes(paths.MasterKeyPath).Length);
        Assert.NotEqual(c1, c2);
        Assert.Equal("secret-proxy-password-123", protector.Unprotect(c1));
        Assert.Equal("secret-proxy-password-123", protector.Unprotect(c2));

        // 跨实例重启应复用同一主密钥文件成功解密
        var secondInstance = new PosixSecretProtector(paths, _ => null);
        Assert.Equal("secret-proxy-password-123", secondInstance.Unprotect(c1));

        // 篡改密文认证标签或正文必须抛出 CryptographicException
        var tampered = (byte[])c1.Clone();
        tampered[^1] ^= 0xFF;
        Assert.ThrowsAny<CryptographicException>(() => secondInstance.Unprotect(tampered));

        // 篡改魔数头必须拒绝
        var badMagic = (byte[])c1.Clone();
        badMagic[0] = (byte)'X';
        Assert.ThrowsAny<CryptographicException>(() => secondInstance.Unprotect(badMagic));
    }

    /// <summary>
    /// 验证 <see cref="PosixSecretProtector"/> 在设置 <c>ISLES_MASTER_PASSPHRASE</c> 时使用每目录随机盐 + PBKDF2-SHA256 派生密钥，
    /// 相同口令跨实例可解密，错误口令则 Fail-Closed 拒绝。
    /// </summary>
    [Fact]
    public void PosixSecretProtector_PassphraseMode_RoundTripsAndRejectsWrongPassphrase()
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "passphrase-key"));
        var p1 = new PosixSecretProtector(
            paths,
            k => k == PosixSecretProtector.MasterPassphraseEnvVar ? "strong-headless-passphrase!" : null);

        var cipher = p1.Protect("cookie-key-payload");
        Assert.True(File.Exists(paths.MasterSaltPath));
        Assert.False(File.Exists(paths.MasterKeyPath));

        var p2Same = new PosixSecretProtector(
            paths,
            k => k == PosixSecretProtector.MasterPassphraseEnvVar ? "strong-headless-passphrase!" : null);
        Assert.Equal("cookie-key-payload", p2Same.Unprotect(cipher));

        var p3Wrong = new PosixSecretProtector(
            paths,
            k => k == PosixSecretProtector.MasterPassphraseEnvVar ? "wrong-passphrase!" : null);
        Assert.ThrowsAny<CryptographicException>(() => p3Wrong.Unprotect(cipher));
    }

    /// <summary>
    /// 回归测试（#2 P2-5 加固）：验证 <see cref="PosixSecretProtector.HasInsecurePosixPermissions"/> 严格要求 <c>0600</c>（含拒绝 <c>0400</c> 与任何宽松位）；
    /// 在 Linux/macOS 运行时并实测对已存在宽松权限（<c>0644</c>）及只读权限（<c>0400</c>）的 <c>.isles-master.key</c> 自动规范至 <c>0600</c>。
    /// </summary>
    [Fact]
    public void PosixSecretProtector_DetectsAndTightensOverlyPermissiveUnixKeyModes()
    {
        var strict0600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.False(PosixSecretProtector.HasInsecurePosixPermissions(strict0600));
        Assert.True(PosixSecretProtector.HasInsecurePosixPermissions(UnixFileMode.UserRead));
        Assert.True(PosixSecretProtector.HasInsecurePosixPermissions(UnixFileMode.UserWrite));
        Assert.True(PosixSecretProtector.HasInsecurePosixPermissions(strict0600 | UnixFileMode.GroupRead));
        Assert.True(PosixSecretProtector.HasInsecurePosixPermissions(strict0600 | UnixFileMode.OtherRead));
        Assert.True(PosixSecretProtector.HasInsecurePosixPermissions(strict0600 | UnixFileMode.UserExecute));
        Assert.True(PosixSecretProtector.HasInsecurePosixPermissions(strict0600 | UnixFileMode.SetUser));

        if (!OperatingSystem.IsWindows())
        {
            var paths = new AppPaths(Path.Combine(_tempDir, "perm-tighten"));
            var p1 = new PosixSecretProtector(paths, _ => null);
            var cipher = p1.Protect("top-secret");

            // 故意放宽权限为 0644 后重新加载：必须自动收紧回 0600 并成功解密。
            File.SetUnixFileMode(paths.MasterKeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            var p2 = new PosixSecretProtector(paths, _ => null);
            Assert.Equal("top-secret", p2.Unprotect(cipher));

            var actualMode = File.GetUnixFileMode(paths.MasterKeyPath);
            Assert.Equal(strict0600, actualMode);

            // 故意设为 0400 后重新加载：同样必须规范回严格 0600 并成功解密。
            File.SetUnixFileMode(paths.MasterKeyPath, UnixFileMode.UserRead);
            var p3 = new PosixSecretProtector(paths, _ => null);
            Assert.Equal("top-secret", p3.Unprotect(cipher));
            Assert.Equal(strict0600, File.GetUnixFileMode(paths.MasterKeyPath));
        }
    }

    /// <summary>
    /// 并发回归测试：验证多个独立 <see cref="PosixSecretProtector"/> 实例并发首次创建主密钥时，
    /// 不会出现 0 字节半写读取或覆盖竞争，所有实例生成的密文均可被彼此与权威实例一致解密。
    /// </summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task PosixSecretProtector_ConcurrentFirstCreationAcrossInstances_SharesIdenticalMasterKey()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_tempDir, "concurrent-master-key"));

        var tasks = Enumerable.Range(0, 12)
            .Select(i => Task.Run(
                () => new PosixSecretProtector(paths, _ => null).Protect($"secret-{i}"),
                ct))
            .ToArray();

        var ciphers = await Task.WhenAll(tasks);
        var authoritative = new PosixSecretProtector(paths, _ => null);

        for (var i = 0; i < ciphers.Length; i++)
        {
            Assert.Equal($"secret-{i}", authoritative.Unprotect(ciphers[i]));
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(paths.MasterKeyPath));
        }
    }

    /// <summary>
    /// 验证 <see cref="PosixPipeProcessLauncher.BuildArguments"/> 正确生成 <c>--fury-fp-fd</c> 与 <c>--fury-oscrypt-fd</c>、
    /// 防 DNS 泄露代理参数、受控本地回环 CDP 端口与多条启动页 URL，且不包含任何明文指纹 JSON。
    /// </summary>
    [Fact]
    public void PosixPipeProcessLauncher_BuildArguments_EmitsFdSwitchesProxyRulesAndMultiStartupUrls()
    {
        var args = PosixPipeProcessLauncher.BuildArguments(
            userDataDirectory: "/tmp/isles/p1/user-data",
            fpReadFd: 7,
            keyReadFd: 9,
            localSocks5Port: 18088,
            startupUrls: ["https://example.com", "https://dashboard.example.com/home"],
            remoteDebuggingPort: 9222,
            headless: true);

        Assert.Contains($"{KernelSwitches.FingerprintFd}=7", args);
        Assert.Contains($"{KernelSwitches.OsCryptFd}=9", args);
        Assert.Contains("--proxy-server=socks5://127.0.0.1:18088", args);
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1", args);
        Assert.Contains("--remote-debugging-address=127.0.0.1", args);
        Assert.Contains("--remote-debugging-port=9222", args);
        Assert.Contains("--headless=new", args);
        Assert.Equal("https://example.com/", args[^2]);
        Assert.Equal("https://dashboard.example.com/home", args[^1]);

        Assert.Throws<ArgumentException>(() => PosixPipeProcessLauncher.BuildArguments(
            "/tmp/isles/p1/user-data",
            7,
            9,
            null,
            ["file:///etc/passwd"]));
    }

    /// <summary>
    /// 回归测试（P1-1）：验证 Linux <c>/proc/&lt;pid&gt;/stat</c> 解析器（含空格与括号进程名、僵尸进程状态）、
    /// macOS <c>ps -ww -axo pid=,ppid=,state=,args=</c> 解析器及 POSIX 孤儿子进程匹配逻辑，并实测 <see cref="FileProfileLeaseManager"/>
    /// 可安全回收已退出前序宿主留下的 <c>state=holding</c> 残留锁文件。
    /// </summary>
    [Fact]
    public void FileProfileLeaseManager_PosixParsersAndStaleHoldingLeaseRecovery_WorkDeterministically()
    {
        // 1. Linux /proc/<pid>/stat 解析（带空格与右括号的 comm 字段 + 第 22 字段 starttime）
        const string linuxStat = "4242 (chrome (helper)) S 1001 4242 1001 0 -1 4194304 10 0 0 0 1 1 0 0 20 0 4 0 987654321 123456 50";
        Assert.True(FileProfileLeaseManager.TryParseLinuxProcStat(linuxStat, out var ppid, out var startTicks, out var state));
        Assert.Equal(1001, ppid);
        Assert.Equal(987654321L, startTicks);
        Assert.Equal('S', state);

        const string zombieStat = "4243 (chrome) Z 1 4243 1 0 -1 0 0 0 0 0 0 0 0 0 20 0 1 0 12345 0 0";
        Assert.True(FileProfileLeaseManager.TryParseLinuxProcStat(zombieStat, out _, out var zStart, out var zState));
        Assert.Equal(12345L, zStart);
        Assert.Equal('Z', zState);
        Assert.False(FileProfileLeaseManager.TryParseLinuxProcStat("malformed-stat", out _, out _, out _));

        // 2. macOS ps 输出解析（自动过滤僵尸态 Z 并保留完整 --user-data-dir 参数）
        var targetProfileId = Guid.NewGuid();
        var psOutput =
            $"  501    1 S    /Applications/Chromium.app/Contents/MacOS/Chromium --user-data-dir=/tmp/{targetProfileId:D}/user-data\n" +
            $"  502    1 Z    /Applications/Chromium.app/Contents/MacOS/Chromium --user-data-dir=/tmp/{targetProfileId:D}/user-data\n" +
            "  503  999 S+   /usr/bin/node server.js\n";
        var parsedPs = FileProfileLeaseManager.ParseMacOsPsOutput(psOutput);
        Assert.Equal(2, parsedPs.Count);
        Assert.DoesNotContain(parsedPs, p => p.Pid == 502);

        // 3. POSIX 后代匹配（识别被 PID 1 收养但携带 --user-data-dir + profileId 的浏览器进程，忽略自身与无关进程）
        Assert.True(FileProfileLeaseManager.HasPosixMatchingDescendant(parsedPs, deadHostPid: 888, targetProfileId, currentPid: 777));
        Assert.False(FileProfileLeaseManager.HasPosixMatchingDescendant(parsedPs, deadHostPid: 888, Guid.NewGuid(), currentPid: 777));
        Assert.True(FileProfileLeaseManager.HasPosixMatchingDescendant(parsedPs, deadHostPid: 999, Guid.NewGuid(), currentPid: 777));
        Assert.False(FileProfileLeaseManager.HasPosixMatchingDescendant(parsedPs, deadHostPid: 999, Guid.NewGuid(), currentPid: 503));

        // 4. 真实 FileProfileLeaseManager 回收已退出宿主留下的 state=holding 残留锁文件（跨平台有效）
        var leasePaths = new AppPaths(Path.Combine(_tempDir, "lease-recovery"));
        Directory.CreateDirectory(leasePaths.LocksDirectory);
        var leaseManager = new FileProfileLeaseManager(leasePaths);
        var profileId = Guid.NewGuid();
        var lockPath = Path.Combine(leasePaths.LocksDirectory, $"{profileId:D}.lock");

        // 写入不存在的死 PID 与有效 hostStartTicks
        File.WriteAllText(
            lockPath,
            "state=holding\npid=2147483000\nhostStartTicks=123456789\nacquiredAtUtc=2026-01-01T00:00:00.0000000Z\n");

        using var reclaimed = leaseManager.TryAcquire(profileId);
        Assert.NotNull(reclaimed);
        Assert.Equal(profileId, reclaimed.ProfileId);
    }

    /// <summary>
    /// 验证断电后被 NUL 填充（整体或尾部）的锁文件不会让环境永久无法打开，且正常释放后锁文件不再留有记录（Windows 上直接移除）。
    /// </summary>
    /// <param name="durableText">断电前已落盘的开头文本。</param>
    [Theory]
    [InlineData("")]
    [InlineData("state=launching\npid=1\nhostSta")]
    public void FileProfileLeaseManager_NulFilledLockFile_IsReclaimed(string durableText)
    {
        var paths = new AppPaths(Path.Combine(_tempDir, "lease-nul"));
        Directory.CreateDirectory(paths.LocksDirectory);
        var leaseManager = new FileProfileLeaseManager(paths);
        var profileId = Guid.NewGuid();
        var lockPath = Path.Combine(paths.LocksDirectory, $"{profileId:D}.lock");
        File.WriteAllText(lockPath, durableText.PadRight(120, '\0'));

        var lease = leaseManager.TryAcquire(profileId);
        Assert.NotNull(lease);
        Assert.Null(leaseManager.TryAcquire(profileId));

        lease.Dispose();
        Assert.Equal(!OperatingSystem.IsWindows(), File.Exists(lockPath));
        Assert.True(OperatingSystem.IsWindows() || new FileInfo(lockPath).Length == 0);
        using var next = leaseManager.TryAcquire(profileId);
        Assert.NotNull(next);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}

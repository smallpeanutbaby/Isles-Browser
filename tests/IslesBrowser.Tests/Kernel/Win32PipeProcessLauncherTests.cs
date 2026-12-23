using IslesBrowser.Core.Kernel;
using IslesBrowser.Infrastructure.Kernel;
using Xunit;

namespace IslesBrowser.Tests.Kernel;

/// <summary>
/// 验证 <see cref="Win32PipeProcessLauncher"/> 命令行参数组装（句柄开关、代理规则与零敏感信息泄露）的单元测试。
/// </summary>
public sealed class Win32PipeProcessLauncherTests
{
    /// <summary>
    /// 验证代理模式下命令行正确附带匿名管道句柄、本地回环 SOCKS5 代理地址与防 DNS 泄露的解析规则。
    /// </summary>
    [Fact]
    public void BuildCommandLine_IncludesPipeHandlesAndAntiDnsLeakProxyRules()
    {
        var cmd = Win32PipeProcessLauncher.BuildCommandLine(
            @"D:\Isles Browser\kernel\current\chrome.exe",
            @"C:\Users\Demo\AppData\Local\IslesBrowser\profiles\p1\user-data",
            1024,
            2048,
            18080);

        Assert.Contains($"{KernelSwitches.FingerprintHandle}=1024", cmd, StringComparison.Ordinal);
        Assert.Contains($"{KernelSwitches.OsCryptHandle}=2048", cmd, StringComparison.Ordinal);
        Assert.Contains("--proxy-server=socks5://127.0.0.1:18080", cmd, StringComparison.Ordinal);
        Assert.Contains("--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1", cmd, StringComparison.Ordinal);
        Assert.DoesNotContain("schema_version", cmd, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证直连模式下不会注入 <c>--proxy-server</c> 或 <c>--host-resolver-rules</c>。
    /// </summary>
    [Fact]
    public void BuildCommandLine_OmitsProxySwitchesInDirectMode()
    {
        var cmd = Win32PipeProcessLauncher.BuildCommandLine(
            @"D:\kernel\chrome.exe",
            @"D:\data\user-data",
            512,
            768,
            null);

        Assert.Contains($"{KernelSwitches.FingerprintHandle}=512", cmd, StringComparison.Ordinal);
        Assert.Contains($"{KernelSwitches.OsCryptHandle}=768", cmd, StringComparison.Ordinal);
        Assert.DoesNotContain("--proxy-server", cmd, StringComparison.Ordinal);
        Assert.DoesNotContain("--host-resolver-rules", cmd, StringComparison.Ordinal);
    }
}

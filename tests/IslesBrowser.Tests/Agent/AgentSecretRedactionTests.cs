using IslesBrowser.Core.Agent;
using IslesBrowser.Infrastructure.Agent;
using Xunit;

namespace IslesBrowser.Tests.Agent;

/// <summary>
/// 验证 <see cref="AgentObservationSanitizer"/> 对密码类内容的脱敏：JSON 字段、键值对与自然语言写法都要覆盖，
/// 同时不得误伤普通页面文案；工具参数回执只保留文本长度。
/// </summary>
public sealed class AgentSecretRedactionTests
{
    /// <summary>
    /// 验证各种写法的密码均被抹除，且对结果再次脱敏不会继续变化。
    /// </summary>
    /// <param name="input">原始文本。</param>
    /// <param name="secret">不得残留的敏感原文。</param>
    [Theory]
    [InlineData("{\"password\":\"p w\\\"d1\"}", "p w")]
    [InlineData("{\"user\":\"admin\",\"client_secret\": \"abc\"}", "\"abc\"")]
    [InlineData("{\"密码\":\"短1\"}", "短1")]
    [InlineData("password=Hunter2x", "Hunter2x")]
    [InlineData("password: Hunter2x", "Hunter2x")]
    [InlineData("登录密码：Hunter2x，然后点登录", "Hunter2x")]
    [InlineData("密码是Hunter2x", "Hunter2x")]
    [InlineData("the password is Hunter2x today", "Hunter2x")]
    [InlineData("密码是：Hunter2x", "Hunter2x")]
    [InlineData("密码为: Hunter2x", "Hunter2x")]
    [InlineData("密码是:Hunter2x", "Hunter2x")]
    [InlineData("password is: Hunter2x", "Hunter2x")]
    public void RedactSecrets_RemovesPasswordsInEveryCommonForm(string input, string secret)
    {
        var redacted = AgentObservationSanitizer.RedactSecrets(input);

        Assert.DoesNotContain(secret, redacted, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_SECRET]", redacted, StringComparison.Ordinal);
        Assert.Equal(redacted, AgentObservationSanitizer.RedactSecrets(redacted));
    }

    /// <summary>
    /// 验证普通页面文案不会被误当成密码抹除。
    /// </summary>
    /// <param name="input">页面文案。</param>
    [Theory]
    [InlineData("密码：请输入")]
    [InlineData("密码是必填项")]
    [InlineData("忘记密码？点击这里重置")]
    [InlineData("password is required")]
    [InlineData("Forgot password? Click here")]
    [InlineData("{\"text\":\"hello world\"}")]
    public void RedactSecrets_KeepsOrdinaryPageText(string input) =>
        Assert.Equal(input, AgentObservationSanitizer.RedactSecrets(input));

    /// <summary>
    /// 验证能从任务目标中提取写明的密码，紧跟中文时也能取到真正的密码部分。
    /// </summary>
    [Fact]
    public void ExtractSecretValues_FindsPasswordFollowedByChineseText()
    {
        Assert.Contains("Hunter2x", AgentObservationSanitizer.ExtractSecretValues("密码：Hunter2x然后登录"));
        Assert.Contains("Hunter2x", AgentObservationSanitizer.ExtractSecretValues("password=Hunter2x然后登录"));
        Assert.Contains("Hunter2x", AgentObservationSanitizer.ExtractSecretValues("密码是:Hunter2x"));
        Assert.Empty(AgentObservationSanitizer.ExtractSecretValues("打开首页并截图"));
        Assert.Empty(AgentObservationSanitizer.ExtractSecretValues(null));
    }

    /// <summary>
    /// 验证任务目标里重复提到的同一密码会全部抹除，而不只是紧跟「密码」二字的那一处。
    /// </summary>
    [Fact]
    public void RedactGoal_RemovesEveryOccurrenceOfThePassword()
    {
        var redacted = AgentRunSecretScrubber.RedactGoal("密码：Hunter2x，确认密码也填 Hunter2x，最后核对 Hunter2x 是否生效");

        Assert.DoesNotContain("Hunter2x", redacted, StringComparison.Ordinal);
        Assert.Contains("是否生效", redacted, StringComparison.Ordinal);
        Assert.Equal(redacted, AgentRunSecretScrubber.RedactGoal(redacted));
    }

    /// <summary>
    /// 验证 <c>type</c> 与 <c>handle_dialog</c> 的自由文本只留下长度，字段名写错也不泄漏，重复净化结果不变。
    /// </summary>
    [Fact]
    public void RedactToolArguments_KeepsOnlyLengthOfTypedText()
    {
        var typed = AgentObservationSanitizer.RedactToolArguments("type", "{\"ref\":\"g1:e2\",\"text\":\"plain words\",\"txt\":\"oops\",\"pressEnter\":true}");
        Assert.Contains("g1:e2", typed, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_TEXT len=11]", typed, StringComparison.Ordinal);
        Assert.Contains("\"pressEnter\":true", typed, StringComparison.Ordinal);
        Assert.DoesNotContain("plain words", typed, StringComparison.Ordinal);
        Assert.DoesNotContain("oops", typed, StringComparison.Ordinal);
        Assert.Equal(typed, AgentObservationSanitizer.RedactToolArguments("type", typed));

        var dialog = AgentObservationSanitizer.RedactToolArguments("handle_dialog", "{\"accept\":true,\"promptText\":\"my answer\"}");
        Assert.DoesNotContain("my answer", dialog, StringComparison.Ordinal);

        Assert.Equal("{\"ref\":\"g1:e2\"}", AgentObservationSanitizer.RedactToolArguments("click", "{\"ref\":\"g1:e2\"}"));
        Assert.Equal("{}", AgentObservationSanitizer.RedactToolArguments("type", "{not json"));
    }
}

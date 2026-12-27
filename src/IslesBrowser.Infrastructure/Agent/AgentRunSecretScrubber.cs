using System.Text.Json;
using IslesBrowser.Core.Agent;

namespace IslesBrowser.Infrastructure.Agent;

/// <summary>
/// 记录单次任务中已知的敏感原文（目标里写明的密码、Agent 填进密码框的内容等），
/// 并在步骤回执与总结落盘前把它们整体抹除。正则只认得固定格式，模型在思考里复述密码时要靠它兜底。
/// </summary>
internal sealed class AgentRunSecretScrubber
{
    private const int MinSecretLength = 4;
    private const string Placeholder = "[REDACTED_SECRET]";

    private readonly Lock _gate = new();
    private readonly HashSet<string> _needles = new(StringComparer.Ordinal);

    /// <summary>
    /// 脱敏任务目标：先找出其中写明的敏感值，再抹除它在全文的每一次出现（同一密码常在目标里重复提到）。
    /// </summary>
    /// <param name="goal">任务目标原文。</param>
    /// <returns>可落盘的任务目标；对已脱敏文本重复调用结果不变。</returns>
    public static string RedactGoal(string? goal)
    {
        var scrubber = new AgentRunSecretScrubber();
        scrubber.TrackAll(AgentObservationSanitizer.ExtractSecretValues(goal));
        return AgentObservationSanitizer.RedactSecrets(scrubber.Scrub(goal));
    }

    /// <summary>
    /// 登记一段敏感原文（过短的内容会误伤正常文本，直接忽略）。
    /// </summary>
    /// <param name="secret">敏感原文。</param>
    public void Track(string? secret)
    {
        var trimmed = secret?.Trim();
        if (trimmed is null || trimmed.Length < MinSecretLength)
        {
            return;
        }

        lock (_gate)
        {
            _needles.Add(trimmed);

            // 参数 JSON 中的同一内容可能以转义形式出现。
            _needles.Add(JsonEncodedText.Encode(trimmed).ToString());
            _needles.Add(trimmed
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// 批量登记敏感原文。
    /// </summary>
    /// <param name="secrets">敏感原文集合。</param>
    public void TrackAll(IEnumerable<string> secrets)
    {
        ArgumentNullException.ThrowIfNull(secrets);
        foreach (var secret in secrets)
        {
            Track(secret);
        }
    }

    /// <summary>
    /// 将文本中出现的全部已登记敏感原文替换为占位符。
    /// </summary>
    /// <param name="text">待净化文本。</param>
    /// <returns>净化后的文本；输入为空时返回空串。</returns>
    public string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string[] needles;
        lock (_gate)
        {
            // 长的先替换，避免短密码恰为长密码片段时残留尾部。
            needles = [.. _needles.OrderByDescending(static n => n.Length)];
        }

        foreach (var needle in needles)
        {
            text = text.Replace(needle, Placeholder, StringComparison.Ordinal);
        }

        return text;
    }
}

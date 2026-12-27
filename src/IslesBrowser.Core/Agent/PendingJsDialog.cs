namespace IslesBrowser.Core.Agent;

/// <summary>
/// 表示当前阻塞页面事件循环的原生 JavaScript 弹窗（<c>alert</c> / <c>confirm</c> / <c>prompt</c> / <c>beforeunload</c>），
/// 由长连接 CDP 事件通道立即捕获上报，避免命令队列永久卡死。
/// </summary>
/// <param name="TargetId">触发弹窗的页面 Target 标识。</param>
/// <param name="DialogType">弹窗类型。</param>
/// <param name="Message">经脱敏净化的弹窗提示文案。</param>
/// <param name="Url">触发弹窗的页面 URL。</param>
/// <param name="DefaultPrompt">可选默认输入提示（仅 <c>prompt</c>）。</param>
/// <param name="OpenedAtUtc">弹窗打开 UTC 时间。</param>
public sealed record PendingJsDialog(
    string TargetId,
    string DialogType,
    string Message,
    string Url,
    string? DefaultPrompt,
    DateTimeOffset OpenedAtUtc)
{
    private const int MaxPreviewLength = 200;

    /// <summary>
    /// 获取可供显示的默认文字：已脱敏并限制长度；没有默认文字时为空字符串。
    /// </summary>
    public string DefaultPromptPreview
    {
        get
        {
            var text = AgentObservationSanitizer.RedactSecrets(DefaultPrompt);
            return text.Length > MaxPreviewLength ? text[..MaxPreviewLength] + "…" : text;
        }
    }
}

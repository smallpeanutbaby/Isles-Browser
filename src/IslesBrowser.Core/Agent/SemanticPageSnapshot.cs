using System.Globalization;
using System.Text;

namespace IslesBrowser.Core.Agent;

/// <summary>
/// 页面的结构化语义快照（含代次 <c>DocumentEpoch</c>、显式降级标记、阻塞原生弹窗与最多 120 个受控脱敏交互元素）。
/// </summary>
/// <param name="TargetId">目标标签页标识。</param>
/// <param name="DocumentEpoch">单调递增页面快照代次（主框导航、切换或断线重连后立即递增）。</param>
/// <param name="Url">当前页面 URL。</param>
/// <param name="Title">经脱敏的页面标题。</param>
/// <param name="ReadyState">文档加载状态。</param>
/// <param name="ViewportWidth">视口宽度。</param>
/// <param name="ViewportHeight">视口高度。</param>
/// <param name="ClosedShadowSuspected">是否检测到疑似存在无法穿透的 closed Shadow DOM（显式降级标记）。</param>
/// <param name="FrameCoordinateFallback">跨 iframe 坐标变换是否触发了估算降级（显式降级标记）。</param>
/// <param name="SnapshotTruncated">是否因命中硬上限（120 元素或 16 KB 文本）被截断（显式降级标记）。</param>
/// <param name="PendingDialog">若当前存在阻塞中的原生 JS 弹窗，记录其详情。</param>
/// <param name="Elements">经限量与脱敏的可交互元素列表。</param>
/// <param name="TextExcerpt">经脱敏与截断的页面正文摘要。</param>
public sealed record SemanticPageSnapshot(
    string TargetId,
    long DocumentEpoch,
    string Url,
    string Title,
    string ReadyState,
    int ViewportWidth,
    int ViewportHeight,
    bool ClosedShadowSuspected,
    bool FrameCoordinateFallback,
    bool SnapshotTruncated,
    PendingJsDialog? PendingDialog,
    IReadOnlyList<SemanticSnapshotElement> Elements,
    string TextExcerpt)
{
    /// <summary>
    /// 获取键盘焦点所在、但未被收录进 <see cref="Elements"/> 的元素描述（如 iframe、closed Shadow DOM 宿主或自定义控件）；
    /// 焦点已收录或页面无焦点时为空。
    /// </summary>
    public string? UnlistedFocus { get; init; }

    /// <summary>
    /// 获取整页出现的金额指纹（正文、输入框、已选中的金额选项，含 open Shadow DOM 与同源 iframe），
    /// 用于确认支付类动作在等待审批期间金额未变。仅供核对使用，不会输出给模型。
    /// </summary>
    public string? PageAmounts { get; init; }

    /// <summary>
    /// 获取页面内容的采集时刻，用于核对倒计时的减少量是否与实际经过的时间相符。
    /// </summary>
    public DateTimeOffset CapturedAtUtc { get; init; }

    /// <summary>
    /// 渲染为面向大模型的紧凑结构化文本并强制套上随机不可信数据边界（防 Prompt Injection）。
    /// </summary>
    /// <returns>受控脱敏且带随机边界的观测文本。</returns>
    public string FormatUntrustedForModel()
    {
        var sb = new StringBuilder(1024);
        sb.Append(CultureInfo.InvariantCulture, $"[snapshot=g{DocumentEpoch} target={TargetId} url={Url} title=\"{Title}\" ready={ReadyState} viewport={ViewportWidth}x{ViewportHeight}");
        if (ClosedShadowSuspected)
        {
            sb.Append(" closedShadowSuspected=true");
        }

        if (FrameCoordinateFallback)
        {
            sb.Append(" frameCoordinateFallback=true");
        }

        if (SnapshotTruncated)
        {
            sb.Append(" snapshotTruncated=true");
        }

        sb.AppendLine("]");

        if (PendingDialog is not null)
        {
            var defaultText = PendingDialog.DefaultPromptPreview.Length == 0
                ? string.Empty
                : $" default=\"{PendingDialog.DefaultPromptPreview}\"";
            sb.AppendLine(CultureInfo.InvariantCulture, $"[PENDING_JS_DIALOG type={PendingDialog.DialogType} message=\"{PendingDialog.Message}\"{defaultText}]");
        }

        for (var i = 0; i < Elements.Count; i++)
        {
            var el = Elements[i];
            sb.Append(CultureInfo.InvariantCulture, $"[{el.RefId}] {el.Role} \"{el.Name}\"");
            if (!string.IsNullOrEmpty(el.Value))
            {
                sb.Append(CultureInfo.InvariantCulture, $" value=\"{el.Value}\"");
            }

            if (el.Disabled)
            {
                sb.Append(" disabled");
            }

            if (el.InShadowDom)
            {
                sb.Append(" shadow");
            }

            if (el.HighRiskHint)
            {
                sb.Append(" [HIGH_RISK_HINT]");
            }

            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(TextExcerpt))
        {
            sb.AppendLine("--- EXCERPT ---");
            sb.AppendLine(TextExcerpt);
        }

        return AgentObservationSanitizer.WrapUntrustedWebContent("semantic_snapshot", sb.ToString(), maxLength: 16384);
    }
}

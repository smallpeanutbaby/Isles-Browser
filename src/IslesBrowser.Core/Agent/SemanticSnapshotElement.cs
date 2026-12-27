namespace IslesBrowser.Core.Agent;

/// <summary>
/// 描述语义快照中的单个可交互元素及其代次短引用（<c>g{epoch}:e{n}</c>）、跨 Frame 视口坐标与安全提示。
/// </summary>
/// <param name="RefId">带快照代次的短引用（如 <c>g3:e12</c>）。</param>
/// <param name="FrameId">所属 Frame 标识。</param>
/// <param name="BackendNodeId">Chromium 底层 <c>DOM.BackendNodeId</c>。</param>
/// <param name="Role">无障碍角色（如 <c>button</c>、<c>textbox</c>、<c>link</c>、<c>combobox</c>）。</param>
/// <param name="Tag">小写 HTML 标签名。</param>
/// <param name="Name">经脱敏与截断（≤120 字）的无障碍名称或可见文本。</param>
/// <param name="InputType">输入控件类型（如 <c>text</c>、<c>password</c>、<c>submit</c>）。</param>
/// <param name="Value">经脱敏处理的当前值（密码框强制仅保留长度占位符）。</param>
/// <param name="Placeholder">可选占位提示文本。</param>
/// <param name="Disabled">是否处于禁用状态。</param>
/// <param name="InShadowDom">是否位于 open Shadow DOM 内部。</param>
/// <param name="X">经跨 Frame 偏移变换后的视口中心横坐标。</param>
/// <param name="Y">经跨 Frame 偏移变换后的视口中心纵坐标。</param>
/// <param name="Width">元素可见宽度。</param>
/// <param name="Height">元素可见高度。</param>
/// <param name="FormAction">可选关联表单的 <c>action</c> 目标地址。</param>
/// <param name="HighRiskHint">是否已命中高危策略提示。</param>
public sealed record SemanticSnapshotElement(
    string RefId,
    string FrameId,
    long BackendNodeId,
    string Role,
    string Tag,
    string Name,
    string? InputType,
    string? Value,
    string? Placeholder,
    bool Disabled,
    bool InShadowDom,
    double X,
    double Y,
    double Width,
    double Height,
    string? FormAction,
    bool HighRiskHint)
{
    /// <summary>
    /// 获取元素所在行/卡片的上下文指纹（链接地址、同容器文本与字段值），用于区分名称相同的多个元素。
    /// 仅供审批后重新匹配使用，不会输出给模型。
    /// </summary>
    public string? ContextText { get; init; }

    /// <summary>
    /// 获取把时间读数替换为占位符后的元素指纹（含名称），供 <see cref="ContextText"/> 因倒计时走动而对不上时再次核对；
    /// 被替换的读数按出现次序记录在 <see cref="ClockReadings"/>，两者须一并核对。
    /// </summary>
    public string? StableContextText { get; init; }

    /// <summary>
    /// 获取 <see cref="StableContextText"/> 中被替换掉的时间读数，用于确认它们确实在倒数，而不是换成了另一个时间。
    /// </summary>
    public IReadOnlyList<SnapshotClockReading> ClockReadings { get; init; } = [];

    /// <summary>
    /// 获取输入框所在表单的默认提交按钮文案与提交地址；非输入框或无提交按钮时为空。
    /// </summary>
    public string? SubmitLabel { get; init; }

    /// <summary>
    /// 获取该元素在采集快照时是否持有键盘焦点（回车/空格会作用于它）。
    /// </summary>
    public bool IsFocused { get; init; }

    /// <summary>
    /// 获取原生下拉框的选项；其他元素为空列表。
    /// </summary>
    public IReadOnlyList<SnapshotSelectOption> Options { get; init; } = [];

    /// <summary>
    /// 按提交值或可见文本查找下拉选项（忽略首尾空白，多个匹配时取第一个）。
    /// </summary>
    /// <param name="valueOrText">目标选项值或文本。</param>
    /// <returns>匹配的选项；没有时返回 <see langword="null"/>。</returns>
    public SnapshotSelectOption? FindOption(string? valueOrText)
    {
        var wanted = valueOrText?.Trim();
        return wanted is null
            ? null
            : Options.FirstOrDefault(o =>
                string.Equals(o.Value.Trim(), wanted, StringComparison.Ordinal) ||
                string.Equals(o.Text.Trim(), wanted, StringComparison.Ordinal));
    }
}

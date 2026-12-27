namespace IslesBrowser.Core.Agent;

/// <summary>
/// 描述快照中原生下拉框（<c>select</c>）的一个选项。
/// </summary>
/// <param name="Value">选项提交值。</param>
/// <param name="Text">选项可见文本。</param>
public sealed record SnapshotSelectOption(string Value, string Text);

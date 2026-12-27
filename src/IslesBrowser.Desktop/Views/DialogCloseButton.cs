using AwA.Arc;
using AwAUI.UI;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建各模态对话框右上角统一的关闭按钮。
/// </summary>
internal static class DialogCloseButton
{
    /// <summary>
    /// 生成关闭按钮节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="onClose">点击后的回调。</param>
    /// <returns>按钮节点。</returns>
    public static ClickArea Build(string locale, Action onClose) => new()
    {
        Class = "isles-click isles-dialog-close-btn",
        AriaLabel = ShellLocalization.T(locale, "common.close"),

        // 不进入 Tab 顺序：否则弹窗打开时焦点会先落在它上面而不是第一个输入框；键盘用户可用 Esc 或“取消”。
        TabIndex = -1,
        OnClick = _ => onClose(),
        Children = [new Icon(ArcIcons.X) { Size = "16px" }],
    };
}

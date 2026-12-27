using AwAUI.UI;
using ArcDialog = AwA.Arc.Dialog;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“永久删除浏览器环境”二次确认模态对话框，防止误点直接清空环境的本地资料。
/// </summary>
internal static class DeleteProfileDialogView
{
    /// <summary>
    /// 确认弹窗中最多直接列出的名称数量，超出部分以“另有 N 个”折叠。
    /// </summary>
    private const int NamePreviewLimit = 8;

    /// <summary>
    /// 生成删除浏览器环境的二次确认对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="profileName">待删除环境名称。</param>
    /// <param name="scheduleNames">指向该环境、删除后会被停用的定时任务名称。</param>
    /// <param name="busy">是否正在删除。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onConfirm">用户确认永久删除后的回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        bool open,
        string profileName,
        IReadOnlyList<string> scheduleNames,
        bool busy,
        Action<bool> onOpenChanged,
        Action onConfirm)
    {
        ArgumentNullException.ThrowIfNull(scheduleNames);
        return ConfirmDialogView.BuildCore(
            locale,
            open,
            ShellLocalization.T(locale, "dialog.deleteProfile.title"),
            [
                new Text(ShellLocalization.Tf(locale, "dialog.deleteProfile.body", profileName)) { Class = "isles-dialog-error" },
                .. BuildScheduleWarning(locale, scheduleNames),
            ],
            ShellLocalization.T(locale, busy ? "dialog.deleteProfile.busy" : "dialog.deleteProfile.submit"),
            busy,
            onOpenChanged,
            onConfirm);
    }

    /// <summary>
    /// 生成批量永久删除浏览器环境的二次确认对话框节点，列出待删数量与名称预览。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="open">是否打开弹窗。</param>
    /// <param name="profileNames">待删除环境名称列表（按勾选时的快照）。</param>
    /// <param name="scheduleNames">指向这些环境、删除后会被停用的定时任务名称。</param>
    /// <param name="busy">是否正在删除。</param>
    /// <param name="onOpenChanged">弹窗开关状态变化回调。</param>
    /// <param name="onConfirm">用户确认永久删除后的回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog BuildBulk(
        string locale,
        bool open,
        IReadOnlyList<string> profileNames,
        IReadOnlyList<string> scheduleNames,
        bool busy,
        Action<bool> onOpenChanged,
        Action onConfirm)
    {
        ArgumentNullException.ThrowIfNull(profileNames);
        ArgumentNullException.ThrowIfNull(scheduleNames);
        return ConfirmDialogView.BuildCore(
            locale,
            open,
            ShellLocalization.T(locale, "dialog.bulkDeleteProfiles.title"),
            [
                new Text(ShellLocalization.Tf(locale, "dialog.bulkDeleteProfiles.body", profileNames.Count)) { Class = "isles-dialog-error" },
                new Text(PreviewNames(locale, profileNames)) { Class = "isles-field-hint" },
                .. BuildScheduleWarning(locale, scheduleNames),
            ],
            busy
                ? ShellLocalization.T(locale, "dialog.deleteProfile.busy")
                : ShellLocalization.Tf(locale, "dialog.bulkDeleteProfiles.submit", profileNames.Count),
            busy,
            onOpenChanged,
            onConfirm);
    }

    /// <summary>
    /// 生成“这些定时任务会被停用”的提醒；没有受影响的任务时不生成任何节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="scheduleNames">受影响的定时任务名称。</param>
    /// <returns>零个或一个文本节点。</returns>
    private static Node[] BuildScheduleWarning(string locale, IReadOnlyList<string> scheduleNames)
    {
        if (scheduleNames.Count == 0)
        {
            return [];
        }

        var text = ShellLocalization.Tf(locale, "dialog.deleteProfile.schedules", scheduleNames.Count, PreviewNames(locale, scheduleNames));
        return [new Text(text) { Class = "isles-dialog-error" }];
    }

    /// <summary>
    /// 把名称列表拼成一行预览，超出上限的部分折叠为数量。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="names">名称列表。</param>
    /// <returns>预览文本。</returns>
    private static string PreviewNames(string locale, IReadOnlyList<string> names)
    {
        var preview = string.Join(ShellLocalization.T(locale, "common.listSeparator"), names.Take(NamePreviewLimit));
        return names.Count > NamePreviewLimit
            ? preview + ShellLocalization.Tf(locale, "dialog.bulkDeleteProfiles.more", names.Count - NamePreviewLimit)
            : preview;
    }
}

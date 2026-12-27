using System.Globalization;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using IslesBrowser.Core.Agent;
using IslesBrowser.Core.Automation;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Desktop;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;
using IslesBrowser.Desktop.Views;
using Xunit;
using ClickArea = AwAUI.UI.Button;

namespace IslesBrowser.Tests.Desktop;

/// <summary>
/// 验证桌面端外壳与主要页面的可访问性：可点击区域都是真正的按钮、图标按钮有名称、
/// 文字与焦点环对比度达标、任务状态可区分，以及任务输入框的键盘行为。
/// </summary>
public sealed class ShellAccessibilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static readonly BrowserProfile SampleProfile = new(Guid.NewGuid(), "Shop-US-01", "TeamA", null, null, Now, Now);

    private static readonly AgentProviderConfig SampleProvider = new(
        Guid.NewGuid(), "Local", "openai-compatible", "http://127.0.0.1:11434/v1", "demo-model", null, 25, 60, null, Now, Now);

    /// <summary>
    /// 验证按钮重置类排在所有组件类之前且不带悬停规则，否则会反过来盖掉组件自己的外观。
    /// </summary>
    [Fact]
    public void ClickReset_IsFirstRule_AndHasNoHoverRule()
    {
        var firstRule = ShellStyles.Css.IndexOf(".isles-", StringComparison.Ordinal);

        Assert.Equal(ShellStyles.Css.IndexOf(".isles-click {", StringComparison.Ordinal), firstRule);
        Assert.Contains(".isles-click:focus-visible", ShellStyles.Css, StringComparison.Ordinal);
        Assert.DoesNotContain(".isles-click:hover", ShellStyles.Css, StringComparison.Ordinal);
    }

    /// <summary>
    /// 验证侧边栏、标题栏与各页面中能点击的元素都是按钮（可用键盘操作），没有文字的按钮都有无障碍名称。
    /// </summary>
    /// <param name="locale">界面语言代码。</param>
    [Theory]
    [InlineData(AppLocalizer.ZhCnCode)]
    [InlineData(AppLocalizer.EnUsCode)]
    public void ClickableElements_AreButtons_WithAccessibleNames(string locale)
    {
        ArcControls.Register();
        ArcTheme.Register();

        var proxy = new ProxyServer(Guid.NewGuid(), "US-Res-01", ProxyProtocol.Socks5, "198.51.100.10", 45001, null, HasPassword: false, null, Now, Now);
        var kernel = new KernelInfo(@"D:\kernel\chrome.exe", "159.0.8154.59", KernelCodecProfile.Oss, KernelSourceKind.Settings);
        var idleSync = new WindowSyncStatus(false, null, [], 0, 20, 120, null);
        var pages = new List<Node>
        {
            BuildSidebar(locale, CreateRuns(20, AgentRunStatus.Completed)),
            ShellWindowTitleBar.Build(maximized: true, () => { }, () => { }, () => { }, locale),
            BuildAgentPage(locale, skills: [CreateSkill("Other goal")]),
            ProfilesPageView.Build(locale, [SampleProfile], [proxy], new Dictionary<Guid, ProfileSessionInfo>(), new HashSet<Guid>(), new HashSet<Guid> { SampleProfile.Id }, CreateProfileDialogView.DirectProxyOptionValue, string.Empty, false, idleSync, true, string.Empty, ProfileGroupFilter.AllGroupKey, null, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, _ => { }, _ => { }, _ => { }, (_, _) => { }, (_, _) => { }),
            ProxiesPageView.Build(locale, [proxy], new Dictionary<Guid, int>(), new HashSet<Guid>(), false, string.Empty, null, _ => { }, () => { }, () => { }, (_, _) => { }, () => { }, () => { }, (_, _, _) => { }),
        };
        foreach (var tab in new[] { SettingsPageView.TabAppearance, SettingsPageView.TabKernel, SettingsPageView.TabAutomation, SettingsPageView.TabAi, SettingsPageView.TabStorage })
        {
            pages.Add(SettingsPageView.Build(locale, "auto", true, true, kernel, string.Empty, AppSettings.DefaultIpLookupUrl, true, true, "0", null, @"D:\data\automation-api.json", @"D:\data", false, false, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, _ => { }, _ => { }, () => { }, activeSettingsTab: tab));
        }

        foreach (var page in pages)
        {
            var clickable = CollectNodes<ElementNode>(page).Where(n => n.OnClick is not null).ToList();
            Assert.NotEmpty(clickable);
            foreach (var node in clickable)
            {
                var button = Assert.IsType<ClickArea>(node);
                Assert.True(
                    CollectTexts(button).Any(t => !string.IsNullOrWhiteSpace(t)) || !string.IsNullOrWhiteSpace(button.AriaLabel),
                    "A clickable element without text must have an accessible name.");
            }
        }
    }

    /// <summary>
    /// 验证深浅主题下各级文字在所有表面（含悬停与选中底色）上的对比度不低于 4.5:1，焦点环与输入框边框不低于 3:1。
    /// </summary>
    /// <param name="isDark">是否为深色主题。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThemeColors_MeetContrastRequirements(bool isDark)
    {
        var builder = new ArcThemeBuilder(ArcThemeState.Default);
        IslesBrowser.Desktop.AppTheme.Configure(builder, isDark);
        var css = builder.Build().CssOverrides;

        string[] plain = ["--arc-background", "--arc-surface-muted", "--arc-surface", "--arc-surface-raised", "--isles-sidebar-bg"];
        var surfaces = plain.Select(name => Over(css[name], (0, 0, 0))).ToList();
        var hovered = surfaces.Select(s => Over(css["--isles-hover-bg"], s)).ToList();
        var active = surfaces.Select(s => Over(css["--isles-active-bg"], s)).ToList();
        string[] newTask = ["--isles-newtask-bg", "--isles-newtask-hover", "--isles-newtask-active"];
        List<(double R, double G, double B)> all = [.. surfaces, .. hovered, .. active, .. newTask.Select(name => Over(css[name], (0, 0, 0)))];

        foreach (var text in new[] { "--arc-foreground", "--arc-text-secondary", "--arc-text-muted" })
        {
            AssertContrast(css[text], all, 4.5, text);
        }

        foreach (var tone in new[] { "ok", "warn", "danger" })
        {
            var tints = surfaces.Concat(hovered).Select(s => Over(css[$"--isles-{tone}-bg"], s));
            AssertContrast(css[$"--isles-{tone}-fg"], tints, 4.5, $"{tone} on tint");
        }

        AssertContrast(css["--isles-send-idle-fg"], [Over(css["--isles-send-idle-bg"], (0, 0, 0))], 4.5, "send idle");
        AssertContrast(css["--arc-focus-ring"], all, 3, "focus ring");
        AssertContrast(css["--isles-control-border"], surfaces, 3, "control border");
    }

    /// <summary>
    /// 验证侧边栏里运行中、待审批与已暂停的任务有各自的文字与圆点形状，且有任务运行时仍显示快捷键提示。
    /// </summary>
    [Fact]
    public void Sidebar_DistinguishesActiveRunStates_AndKeepsShortcutHint()
    {
        const string Locale = AppLocalizer.EnUsCode;
        AgentRunStatus[] statuses = [AgentRunStatus.Running, AgentRunStatus.WaitingApproval, AgentRunStatus.Paused];

        var sidebar = BuildSidebar(Locale, [.. statuses.Select((s, i) => CreateRun($"Goal {i}", s))]);

        var texts = CollectTexts(sidebar);
        var labels = statuses.Select(s => AgentPageView.LocalizeRunStatus(Locale, s)).ToList();
        Assert.Equal(3, labels.Distinct(StringComparer.Ordinal).Count());
        Assert.All(labels, label => Assert.Contains(label, texts));
        Assert.Equal(3, CollectNodes<StatusDot>(sidebar).Where(d => labels.Contains(d.Label ?? string.Empty)).Select(d => d.Shape).Distinct().Count());
        Assert.Contains("Ctrl+N", texts);
    }

    /// <summary>
    /// 验证任务较多时收起列表仍保留等待审批的旧任务，并可展开查看全部。
    /// </summary>
    [Fact]
    public void Sidebar_CollapsedTaskList_KeepsPendingApproval_AndCanShowAll()
    {
        const string Locale = AppLocalizer.EnUsCode;
        AgentRun[] runs = [.. CreateRuns(20, AgentRunStatus.Completed), CreateRun("Pay invoice", AgentRunStatus.WaitingApproval)];
        var toggled = 0;

        var collapsed = CollectTexts(BuildSidebar(Locale, runs, onToggleShowAllRuns: () => toggled++));
        Assert.Contains("Pay invoice", collapsed);
        Assert.DoesNotContain("Goal 19", collapsed);

        var expanded = BuildSidebar(Locale, runs, showAllRuns: true, onToggleShowAllRuns: () => toggled++);
        Assert.Contains("Goal 19", CollectTexts(expanded));

        var toggle = Assert.Single(
            CollectNodes<ClickArea>(expanded),
            b => CollectTexts(b).Contains(ShellLocalization.T(Locale, "sidebar.tasksCollapse")));
        toggle.OnClick!(null!);
        Assert.Equal(1, toggled);
    }

    /// <summary>
    /// 验证只有存在已结束的任务时才显示「清除历史任务」按钮，且按钮带有可读名称。
    /// </summary>
    [Fact]
    public void Sidebar_ClearTasksButton_AppearsOnlyWithFinishedRuns()
    {
        const string Locale = AppLocalizer.EnUsCode;
        var label = ShellLocalization.T(Locale, "sidebar.clearTasks");
        var cleared = 0;

        var active = BuildSidebar(Locale, CreateRuns(1, AgentRunStatus.Running), onClearRuns: () => cleared++);
        Assert.DoesNotContain(CollectNodes<ClickArea>(active), b => b.AriaLabel == label);

        var finished = BuildSidebar(Locale, CreateRuns(1, AgentRunStatus.Completed), onClearRuns: () => cleared++);
        Assert.Single(CollectNodes<ClickArea>(finished), b => b.AriaLabel == label).OnClick!(null!);
        Assert.Equal(1, cleared);
    }

    /// <summary>
    /// 验证任务输入框按 Enter 发送一次、长按重复不再发送，按 Shift+Enter 只换行。
    /// </summary>
    [Fact]
    public void AgentGoalInput_EnterSends_AndShiftEnterInsertsNewLine()
    {
        ArcControls.Register();
        ArcTheme.Register();
        var goal = "Check dashboard";
        var started = 0;
        var root = new UIRoot();
        var pipeline = new RenderPipeline(OperatingSystem.IsWindows()
            ? new AwAUI.Text.DefaultTextEngine(AwAUI.Text.SystemFonts.CreateCollection())
            : new AwAUI.Text.Testing.TestTextEngine());
        pipeline.SetViewport(new AwAUI.Size(1200, 760), 1f);
        root.Pipeline = pipeline;
        root.Mount(BuildAgentPage(AppLocalizer.EnUsCode, goal: goal, onGoalChanged: v => goal = v, onStartRun: () => started++));
        root.RunUntilIdle();
        pipeline.Run(root);

        var input = Assert.Single(EnumerateSubtree(root.RootElement).OfType<InputElement>(), e => e.IsMultiline);
        Assert.True(input.Focus());

        var shiftEnter = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.Shift, isRepeat: false, nativeCode: 13, TimeSpan.Zero, "Enter");
        root.Input.DispatchKey(in shiftEnter);
        root.RunUntilIdle();
        Assert.Equal(0, started);
        Assert.Contains('\n', goal);

        var goalBeforeSend = goal;
        var enter = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, isRepeat: false, nativeCode: 13, TimeSpan.FromMilliseconds(100), "Enter");
        root.Input.DispatchKey(in enter);
        var repeat = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, isRepeat: true, nativeCode: 13, TimeSpan.FromMilliseconds(600), "Enter");
        root.Input.DispatchKey(in repeat);
        root.RunUntilIdle();
        Assert.Equal(1, started);
        Assert.Equal(goalBeforeSend, goal);

        root.Unmount();
    }

    /// <summary>
    /// 验证已有域名时域名编辑行仍可收起，已有技能时仍可保存新技能，而与已有技能相同的内容不再提供保存入口。
    /// </summary>
    [Fact]
    public void AgentComposer_DomainsRowCollapses_AndSaveSkillStaysAvailable()
    {
        const string Locale = AppLocalizer.EnUsCode;
        var domainsLabel = ShellLocalization.T(Locale, "agent.domainsCompactLabel");
        var saveLabel = ShellLocalization.T(Locale, "agent.saveSkillBtn");

        var collapsed = CollectTexts(BuildAgentPage(Locale, skills: [CreateSkill("Other goal")], domainsExpanded: false));
        Assert.DoesNotContain(domainsLabel, collapsed);
        Assert.Contains(ShellLocalization.Tf(Locale, "agent.domainsCount", 1), collapsed);
        Assert.Contains(saveLabel, collapsed);

        var expanded = CollectTexts(BuildAgentPage(Locale, skills: [CreateSkill("Check dashboard")], domainsExpanded: true));
        Assert.Contains(domainsLabel, expanded);
        Assert.DoesNotContain(saveLabel, expanded);
    }

    /// <summary>构建带固定参数的侧边栏。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="runs">任务列表。</param>
    /// <param name="showAllRuns">是否展开全部任务。</param>
    /// <param name="onToggleShowAllRuns">展开/收起回调。</param>
    /// <param name="onClearRuns">清除历史任务回调。</param>
    /// <returns>侧边栏节点。</returns>
    private static Div BuildSidebar(
        string locale,
        AgentRun[] runs,
        bool showAllRuns = false,
        Action? onToggleShowAllRuns = null,
        Action? onClearRuns = null) =>
        ShellSidebar.Build(
            locale,
            NavSection.Agent,
            isDark: true,
            1,
            1,
            1,
            runs.Count(r => r.Status == AgentRunStatus.Running),
            null,
            _ => { },
            _ => { },
            _ => { },
            recentRuns: runs,
            showAllRuns: showAllRuns,
            onToggleShowAllRuns: onToggleShowAllRuns,
            onClearRuns: onClearRuns);

    /// <summary>构建尚未开始任务、可以直接发送的 AI 任务页。</summary>
    /// <param name="locale">界面语言代码。</param>
    /// <param name="goal">任务目标。</param>
    /// <param name="skills">已保存技能。</param>
    /// <param name="domainsExpanded">是否展开域名编辑行。</param>
    /// <param name="onGoalChanged">目标变更回调。</param>
    /// <param name="onStartRun">发送回调。</param>
    /// <returns>页面节点。</returns>
    private static Div BuildAgentPage(
        string locale,
        string goal = "Check dashboard",
        AgentSkill[]? skills = null,
        bool domainsExpanded = false,
        Action<string>? onGoalChanged = null,
        Action? onStartRun = null) =>
        AgentPageView.Build(
            locale,
            [SampleProfile],
            [SampleProvider],
            skills ?? [],
            [],
            SampleProfile.Id.ToString("D"),
            SampleProvider.Id.ToString("D"),
            goal,
            "example.com",
            allowAnyPublicDomains: false,
            enableSidePanel: true,
            activeRunId: null,
            activeRunStatus: null,
            liveThoughtBuffer: string.Empty,
            timelineSteps: [],
            selectedRunSummary: null,
            isRunning: false,
            hasKernel: true,
            _ => { },
            _ => { },
            onGoalChanged ?? (_ => { }),
            _ => { },
            _ => { },
            _ => { },
            onStartRun ?? (() => { }),
            () => { },
            () => { },
            () => { },
            () => { },
            _ => { },
            () => { },
            domainsExpanded: domainsExpanded);

    /// <summary>生成指定数量、同一状态的任务记录，目标依次为 Goal 0、Goal 1……</summary>
    /// <param name="count">数量。</param>
    /// <param name="status">任务状态。</param>
    /// <returns>任务列表。</returns>
    private static AgentRun[] CreateRuns(int count, AgentRunStatus status) =>
        [.. Enumerable.Range(0, count).Select(i => CreateRun($"Goal {i.ToString(CultureInfo.InvariantCulture)}", status))];

    /// <summary>生成单条任务记录。</summary>
    /// <param name="goal">任务目标。</param>
    /// <param name="status">任务状态。</param>
    /// <returns>任务记录。</returns>
    private static AgentRun CreateRun(string goal, AgentRunStatus status) =>
        new(Guid.NewGuid(), null, null, null, null, goal, status, "test", 1, 25, 0, 0, null, null, Now, null);

    /// <summary>生成技能记录。</summary>
    /// <param name="prompt">技能指令。</param>
    /// <returns>技能记录。</returns>
    private static AgentSkill CreateSkill(string prompt) =>
        new(Guid.NewGuid(), "Sample", "1.0.0", "local", "user", prompt, [], "default", string.Empty, null, null, Now, Now);

    /// <summary>断言前景色在每个背景上的对比度都不低于要求。</summary>
    /// <param name="foreground">前景色 CSS 值。</param>
    /// <param name="backgrounds">不透明背景色。</param>
    /// <param name="required">最低对比度。</param>
    /// <param name="name">失败提示中的名称。</param>
    private static void AssertContrast(string foreground, IEnumerable<(double R, double G, double B)> backgrounds, double required, string name)
    {
        foreach (var background in backgrounds)
        {
            var a = Luminance(Over(foreground, background));
            var b = Luminance(background);
            var ratio = (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
            Assert.True(ratio >= required, $"{name}: {ratio:F2} < {required} on {background}.");
        }
    }

    /// <summary>把 <c>#rrggbb</c> 或 <c>rgba()</c> 颜色叠加到不透明背景上。</summary>
    /// <param name="css">CSS 颜色值。</param>
    /// <param name="background">不透明背景色。</param>
    /// <returns>叠加后的颜色（0–255）。</returns>
    private static (double R, double G, double B) Over(string css, (double R, double G, double B) background)
    {
        if (css.StartsWith('#'))
        {
            var rgb = Convert.FromHexString(css[1..]);
            return (rgb[0], rgb[1], rgb[2]);
        }

        var p = css["rgba(".Length..^1].Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        return (
            (p[0] * p[3]) + (background.R * (1 - p[3])),
            (p[1] * p[3]) + (background.G * (1 - p[3])),
            (p[2] * p[3]) + (background.B * (1 - p[3])));
    }

    /// <summary>计算 WCAG 相对亮度。</summary>
    /// <param name="color">颜色（0–255）。</param>
    /// <returns>相对亮度。</returns>
    private static double Luminance((double R, double G, double B) color)
    {
        return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

        static double Linear(double channel)
        {
            var c = channel / 255;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }

    /// <summary>收集节点树中的全部文本。</summary>
    /// <param name="node">起始节点。</param>
    /// <returns>文本列表。</returns>
    private static List<string> CollectTexts(Node node) => [.. CollectNodes<Text>(node).Select(t => t.Content ?? string.Empty)];

    /// <summary>递归收集声明式节点树中指定类型的节点。</summary>
    /// <typeparam name="T">目标节点类型。</typeparam>
    /// <param name="node">起始节点。</param>
    /// <returns>匹配列表。</returns>
    private static List<T> CollectNodes<T>(Node node)
        where T : Node
    {
        var found = new List<T>();
        Visit(node);
        return found;

        void Visit(Node current)
        {
            if (current is T match)
            {
                found.Add(match);
            }

            IEnumerable<Node>? children = current switch
            {
                ElementNode el => el.Children,
                AwA.Arc.Button btn => btn.Children,
                Tooltip tip => tip.Children,
                Badge badge => badge.Children,
                _ => null,
            };
            foreach (var child in children ?? [])
            {
                Visit(child);
            }
        }
    }

    /// <summary>深度优先遍历已挂载元素子树。</summary>
    /// <param name="root">子树根。</param>
    /// <returns>元素序列。</returns>
    private static IEnumerable<Element> EnumerateSubtree(Element root)
    {
        yield return root;
        for (var i = 0; i < root.Children.Count; i++)
        {
            foreach (var child in EnumerateSubtree(root.Children[i]))
            {
                yield return child;
            }
        }
    }
}

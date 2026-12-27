namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 集中存放桌面端主壳子布局、无边框标题栏、表格工作区、全高分栏面板、极简 AI 画布与模态对话框的全局 CSS 样式表。
/// 所有输入框规则统一命中 AwA.Arc 真实渲染节点 <c>div[data-slot="arc-input"]</c>，彻底消除框套框与高噪实线边框。
/// </summary>
internal static class ShellStyles
{
    /// <summary>
    /// 桌面端主壳子全局布局样式文本。
    /// </summary>
    public const string Css = """
        /* ── 可点击区域：用真正的按钮获得键盘操作，去掉按钮自带外观；与组件类权重相同，必须放在最前面才能被它们覆盖 ── */
        .isles-click {
            display: block;
            align-items: stretch;
            justify-content: flex-start;
            padding: 0;
            border: 0 solid transparent;
            border-radius: 0;
            background-color: transparent;
            color: inherit;
            font: inherit;
            text-align: inherit;
            white-space: normal;
            cursor: pointer;
            user-select: none;
            outline-offset: 2px;
        }
        .isles-click:focus-visible {
            outline: 2px solid var(--arc-focus-ring);
        }
        /* 撑满滚动容器的整行控件把焦点环画在内侧，避免被容器裁掉 */
        .isles-nav-item,
        .isles-nav-subitem,
        .isles-new-task-btn,
        .isles-kernel-pill,
        .isles-sidebar-task-item,
        .isles-sidebar-task-more,
        .isles-operator-item,
        .isles-settings-nav-item,
        .isles-ai-link-row,
        .isles-sync-follower-row,
        .isles-seg-item {
            outline-offset: -2px;
        }
        .isles-click:disabled {
            opacity: 0.5;
            cursor: default;
        }

        .isles-shell {
            display: flex;
            flex-direction: row;
            width: 100%;
            height: 100%;
            background-color: var(--arc-background);
            color: var(--arc-foreground);
        }

        /* ── 左侧导航栏（低噪深邃纵向锚点） ── */
        .isles-sidebar {
            display: flex;
            flex-direction: column;
            justify-content: space-between;
            width: 232px;
            min-width: 232px;
            padding: 14px 10px 12px 10px;
            border-right: 1px solid var(--arc-border-subtle);
            background-color: var(--isles-sidebar-bg);
        }
        .isles-sidebar-top {
            display: flex;
            flex-direction: column;
            gap: 10px;
            flex-shrink: 0;
        }
        .isles-brand {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            padding: 4px 8px 6px 8px;
        }
        .isles-brand-text {
            display: flex;
            flex-direction: column;
            gap: 1px;
            min-width: 0;
        }
        .isles-brand-title {
            font-size: var(--isles-text-lg);
            font-weight: 700;
            color: var(--arc-foreground);
        }
        .isles-brand-sub {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-new-task-btn {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            height: 36px;
            padding: 0 11px;
            border-radius: var(--isles-radius-md);
            border: 1px solid transparent;
            background-color: var(--isles-newtask-bg);
            color: var(--arc-foreground);
            cursor: pointer;
        }
        .isles-new-task-btn:hover {
            background-color: var(--isles-newtask-hover);
        }
        .isles-new-task-btn-active,
        .isles-new-task-btn-active:hover {
            background-color: var(--isles-newtask-active);
            border-color: var(--arc-border-subtle);
        }
        .isles-shortcut-cap {
            font-size: var(--isles-text-xs);
            font-weight: 500;
            color: var(--arc-text-muted);
        }
        .isles-count-pill {
            min-width: 16px;
            padding: 0 5px;
            border-radius: var(--isles-radius-pill);
            background-color: var(--arc-primary);
            color: var(--arc-primary-foreground);
            font-size: var(--isles-text-xs);
            font-weight: 600;
            text-align: center;
        }
        .isles-nav {
            display: flex;
            flex-direction: column;
            gap: 2px;
        }
        .isles-nav-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            height: 34px;
            padding: 0 10px;
            border-radius: var(--isles-radius-md);
            border: 1px solid transparent;
            cursor: pointer;
            color: var(--arc-text-secondary);
            background-color: transparent;
        }
        .isles-nav-item:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-nav-item-active,
        .isles-nav-item-active:hover {
            background-color: var(--isles-active-bg);
            border-color: transparent;
            color: var(--arc-foreground);
        }
        .isles-nav-group-active {
            color: var(--arc-foreground);
        }
        .isles-nav-left {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 9px;
            min-width: 0;
        }
        .isles-nav-label {
            font-size: var(--isles-text-md);
            font-weight: 500;
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-nav-label-active {
            font-size: var(--isles-text-md);
            font-weight: 600;
            color: var(--arc-foreground);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-nav-count {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
            flex-shrink: 0;
        }
        .isles-nav-chevron {
            display: flex;
            align-items: center;
            justify-content: center;
            color: var(--arc-text-muted);
            flex-shrink: 0;
        }
        .isles-nav-sublist {
            display: flex;
            flex-direction: column;
            gap: 2px;
            margin-left: 17px;
            padding-left: 10px;
            border-left: 1px solid var(--arc-border-subtle);
        }
        .isles-nav-subitem {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            height: 30px;
            padding: 0 10px;
            border-radius: var(--isles-radius-sm);
            border: 1px solid transparent;
            cursor: pointer;
            color: var(--arc-text-secondary);
            background-color: transparent;
        }
        .isles-nav-subitem:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-sidebar-tasks {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-height: 0;
            margin-top: 12px;
            padding-top: 10px;
            border-top: 1px solid var(--arc-border-subtle);
            gap: 4px;
        }
        .isles-sidebar-tasks-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            min-height: 28px;
            flex-shrink: 0;
        }
        .isles-sidebar-section-label {
            font-size: var(--isles-text-xs);
            font-weight: 500;
            color: var(--arc-text-muted);
            padding: 2px 10px 4px 10px;
            flex-shrink: 0;
        }
        .isles-sidebar-tasks-scroll {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-height: 0;
            overflow-y: auto;
            gap: 2px;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-sidebar-task-empty {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
            padding: 4px 10px;
        }
        .isles-sidebar-task-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 7px;
            width: 100%;
            min-width: 0;
            height: 30px;
            padding: 0 10px;
            border-radius: var(--isles-radius-sm);
            cursor: pointer;
            color: var(--arc-text-secondary);
        }
        .isles-sidebar-task-item:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-sidebar-task-item-active,
        .isles-sidebar-task-item-active:hover {
            background-color: var(--isles-active-bg);
            color: var(--arc-foreground);
        }
        .isles-sidebar-task-title {
            font-size: var(--isles-text-sm);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-run-tag {
            margin-left: auto;
            flex-shrink: 0;
            font-size: var(--isles-text-xs);
            color: var(--arc-text-secondary);
        }
        .isles-run-tag-approval {
            padding: 1px 7px;
            border-radius: var(--isles-radius-pill);
            border: 1px solid var(--isles-warn-border);
            background-color: var(--isles-warn-bg);
            color: var(--isles-warn-fg);
            font-weight: 600;
        }
        .isles-sidebar-task-more {
            flex-shrink: 0;
            padding: 5px 10px;
            border-radius: var(--isles-radius-sm);
            font-size: var(--isles-text-xs);
            font-weight: 500;
            color: var(--arc-text-secondary);
        }
        .isles-sidebar-task-more:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-sidebar-footer {
            display: flex;
            flex-direction: column;
            gap: 6px;
            padding-top: 10px;
            border-top: 1px solid var(--arc-border-subtle);
        }
        .isles-kernel-pill {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 6px 9px;
            border-radius: var(--isles-radius-md);
            border: 1px solid transparent;
            background-color: transparent;
            cursor: pointer;
        }
        .isles-kernel-pill:hover {
            background-color: var(--isles-hover-bg);
        }
        .isles-kernel-action {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
        }
        .isles-footer-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 6px;
            padding: 2px 6px 0 8px;
        }
        .isles-version-text {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
        }
        .isles-footer-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 4px;
        }
        .isles-lang-btn {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 4px;
            height: 26px;
            padding: 0 7px;
            border-radius: var(--isles-radius-sm);
            border: 1px solid transparent;
            background-color: transparent;
            color: var(--arc-text-muted);
            font-size: var(--isles-text-xs);
            font-weight: 500;
            cursor: pointer;
        }
        .isles-lang-btn:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-theme-icon-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 26px;
            height: 26px;
            border-radius: var(--isles-radius-sm);
            border: 1px solid transparent;
            background-color: transparent;
            color: var(--arc-text-muted);
            cursor: pointer;
        }
        .isles-theme-icon-btn:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }

        /* 悬停提示常放路径、网址和任务目标：放宽并允许任意处折行 */
        div[data-slot="arc-tooltip-content"].isles-tip-wrap {
            max-width: 420px;
            overflow-wrap: anywhere;
        }

        /* ── 右侧主列与无边框标题栏 ── */
        .isles-right-col {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            height: 100%;
            background-color: var(--arc-background);
        }
        .isles-titlebar {
            display: flex;
            flex-direction: row;
            align-items: stretch;
            justify-content: flex-end;
            height: 32px;
            min-height: 32px;
            width: 100%;
            background-color: transparent;
            flex-shrink: 0;
        }
        .isles-titlebar-drag {
            flex: 1;
            height: 100%;
        }
        .isles-win-controls {
            display: flex;
            flex-direction: row;
            align-items: stretch;
            height: 32px;
        }
        .isles-win-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 42px;
            height: 32px;
            color: var(--arc-text-muted);
            background-color: transparent;
            cursor: default;
        }
        .isles-win-btn:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-win-btn-close:hover {
            background-color: #e81123;
            color: #ffffff;
        }
        .isles-main {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            min-height: 0;
            padding: 8px 32px 24px 32px;
            gap: 18px;
            overflow-y: auto;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
            background-color: var(--arc-background);
        }
        .isles-main-agent,
        .isles-main-flush {
            padding: 0;
            gap: 0;
            overflow: hidden;
        }
        .isles-main-agent-alert {
            padding: 8px 24px 0 24px;
            flex-shrink: 0;
        }
        .isles-cleanup-banner {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 8px;
            flex-shrink: 0;
        }
        /* 无内边距的整页布局里要自己留边，否则按钮贴住窗口边缘 */
        .isles-main-agent .isles-cleanup-banner,
        .isles-main-flush .isles-cleanup-banner {
            padding: 8px 24px;
        }

        /* ── 通用页面头与按钮内容 ── */
        .isles-page {
            display: flex;
            flex-direction: column;
            flex: 1 0 auto;
            gap: 16px;
            max-width: 1120px;
            width: 100%;
        }
        .isles-split-page {
            display: flex;
            flex-direction: column;
            flex: 1;
            width: 100%;
            height: 100%;
            min-width: 0;
            min-height: 0;
            overflow: hidden;
        }
        .isles-split-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 16px;
            padding: 4px 28px 10px 28px;
            border-bottom: 1px solid var(--arc-border-subtle);
            flex-shrink: 0;
        }
        .isles-page-header {
            display: flex;
            flex-direction: row;
            align-items: flex-start;
            justify-content: space-between;
            gap: 16px;
            flex-shrink: 0;
        }
        .isles-header-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-shrink: 0;
            gap: 8px;
        }
        .isles-page-title-group {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            gap: 2px;
        }
        .isles-page-title {
            font-size: var(--isles-text-title);
            font-weight: 600;
            color: var(--arc-foreground);
        }
        .isles-page-subtitle {
            font-size: var(--isles-text-sm);
            color: var(--arc-text-muted);
        }
        .isles-btn-content {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
        }

        /* ── 工具栏与表格（Profiles / Proxies） ── */
        .isles-toolbar {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 10px;
            min-height: 36px;
        }
        .isles-toolbar-right {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
        }
        .isles-search-wrap {
            width: 300px;
            max-width: 320px;
        }
        .isles-search-wrap div[data-slot="arc-input"] {
            height: 32px;
            min-height: 32px;
            background-color: var(--arc-surface);
            border-radius: var(--isles-radius-md);
            overflow: hidden;
        }
        .isles-table-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            padding: 8px 12px;
            border-bottom: 1px solid var(--arc-border-subtle);
            color: var(--arc-text-muted);
            font-size: var(--isles-text-xs);
            font-weight: 500;
        }
        .isles-table-body {
            display: flex;
            flex-direction: column;
        }
        .isles-table-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            min-height: 50px;
            padding: 9px 12px;
            border-bottom: 1px solid var(--arc-border-subtle);
            background-color: transparent;
        }
        .isles-table-row:hover {
            background-color: var(--isles-hover-bg);
        }
        .isles-col-name {
            display: flex;
            flex-direction: column;
            gap: 2px;
            flex: 2.2;
            min-width: 0;
            padding-right: 16px;
        }
        .isles-col-proxy {
            display: flex;
            flex-direction: column;
            gap: 3px;
            flex: 1.7;
            min-width: 0;
            padding-right: 16px;
        }
        /* 只留出日期的宽度，时间折到第二行，把空间让给名称与代理两列 */
        .isles-col-time {
            width: 84px;
            min-width: 84px;
            padding-right: 8px;
            font-size: var(--isles-text-sm);
            color: var(--arc-text-muted);
        }
        .isles-col-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-end;
            gap: 6px;
            width: 204px;
            min-width: 204px;
            flex-shrink: 0;
        }
        .isles-col-actions-header {
            display: flex;
            justify-content: flex-end;
            width: 204px;
            min-width: 204px;
            flex-shrink: 0;
        }
        .isles-col-actions-compact {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-end;
            gap: 6px;
            width: 136px;
            min-width: 136px;
            flex-shrink: 0;
        }
        .isles-col-actions-compact-header {
            display: flex;
            justify-content: flex-end;
            width: 136px;
            min-width: 136px;
            flex-shrink: 0;
        }
        .isles-row-title-line {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 7px;
        }
        .isles-row-title {
            overflow-wrap: anywhere;
            font-size: var(--isles-text-md);
            font-weight: 600;
            color: var(--arc-foreground);
        }
        .isles-row-sub {
            font-size: var(--isles-text-sm);
            color: var(--arc-text-muted);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        /* 悬停提示的外层是弹性盒：允许它收缩，里面的文本才能正常省略 */
        .isles-col-proxy div[data-slot="arc-tooltip-trigger"],
        .isles-row-title-line div[data-slot="arc-tooltip-trigger"] {
            min-width: 0;
            max-width: 100%;
        }
        .isles-proxy-endpoint {
            min-width: 0;
            font-size: var(--isles-text-sm);
            color: var(--arc-text-secondary);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-inline-tag {
            align-self: flex-start;
            padding: 1px 6px;
            border-radius: var(--isles-radius-xs);
            border: 1px solid var(--arc-border-subtle);
            font-size: var(--isles-text-xs);
            background-color: var(--isles-hover-bg);
            color: var(--arc-text-secondary);
        }
        .isles-meta-muted {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
        }
        .isles-empty-box {
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 10px;
            padding: 76px 24px;
        }
        .isles-empty-icon {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 42px;
            height: 42px;
            border-radius: var(--isles-radius-lg);
            background-color: var(--arc-surface-muted);
            color: var(--arc-text-muted);
        }
        .isles-empty-title {
            font-size: var(--isles-text-lg);
            font-weight: 600;
            color: var(--arc-foreground);
        }
        .isles-empty-desc {
            font-size: var(--isles-text-sm);
            color: var(--arc-text-muted);
        }
        .isles-icon-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 28px;
            height: 28px;
            border-radius: var(--isles-radius-sm);
            color: var(--arc-text-muted);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-icon-btn:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-icon-danger {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 28px;
            height: 28px;
            border-radius: var(--isles-radius-sm);
            color: var(--arc-text-muted);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-icon-danger:hover {
            background-color: var(--isles-danger-bg);
            color: var(--isles-danger-fg);
        }

        /* ── 全局 AwA.Arc 表单控件统一覆盖（精准命中 data-slot="arc-input"） ── */
        /* 边框是输入控件唯一的边界提示，单独用对比度足够的颜色；焦点用内侧描边，不会被外层裁掉 */
        div[data-slot="arc-input"],
        textarea[data-slot="arc-textarea"],
        button[data-slot="arc-select-trigger"] {
            border: 1px solid var(--isles-control-border);
        }
        div[data-slot="arc-input"]:hover,
        textarea[data-slot="arc-textarea"]:hover,
        button[data-slot="arc-select-trigger"]:hover {
            border-color: var(--arc-text-secondary);
        }
        button[data-slot="arc-select-trigger"]:focus-visible {
            border-color: var(--arc-focus-ring);
        }
        div[data-slot="arc-input"]:focus-within,
        textarea[data-slot="arc-textarea"]:focus {
            border-color: var(--arc-focus-ring);
            box-shadow: inset 0 0 0 1px var(--arc-focus-ring);
        }
        .isles-form {
            box-sizing: border-box;
        }
        .isles-form div[data-slot="arc-input"],
        .isles-form button[data-slot="arc-select-trigger"] {
            box-sizing: border-box;
            width: 100%;
            min-width: 0;
            height: 34px;
            min-height: 34px;
            padding-left: 11px;
            padding-right: 11px;
            border-radius: var(--isles-radius-md);
            background-color: var(--arc-surface);
            overflow: hidden;
        }
        div[data-slot="arc-input"] input[data-slot="arc-input-control"] {
            min-width: 0;
            overflow: hidden;
            text-overflow: ellipsis;
        }
        div[data-slot="arc-select-content"] {
            border-radius: var(--isles-radius-lg);
            padding: 4px;
            border-color: var(--arc-border);
            background-color: var(--arc-surface-raised);
        }
        div[data-slot="arc-select-list"] span[data-slot="arc-list-highlight"] {
            /* 该滑块的位置由控件写成行内样式，只有 !important 能盖过 */
            display: none !important;
        }
        div[data-slot="arc-select-list"] button[data-slot="arc-select-item"] {
            border-radius: var(--isles-radius-sm);
            background-color: transparent;
        }
        div[data-slot="arc-select-list"] button[data-slot="arc-select-item"]:hover,
        div[data-slot="arc-select-list"] button[data-slot="arc-select-item"][data-highlighted="true"] {
            background-color: var(--isles-hover-bg);
        }
        .isles-field-label-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 8px;
        }
        .isles-link-btn {
            display: inline-flex;
            flex-direction: row;
            align-items: center;
            gap: 4px;
            min-height: 22px;
            padding: 2px 6px;
            border-radius: var(--isles-radius-sm);
            font-size: var(--isles-text-sm);
            font-weight: 500;
            color: var(--arc-text-secondary);
            cursor: pointer;
        }
        .isles-link-btn:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-form div[data-slot="arc-textarea-wrapper"] {
            box-sizing: border-box;
            width: 100%;
            min-width: 0;
        }
        .isles-form textarea[data-slot="arc-textarea"] {
            box-sizing: border-box;
            width: 100%;
            min-width: 0;
            padding: 10px 12px;
            border-radius: var(--isles-radius-md);
            background-color: var(--arc-surface);
            color: var(--arc-foreground);
            font-size: var(--isles-text-sm);
            line-height: 1.5;
        }
        .isles-model-id-input input[data-slot="arc-input-control"],
        .isles-operator-key-input input[data-slot="arc-input-control"] {
            font-family: var(--isles-font-mono);
        }
        .isles-batch-error-line {
            font-size: var(--isles-text-xs);
            color: var(--isles-danger-fg);
        }
        .isles-form-row {
            display: flex;
            flex-direction: row;
            align-items: flex-start;
            gap: 14px;
            width: 100%;
            min-width: 0;
        }
        .isles-form-col-wide {
            flex: 1.35;
            min-width: 0;
        }
        .isles-form-col {
            flex: 1;
            min-width: 0;
        }
        .isles-field {
            display: flex;
            flex-direction: column;
            gap: 6px;
            width: 100%;
            min-width: 0;
        }
        .isles-field-label {
            font-size: var(--isles-text-sm);
            font-weight: 500;
            color: var(--arc-text-secondary);
        }
        .isles-field-hint {
            font-size: var(--isles-text-xs);
            line-height: 1.5;
            color: var(--arc-text-muted);
            overflow-wrap: anywhere;
        }
        .isles-dialog-body-scroll {
            max-height: min(520px, calc(100vh - 200px));
            overflow-y: auto;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-fp-section-title {
            font-size: var(--isles-text-sm);
            font-weight: 600;
            color: var(--arc-foreground);
            padding-top: 10px;
            border-top: 1px solid var(--arc-border-subtle);
        }
        .isles-fp-preview {
            display: flex;
            flex-direction: column;
            gap: 4px;
            padding: 10px 12px;
            border-radius: var(--isles-radius-md);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
        }
        .isles-fp-seed-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
            padding-top: 4px;
        }

        /* ── 克制化轻量表面与分区（取消笨重三段式后台卡片） ── */
        .isles-panel-title-wrap {
            display: flex;
            flex-direction: column;
            gap: 2px;
            min-width: 0;
        }
        .isles-panel-title {
            font-size: var(--isles-text-lg);
            font-weight: 600;
            color: var(--arc-foreground);
        }
        .isles-panel-desc {
            font-size: var(--isles-text-sm);
            color: var(--arc-text-muted);
        }
        .isles-flat-section {
            display: flex;
            flex-direction: column;
            gap: 12px;
        }
        .isles-flat-section-sep {
            padding-top: 20px;
            border-top: 1px solid var(--arc-border-subtle);
        }
        .isles-section-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
        }
        .isles-section-action-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 14px;
            padding-top: 12px;
        }
        .isles-section-action-bar .isles-field-hint {
            flex: 1;
            min-width: 0;
        }

        /* ── 分段切换器 ── */
        .isles-segmented {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 3px;
            height: 34px;
            padding: 3px;
            border-radius: var(--isles-radius-md);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
            box-sizing: border-box;
        }
        .isles-seg-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: center;
            gap: 6px;
            flex: 1;
            height: 26px;
            padding: 0 10px;
            border-radius: var(--isles-radius-sm);
            border: 1px solid transparent;
            font-size: var(--isles-text-sm);
            font-weight: 500;
            white-space: nowrap;
            color: var(--arc-text-secondary);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-seg-item:hover {
            color: var(--arc-foreground);
        }
        .isles-seg-item-active,
        .isles-seg-item-active:hover {
            background-color: var(--arc-surface-raised);
            border-color: var(--arc-border-subtle);
            color: var(--arc-foreground);
            font-weight: 600;
        }
        .isles-kv-row {
            display: flex;
            flex-direction: row;
            align-items: baseline;
            gap: 14px;
            font-size: var(--isles-text-sm);
            padding: 4px 0;
        }
        .isles-kv-key {
            width: 140px;
            min-width: 140px;
            color: var(--arc-text-muted);
        }
        .isles-kv-val {
            flex: 1;
            min-width: 0;
            overflow-wrap: anywhere;
            color: var(--arc-text-secondary);
        }
        .isles-prewrap {
            white-space: pre-wrap;
            overflow-wrap: anywhere;
        }
        .isles-mono {
            font-family: var(--isles-font-mono);
        }
        .isles-kv-val-break {
            word-break: break-all;
            overflow-wrap: anywhere;
        }

        /* ── 模态对话框 ── */
        div[data-slot="arc-dialog-content"].isles-dialog-card {
            width: 500px;
            max-width: calc(100% - 32px);
            padding: 0;
            gap: 0;
            border-radius: var(--isles-radius-lg);
            border: 1px solid var(--arc-border);
            background-color: var(--arc-surface);
            overflow: hidden;
        }
        .isles-dialog-head {
            display: flex;
            flex-direction: row;
            align-items: flex-start;
            justify-content: space-between;
            gap: 12px;
            width: 100%;
            padding: 18px 22px 14px 22px;
            border-bottom: 1px solid var(--arc-border-subtle);
            box-sizing: border-box;
        }
        .isles-dialog-head-text {
            display: flex;
            flex-direction: column;
            gap: 3px;
            min-width: 0;
        }
        .isles-dialog-close-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 28px;
            height: 28px;
            min-width: 28px;
            border-radius: var(--isles-radius-sm);
            color: var(--arc-text-muted);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-dialog-close-btn:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-dialog-body {
            display: flex;
            flex-direction: column;
            gap: 15px;
            width: 100%;
            min-width: 0;
            padding: 18px 22px;
            box-sizing: border-box;
        }
        /* 审批内容可能很长：正文自己滚动，批准与拒绝按钮始终可见 */
        .isles-approval-body {
            max-height: calc(100vh - 260px);
            overflow-y: auto;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-dialog-foot {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-end;
            gap: 8px;
            width: 100%;
            padding: 12px 22px;
            border-top: 1px solid var(--arc-border-subtle);
            background-color: transparent;
            box-sizing: border-box;
        }
        .isles-dialog-error {
            padding: 9px 12px;
            border-radius: var(--isles-radius-md);
            font-size: var(--isles-text-sm);
            overflow-wrap: anywhere;
            border: 1px solid var(--isles-danger-border);
            background-color: var(--isles-danger-bg);
            color: var(--isles-danger-fg);
        }
        .isles-proxy-preview {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 10px;
            padding: 9px 12px;
            border-radius: var(--isles-radius-md);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
            font-size: var(--isles-text-sm);
        }
        .isles-proxy-formats {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 6px;
        }
        .isles-format-chip {
            padding: 2px 7px;
            border-radius: var(--isles-radius-xs);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
            color: var(--arc-text-secondary);
            font-size: var(--isles-text-xs);
        }
        .isles-health-ok {
            padding: 1px 7px;
            border-radius: var(--isles-radius-pill);
            font-size: var(--isles-text-xs);
            font-weight: 500;
            color: var(--isles-ok-fg);
            background-color: var(--isles-ok-bg);
            border: 1px solid var(--isles-ok-border);
        }
        .isles-col-proxy .isles-health-ok {
            align-self: flex-start;
        }
        .isles-health-fail {
            padding: 1px 7px;
            border-radius: var(--isles-radius-pill);
            font-size: var(--isles-text-xs);
            font-weight: 500;
            color: var(--isles-danger-fg);
            background-color: var(--isles-danger-bg);
            border: 1px solid var(--isles-danger-border);
        }
        .isles-col-check {
            width: 28px;
            min-width: 28px;
            display: flex;
            align-items: center;
            justify-content: center;
        }
        .isles-checkbox {
            width: 15px;
            height: 15px;
            min-width: 15px;
            border-radius: var(--isles-radius-xs);
            border: 1px solid var(--isles-control-border);
            background-color: transparent;
            display: flex;
            align-items: center;
            justify-content: center;
            cursor: pointer;
            box-sizing: border-box;
        }
        .isles-checkbox-checked {
            background-color: var(--arc-primary);
            border-color: var(--arc-primary);
            color: var(--arc-primary-foreground);
        }
        .isles-checkbox-mark {
            font-size: var(--isles-text-xs);
            font-weight: 700;
            color: var(--arc-primary-foreground);
            line-height: 1;
        }
        .isles-bulk-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 8px;
            padding: 9px 12px;
            border-radius: var(--isles-radius-lg);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
        }
        .isles-bulk-count {
            font-size: var(--isles-text-sm);
            font-weight: 600;
            color: var(--arc-foreground);
            margin-right: 4px;
        }
        .isles-bulk-proxy-select {
            width: 176px;
            min-width: 152px;
        }
        .isles-bulk-group-input {
            width: 128px;
            min-width: 108px;
        }
        .isles-sync-followers-list {
            display: flex;
            flex-direction: column;
            gap: 6px;
            max-height: 180px;
            overflow-y: auto;
        }
        .isles-sync-follower-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            padding: 8px 10px;
            border-radius: var(--isles-radius-md);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface);
            cursor: pointer;
        }
        .isles-sync-follower-checked {
            border-color: var(--arc-border-strong);
            background-color: var(--isles-active-bg);
        }
        .isles-group-chips {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 6px;
        }
        .isles-group-chip {
            display: inline-flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            padding: 4px 10px;
            border-radius: var(--isles-radius-pill);
            border: 1px solid var(--arc-border-subtle);
            background-color: transparent;
            color: var(--arc-text-secondary);
            font-size: var(--isles-text-sm);
            cursor: pointer;
        }
        .isles-group-chip:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-group-chip-active {
            border-color: transparent;
            background-color: var(--arc-primary);
            color: var(--arc-primary-foreground);
        }
        .isles-group-chip-count {
            font-size: var(--isles-text-xs);
        }

        /* ── 自动化紧凑统计条与扁平列表行 ── */
        .isles-stat-strip {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-shrink: 0;
            border-radius: var(--isles-radius-lg);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
            padding: 10px 18px;
            gap: 20px;
        }
        .isles-stat-item {
            display: flex;
            flex-direction: row;
            align-items: baseline;
            gap: 8px;
        }
        .isles-stat-sep {
            width: 1px;
            height: 16px;
            background-color: var(--arc-border-subtle);
        }
        .isles-stat-label {
            font-size: var(--isles-text-sm);
            color: var(--arc-text-muted);
        }
        .isles-stat-value {
            font-size: var(--isles-text-lg);
            font-weight: 600;
            color: var(--arc-foreground);
        }
        .isles-list-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 14px;
            min-height: 48px;
            padding: 10px 10px;
            border-bottom: 1px solid var(--arc-border-subtle);
            background-color: transparent;
        }
        .isles-list-row:hover {
            background-color: var(--isles-hover-bg);
        }
        .isles-auto-meta {
            display: flex;
            flex-direction: column;
            gap: 3px;
            min-width: 0;
            flex: 1 1 auto;
        }
        .isles-auto-error {
            font-size: var(--isles-text-xs);
            color: var(--isles-danger-fg);
        }
        .isles-auto-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            flex-shrink: 0;
        }
        .isles-list-empty {
            padding: 20px 6px;
            font-size: var(--isles-text-sm);
            color: var(--arc-text-muted);
        }

        /* ── 新增任务 / AI Agent 沉浸式居中画布（对标 #图3） ── */
        .isles-agent-stage-center {
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            flex: 1;
            width: 100%;
            min-width: 0;
            min-height: 0;
            padding: 24px 36px 68px 36px;
            background-color: var(--arc-background);
        }
        .isles-agent-welcome-wrap {
            display: flex;
            flex-direction: column;
            align-items: center;
            gap: 28px;
            width: 100%;
            max-width: 760px;
        }
        .isles-agent-greeting-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 24px;
            width: 100%;
            padding: 0 4px;
        }
        .isles-agent-avatar-card {
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 7px;
            width: 114px;
            min-width: 114px;
            height: 116px;
            padding: 0 8px;
            border-radius: var(--isles-radius-xl);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--isles-avatar-bg);
            box-sizing: border-box;
            flex-shrink: 0;
        }
        .isles-agent-avatar-logo {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 48px;
            height: 48px;
            border-radius: var(--isles-radius-lg);
            background-color: var(--isles-avatar-tile);
        }
        .isles-agent-avatar-name {
            font-size: var(--isles-text-sm);
            font-weight: 600;
            color: var(--arc-foreground);
        }
        .isles-agent-avatar-status {
            display: flex;
            align-items: center;
            justify-content: center;
        }
        .isles-agent-greeting-text {
            display: flex;
            flex-direction: column;
            gap: 8px;
            flex: 1;
            min-width: 0;
        }
        .isles-agent-greeting-title {
            font-size: var(--isles-text-hero);
            font-weight: 600;
            color: var(--arc-foreground);
        }
        .isles-agent-greeting-sub {
            font-size: var(--isles-text-md);
            line-height: 1.65;
            color: var(--arc-text-muted);
        }
        .isles-agent-stage {
            display: flex;
            flex-direction: column;
            flex: 1;
            width: 100%;
            min-width: 0;
            min-height: 0;
            background-color: var(--arc-background);
        }
        .isles-agent-run-topbar {
            display: flex;
            flex-direction: row;
            justify-content: center;
            padding: 10px 24px;
            border-bottom: 1px solid var(--arc-border-subtle);
            flex-shrink: 0;
        }
        .isles-agent-run-topbar-inner {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            width: 100%;
            max-width: 760px;
        }
        .isles-agent-canvas {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-height: 0;
            overflow-y: auto;
            padding: 20px 24px;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-agent-stream {
            display: flex;
            flex-direction: column;
            gap: 8px;
            width: 100%;
            max-width: 760px;
            align-self: center;
        }
        .isles-agent-goal-bubble {
            display: flex;
            flex-direction: column;
            gap: 4px;
            padding: 12px 16px;
            border-radius: var(--isles-radius-lg);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface);
        }
        .isles-agent-composer-dock {
            display: flex;
            flex-direction: column;
            align-items: center;
            padding: 10px 24px 20px 24px;
            flex-shrink: 0;
        }

        /* 一体化无框圆角指令框（零套娃，外层唯一边界） */
        .isles-agent-composer {
            display: flex;
            flex-direction: column;
            width: 100%;
            max-width: 760px;
            border-radius: var(--isles-radius-xl);
            border: 1px solid var(--isles-control-border);
            background-color: var(--arc-surface);
            overflow: hidden;
        }
        .isles-agent-composer:focus-within {
            border-color: var(--arc-focus-ring);
            box-shadow: inset 0 0 0 1px var(--arc-focus-ring);
        }
        .isles-agent-prompt-field {
            padding: 16px 20px 14px 20px;
        }
        /* 边界与焦点由外层 .isles-agent-composer 表示，输入区自身不再画框 */
        .isles-agent-prompt-field textarea[data-slot="arc-textarea"] {
            width: 100%;
            field-sizing: content;
            max-height: 168px;
            padding: 0;
            border: 0 solid transparent;
            background-color: transparent;
            box-shadow: none;
            overflow-y: auto;
            font-size: var(--isles-text-lg);
            line-height: 1.5;
        }
        .isles-agent-composer-domains {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            padding: 4px 20px 6px 20px;
            border-top: 1px solid var(--arc-border-subtle);
        }
        .isles-agent-domains-tag {
            font-size: var(--isles-text-xs);
            font-weight: 500;
            color: var(--arc-text-muted);
            white-space: nowrap;
            flex-shrink: 0;
        }
        .isles-agent-domains-input {
            flex: 1;
            min-width: 0;
        }
        .isles-agent-domains-input div[data-slot="arc-input"] {
            height: 28px;
            min-height: 28px;
            padding-left: 8px;
            padding-right: 8px;
            border-color: transparent;
            background-color: transparent;
        }
        .isles-agent-domains-input div[data-slot="arc-input"]:focus-within {
            border-color: var(--arc-focus-ring);
        }
        .isles-agent-composer-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 8px;
            min-height: 44px;
            padding: 4px 12px 10px 14px;
            background-color: transparent;
        }
        .isles-agent-pills-left {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 2px;
            min-width: 0;
        }
        .isles-agent-mode-pill {
            display: inline-flex;
            flex-direction: row;
            align-items: center;
            gap: 5px;
            height: 28px;
            padding: 0 9px;
            border-radius: var(--isles-radius-sm);
            border: 1px solid transparent;
            background-color: transparent;
            font-size: var(--isles-text-sm);
            font-weight: 500;
            cursor: pointer;
            white-space: nowrap;
        }
        .isles-agent-mode-pill-safe {
            color: var(--isles-warn-fg);
        }
        .isles-agent-mode-pill-safe:hover {
            background-color: var(--isles-warn-bg);
        }
        .isles-agent-mode-pill-public {
            color: var(--isles-ok-fg);
        }
        .isles-agent-mode-pill-public:hover {
            background-color: var(--isles-ok-bg);
        }
        .isles-agent-inline-select {
            width: 112px;
            min-width: 92px;
        }
        .isles-agent-inline-select-sm {
            width: 88px;
            min-width: 76px;
        }
        .isles-agent-inline-select-model {
            width: 156px;
            min-width: 124px;
        }
        .isles-agent-composer button[data-slot="arc-select-trigger"] {
            height: 28px;
            min-height: 28px;
            padding-left: 8px;
            padding-right: 8px;
            border-radius: var(--isles-radius-sm);
            border: 1px solid transparent;
            background-color: transparent;
            color: var(--arc-text-secondary);
            font-size: var(--isles-text-sm);
        }
        .isles-agent-composer button[data-slot="arc-select-trigger"]:hover,
        .isles-agent-composer button[data-slot="arc-select-trigger"][data-state="open"] {
            background-color: var(--isles-hover-bg);
            border-color: transparent;
            color: var(--arc-foreground);
        }
        .isles-agent-pill-toggle {
            display: inline-flex;
            flex-direction: row;
            align-items: center;
            gap: 5px;
            height: 28px;
            padding: 0 9px;
            border-radius: var(--isles-radius-sm);
            border: 1px solid transparent;
            background-color: transparent;
            color: var(--arc-text-secondary);
            font-size: var(--isles-text-sm);
            font-weight: 500;
            cursor: pointer;
            white-space: nowrap;
        }
        .isles-agent-pill-toggle:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-agent-pill-toggle-active,
        .isles-agent-pill-toggle-active:hover {
            background-color: var(--isles-active-bg);
            color: var(--arc-foreground);
            font-weight: 600;
        }
        .isles-agent-model-wrap {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 2px;
            color: var(--arc-text-secondary);
        }
        .isles-agent-actions-right {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            flex-shrink: 0;
        }
        button[data-slot="arc-button"].isles-agent-send-circle {
            width: 32px;
            height: 32px;
            min-width: 32px;
            min-height: 32px;
            padding: 0;
            border-radius: var(--isles-radius-pill);
            border: 1px solid transparent;
            display: flex;
            align-items: center;
            justify-content: center;
        }
        button[data-slot="arc-button"].isles-agent-send-ready {
            background-color: var(--isles-send-ready-bg);
            color: var(--isles-send-ready-fg);
        }
        button[data-slot="arc-button"].isles-agent-send-idle {
            background-color: var(--isles-send-idle-bg);
            color: var(--isles-send-idle-fg);
        }

        /* ── 供应商配置 / 模型配置共用的全高双栏布局 ── */
        .isles-models-layout {
            display: flex;
            flex-direction: row;
            flex: 1;
            width: 100%;
            min-width: 0;
            min-height: 0;
            overflow: hidden;
        }
        .isles-operators-rail {
            display: flex;
            flex-direction: column;
            width: 220px;
            min-width: 196px;
            flex-shrink: 0;
            min-height: 0;
            border-right: 1px solid var(--arc-border-subtle);
            background-color: transparent;
        }
        .isles-rail-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 12px 14px 8px 16px;
            flex-shrink: 0;
        }
        .isles-rail-title {
            font-size: var(--isles-text-xs);
            font-weight: 600;
            color: var(--arc-text-muted);
        }
        .isles-rail-group {
            padding: 10px 10px 4px 10px;
        }
        .isles-operators-list {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-height: 0;
            overflow-y: auto;
            gap: 2px;
            padding: 4px 8px 14px 8px;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-operator-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 8px;
            min-height: 38px;
            padding: 6px 10px;
            border-radius: var(--isles-radius-md);
            border: 1px solid transparent;
            cursor: pointer;
            color: var(--arc-text-secondary);
        }
        .isles-operator-item:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-operator-item-active,
        .isles-operator-item-active:hover {
            background-color: var(--isles-active-bg);
            color: var(--arc-foreground);
        }
        .isles-operator-main {
            display: flex;
            flex-direction: column;
            gap: 1px;
            min-width: 0;
        }
        .isles-operator-name {
            font-size: var(--isles-text-sm);
            font-weight: 600;
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-operator-cat {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
        }
        .isles-models-inspector {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            min-height: 0;
            overflow: hidden;
        }
        .isles-models-scroll {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-height: 0;
            overflow-y: auto;
            padding: 14px 28px 20px 28px;
            gap: 14px;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-models-scroll .isles-flat-section {
            gap: 9px;
        }
        .isles-models-scroll .isles-flat-section-sep {
            padding-top: 13px;
        }
        .isles-sticky-footer {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 14px;
            padding: 10px 28px;
            border-top: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-background);
            flex-shrink: 0;
        }
        .isles-sticky-footer .isles-field-hint {
            flex: 1;
            min-width: 0;
        }
        .isles-model-grid {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            gap: 8px;
        }
        .isles-model-chip {
            display: flex;
            flex-direction: column;
            gap: 2px;
            padding: 7px 11px;
            border-radius: var(--isles-radius-md);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
            cursor: pointer;
            flex: 1 1 190px;
            min-width: 0;
        }
        .isles-model-chip:hover {
            border-color: var(--arc-border-strong);
            background-color: var(--arc-surface);
        }
        .isles-model-chip-active,
        .isles-model-chip-active:hover {
            border-color: var(--arc-border-strong);
            background-color: var(--arc-surface-raised);
        }
        .isles-model-chip-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 6px;
        }
        .isles-model-chip-name {
            font-size: var(--isles-text-sm);
            font-weight: 600;
            color: var(--arc-foreground);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-model-chip-meta {
            font-size: var(--isles-text-xs);
            color: var(--arc-text-muted);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }

        /* ── 技能配置双栏（左编辑 356px + 右技能库自适应） ── */
        .isles-skills-layout {
            display: flex;
            flex-direction: row;
            flex: 1;
            width: 100%;
            min-width: 0;
            min-height: 0;
            overflow: hidden;
        }
        .isles-skills-editor {
            display: flex;
            flex-direction: column;
            justify-content: space-between;
            width: 356px;
            min-width: 300px;
            flex-shrink: 0;
            min-height: 0;
            border-right: 1px solid var(--arc-border-subtle);
            background-color: transparent;
        }
        .isles-skills-editor-body {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-height: 0;
            overflow-y: auto;
            padding: 20px 24px;
            gap: 14px;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-skills-editor-foot {
            display: flex;
            flex-direction: column;
            gap: 10px;
            padding: 12px 24px 16px 24px;
            border-top: 1px solid var(--arc-border-subtle);
            flex-shrink: 0;
        }
        .isles-skills-editor-foot .isles-header-actions {
            justify-content: flex-end;
        }
        .isles-skills-library {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            min-height: 0;
            overflow-y: auto;
            padding: 20px 28px;
            gap: 12px;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }

        /* ── 插件配置集成列表 ── */
        .isles-security-strip {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            padding: 10px 14px;
            border-radius: var(--isles-radius-lg);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
            color: var(--arc-text-secondary);
            font-size: var(--isles-text-sm);
        }
        .isles-integration-list {
            display: flex;
            flex-direction: column;
            border-top: 1px solid var(--arc-border-subtle);
        }
        .isles-integration-item {
            display: flex;
            flex-direction: column;
            border-bottom: 1px solid var(--arc-border-subtle);
        }
        .isles-integration-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 16px;
            padding: 16px 8px;
        }
        .isles-integration-row:hover {
            background-color: var(--isles-hover-bg);
        }
        .isles-integration-left {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 14px;
            flex: 1;
            min-width: 0;
        }
        .isles-integration-icon {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 38px;
            height: 38px;
            min-width: 38px;
            border-radius: var(--isles-radius-lg);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface);
            color: var(--arc-foreground);
        }
        .isles-integration-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            flex-shrink: 0;
        }
        .isles-integration-details {
            display: flex;
            flex-direction: column;
            gap: 6px;
            padding: 4px 12px 16px 60px;
        }
        .isles-switch-pill {
            display: inline-flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            height: 28px;
            padding: 0 11px;
            border-radius: var(--isles-radius-pill);
            border: 1px solid var(--arc-border);
            background-color: var(--arc-surface);
            color: var(--arc-text-secondary);
            font-size: var(--isles-text-sm);
            font-weight: 500;
            cursor: pointer;
        }
        .isles-switch-pill:hover {
            border-color: var(--arc-border-strong);
            color: var(--arc-foreground);
        }
        .isles-switch-pill-on {
            border-color: var(--isles-ok-border);
            background-color: var(--isles-ok-bg);
            color: var(--isles-ok-fg);
        }
        .isles-code-box {
            padding: 10px 12px;
            border-radius: var(--isles-radius-md);
            border: 1px solid var(--arc-border-subtle);
            background-color: var(--arc-surface-muted);
            overflow-x: auto;
        }
        .isles-code-text {
            font-family: var(--isles-font-mono);
            overflow-wrap: anywhere;
            font-size: var(--isles-text-xs);
            color: var(--arc-text-secondary);
        }

        /* ── 设置页双栏索引 ── */
        .isles-settings-layout {
            display: flex;
            flex-direction: row;
            flex: 1;
            width: 100%;
            min-width: 0;
            min-height: 0;
            overflow: hidden;
        }
        .isles-settings-nav {
            display: flex;
            flex-direction: column;
            gap: 2px;
            width: 196px;
            min-width: 180px;
            flex-shrink: 0;
            padding: 16px 10px;
            border-right: 1px solid var(--arc-border-subtle);
        }
        .isles-settings-nav-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 9px;
            height: 34px;
            padding: 0 10px;
            border-radius: var(--isles-radius-md);
            cursor: pointer;
            font-size: var(--isles-text-md);
            font-weight: 500;
            color: var(--arc-text-secondary);
            background-color: transparent;
        }
        .isles-settings-nav-item:hover {
            background-color: var(--isles-hover-bg);
            color: var(--arc-foreground);
        }
        .isles-settings-nav-item-active,
        .isles-settings-nav-item-active:hover {
            background-color: var(--isles-active-bg);
            color: var(--arc-foreground);
            font-weight: 600;
        }
        .isles-settings-content {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            min-height: 0;
            overflow-y: auto;
            padding: 22px 34px 32px 34px;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border) transparent;
        }
        .isles-settings-pane {
            display: flex;
            flex-direction: column;
            gap: 18px;
            max-width: 680px;
            width: 100%;
        }
        .isles-ai-link-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
            padding: 12px 10px;
            border-bottom: 1px solid var(--arc-border-subtle);
            cursor: pointer;
        }
        .isles-ai-link-row:hover {
            background-color: var(--isles-hover-bg);
        }
        .isles-agent-item-title {
            font-size: var(--isles-text-sm);
            font-weight: 600;
            color: var(--arc-foreground);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        """;
}

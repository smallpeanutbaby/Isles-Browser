namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 集中存放桌面端主壳子布局、无边框标题栏、表格工作区、卡片与模态对话框的全局 CSS 样式表。
/// </summary>
internal static class ShellStyles
{
    /// <summary>
    /// 桌面端主壳子全局布局样式文本。
    /// </summary>
    public const string Css = """
        .isles-shell {
            display: flex;
            flex-direction: row;
            width: 100%;
            height: 100%;
            background-color: var(--arc-background, #ffffff);
            color: var(--arc-foreground, #111113);
        }
        .isles-sidebar {
            display: flex;
            flex-direction: column;
            justify-content: space-between;
            width: 224px;
            min-width: 224px;
            padding: 18px 12px 14px 12px;
            border-right: 1px solid var(--arc-border-subtle, #ebebee);
            background-color: var(--arc-surface-muted, #f7f7f8);
        }
        .isles-sidebar-top {
            display: flex;
            flex-direction: column;
            gap: 18px;
        }
        .isles-brand {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            padding: 4px 8px;
        }
        .isles-brand-text {
            display: flex;
            flex-direction: column;
            gap: 1px;
            min-width: 0;
        }
        .isles-brand-title {
            font-size: 15px;
            font-weight: 700;
            color: var(--arc-foreground, #111113);
        }
        .isles-brand-sub {
            font-size: 11px;
            color: var(--arc-text-muted, #71717a);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-nav {
            display: flex;
            flex-direction: column;
            gap: 3px;
        }
        .isles-nav-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            height: 36px;
            padding: 0 10px;
            border-radius: 8px;
            border: 1px solid transparent;
            cursor: pointer;
            color: var(--arc-text-secondary, #52525b);
            background-color: transparent;
        }
        .isles-nav-item:hover {
            background-color: var(--arc-control-track, #ececef);
            color: var(--arc-foreground, #111113);
        }
        .isles-nav-item-active,
        .isles-nav-item-active:hover {
            background-color: var(--arc-surface-raised, #ffffff);
            border-color: var(--arc-border-subtle, #e4e4e7);
            color: var(--arc-foreground, #111113);
        }
        .isles-nav-left {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 9px;
        }
        .isles-nav-label {
            font-size: 13px;
            font-weight: 500;
        }
        .isles-nav-label-active {
            font-size: 13px;
            font-weight: 600;
        }
        .isles-nav-count {
            font-size: 11px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-sidebar-footer {
            display: flex;
            flex-direction: column;
            gap: 10px;
            padding-top: 12px;
            border-top: 1px solid var(--arc-border-subtle, #e4e4e7);
        }
        .isles-kernel-pill {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            padding: 7px 10px;
            border-radius: 8px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface, #ffffff);
            cursor: pointer;
        }
        .isles-kernel-pill:hover {
            border-color: var(--arc-border, #d4d4d8);
        }
        .isles-kernel-action {
            font-size: 11px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-footer-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 6px;
            padding: 0 2px;
        }
        .isles-version-text {
            font-size: 11px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-footer-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
        }
        .isles-lang-btn {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 5px;
            height: 28px;
            padding: 0 8px;
            border-radius: 7px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface, #ffffff);
            color: var(--arc-text-secondary, #52525b);
            font-size: 11px;
            font-weight: 500;
            cursor: pointer;
        }
        .isles-lang-btn:hover {
            border-color: var(--arc-border, #d4d4d8);
            color: var(--arc-foreground, #111113);
        }
        .isles-theme-icon-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 28px;
            height: 28px;
            border-radius: 7px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface, #ffffff);
            color: var(--arc-text-secondary, #52525b);
            cursor: pointer;
        }
        .isles-theme-icon-btn:hover {
            border-color: var(--arc-border, #d4d4d8);
            color: var(--arc-foreground, #111113);
        }
        .isles-right-col {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            height: 100%;
            background-color: var(--arc-background, #ffffff);
        }
        .isles-titlebar {
            display: flex;
            flex-direction: row;
            align-items: stretch;
            justify-content: flex-end;
            height: 36px;
            min-height: 36px;
            width: 100%;
            background-color: transparent;
        }
        .isles-titlebar-drag {
            flex: 1;
            height: 100%;
        }
        .isles-win-controls {
            display: flex;
            flex-direction: row;
            align-items: stretch;
            height: 36px;
        }
        .isles-win-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 44px;
            height: 36px;
            color: var(--arc-text-secondary, #52525b);
            background-color: transparent;
            cursor: default;
        }
        .isles-win-btn:hover {
            background-color: var(--arc-surface-muted, #f4f4f5);
            color: var(--arc-foreground, #111113);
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
            scrollbar-color: var(--arc-border, #d4d4d8) transparent;
            background-color: var(--arc-background, #ffffff);
        }
        .isles-page {
            display: flex;
            flex-direction: column;
            flex: 1;
            gap: 16px;
            min-height: 0;
        }
        .isles-page-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 16px;
        }
        .isles-header-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
        }
        .isles-page-title-group {
            display: flex;
            flex-direction: column;
            gap: 3px;
        }
        .isles-page-title {
            font-size: 21px;
            font-weight: 700;
            color: var(--arc-foreground, #111113);
        }
        .isles-page-subtitle {
            font-size: 12px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-btn-content {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
        }
        .isles-toolbar {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
        }
        .isles-search-wrap {
            width: 310px;
            max-width: 310px;
        }
        .isles-search-wrap div[data-slot="arc-field-frame"] {
            height: 32px;
            min-height: 32px;
            border: 1px solid var(--arc-border, #e4e4e7);
            background-color: var(--arc-surface, #ffffff);
            border-radius: 8px;
        }
        .isles-table-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            padding: 8px 12px;
            border-bottom: 1px solid var(--arc-border-subtle, #e4e4e7);
            color: var(--arc-text-muted, #71717a);
            font-size: 12px;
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
            padding: 13px 12px;
            border-bottom: 1px solid var(--arc-border-subtle, #f0f0f2);
            background-color: transparent;
        }
        .isles-table-row:hover {
            background-color: var(--arc-surface-muted, #fafafa);
        }
        .isles-col-name {
            display: flex;
            flex-direction: column;
            gap: 3px;
            flex: 2.1;
            min-width: 0;
            padding-right: 16px;
        }
        .isles-col-proxy {
            display: flex;
            flex-direction: column;
            gap: 4px;
            flex: 1.8;
            min-width: 0;
            padding-right: 22px;
        }
        .isles-col-time {
            width: 148px;
            min-width: 148px;
            font-size: 12px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-col-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-end;
            gap: 8px;
            width: 216px;
            min-width: 216px;
            flex-shrink: 0;
        }
        .isles-col-actions-header {
            display: flex;
            justify-content: flex-end;
            width: 216px;
            min-width: 216px;
            flex-shrink: 0;
        }
        .isles-row-title-line {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 8px;
        }
        .isles-row-title {
            font-size: 14px;
            font-weight: 600;
            color: var(--arc-foreground, #111113);
        }
        .isles-row-sub {
            font-size: 12px;
            color: var(--arc-text-muted, #71717a);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-proxy-endpoint {
            font-size: 13px;
            color: var(--arc-foreground, #18181b);
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
        }
        .isles-inline-tag {
            align-self: flex-start;
            padding: 1px 7px;
            border-radius: 5px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            font-size: 11px;
            background-color: var(--arc-surface-muted, #f4f4f5);
            color: var(--arc-text-secondary, #52525b);
        }
        .isles-empty-box {
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 10px;
            padding: 72px 24px;
        }
        .isles-empty-icon {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 44px;
            height: 44px;
            border-radius: 10px;
            background-color: var(--arc-surface-muted, #f4f4f5);
            color: var(--arc-text-muted, #71717a);
        }
        .isles-empty-title {
            font-size: 15px;
            font-weight: 600;
            color: var(--arc-foreground, #111113);
        }
        .isles-empty-desc {
            font-size: 13px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-icon-btn {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 30px;
            height: 30px;
            border-radius: 7px;
            color: var(--arc-text-muted, #71717a);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-icon-btn:hover {
            background-color: var(--arc-surface-muted, #f4f4f5);
            color: var(--arc-foreground, #111113);
        }
        .isles-icon-danger {
            display: flex;
            align-items: center;
            justify-content: center;
            width: 30px;
            height: 30px;
            border-radius: 7px;
            color: var(--arc-text-muted, #71717a);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-icon-danger:hover {
            background-color: var(--arc-danger-subtle, #fee2e2);
            color: var(--arc-danger, #dc2626);
        }
        .isles-form {
            box-sizing: border-box;
        }
        .isles-form div[data-slot="arc-field-frame"],
        .isles-form button[data-slot="arc-select-trigger"] {
            box-sizing: border-box;
            width: 100%;
            min-width: 0;
            height: 36px;
            min-height: 36px;
            padding-left: 12px;
            padding-right: 12px;
            border-radius: 8px;
            border: 1px solid var(--arc-border, #d4d4d8);
            background-color: var(--arc-surface, #ffffff);
        }
        .isles-form div[data-slot="arc-field-frame"]:hover,
        .isles-form button[data-slot="arc-select-trigger"]:hover {
            border-color: var(--arc-border-strong, #a1a1aa);
        }
        .isles-form div[data-slot="arc-field-frame"]:focus-within,
        .isles-form button[data-slot="arc-select-trigger"]:focus-visible {
            border-color: var(--arc-foreground, #18181b);
        }
        div[data-slot="arc-select-content"] {
            border-radius: 12px !important;
            padding: 4px !important;
        }
        div[data-slot="arc-select-list"] span[data-slot="arc-list-highlight"] {
            display: none !important;
            opacity: 0 !important;
        }
        div[data-slot="arc-select-list"] button[data-slot="arc-select-item"] {
            border-radius: 8px !important;
            background-color: transparent;
        }
        div[data-slot="arc-select-list"] button[data-slot="arc-select-item"]:hover,
        div[data-slot="arc-select-list"] button[data-slot="arc-select-item"][data-highlighted="true"] {
            background-color: var(--arc-surface-muted, #f4f4f5);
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
            border-radius: 5px;
            font-size: 12px;
            font-weight: 500;
            color: var(--arc-text-secondary, #52525b);
            cursor: pointer;
        }
        .isles-link-btn:hover {
            background-color: var(--arc-surface-muted, #f4f4f5);
            color: var(--arc-foreground, #111113);
        }
        .isles-form div[data-slot="arc-textarea-wrapper"] {
            box-sizing: border-box;
            width: 100%;
            min-width: 0;
        }
        .isles-form div[data-slot="arc-textarea-wrapper"] textarea {
            box-sizing: border-box;
            width: 100%;
            min-width: 0;
            min-height: 140px;
            padding: 10px 12px;
            border-radius: 8px;
            border: 1px solid var(--arc-border, #d4d4d8);
            background-color: var(--arc-surface, #ffffff);
            color: var(--arc-foreground, #111113);
            font-size: 12px;
            line-height: 1.5;
        }
        .isles-form div[data-slot="arc-textarea-wrapper"] textarea:hover {
            border-color: var(--arc-border-strong, #a1a1aa);
        }
        .isles-form div[data-slot="arc-textarea-wrapper"] textarea:focus {
            border-color: var(--arc-foreground, #18181b);
        }
        .isles-batch-error-line {
            font-size: 11px;
            color: var(--arc-danger, #dc2626);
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
            font-size: 12px;
            font-weight: 600;
            color: var(--arc-foreground, #18181b);
        }
        .isles-field-hint {
            font-size: 12px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-dialog-body-scroll {
            max-height: 520px;
            overflow-y: auto;
            scrollbar-width: thin;
            scrollbar-color: var(--arc-border, #d4d4d8) transparent;
        }
        .isles-fp-section-title {
            font-size: 12px;
            font-weight: 700;
            color: var(--arc-foreground, #111113);
            padding-top: 8px;
            border-top: 1px solid var(--arc-border-subtle, #e4e4e7);
        }
        .isles-fp-preview {
            display: flex;
            flex-direction: column;
            gap: 4px;
            padding: 10px 12px;
            border-radius: 8px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface-subtle, #f4f4f5);
        }
        .isles-fp-seed-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
            padding-top: 4px;
        }
        .isles-settings-stack {
            display: flex;
            flex-direction: column;
            gap: 16px;
            max-width: 760px;
        }
        .isles-card {
            display: flex;
            flex-direction: column;
            border-radius: 12px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface, #ffffff);
            overflow: hidden;
        }
        .isles-card-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
            padding: 16px 20px 14px 20px;
            border-bottom: 1px solid var(--arc-border-subtle, #ececef);
        }
        .isles-card-body {
            display: flex;
            flex-direction: column;
            gap: 15px;
            padding: 18px 20px;
        }
        .isles-card-foot {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 14px;
            padding: 12px 20px;
            border-top: 1px solid var(--arc-border-subtle, #ececef);
            background-color: var(--arc-surface-muted, #fafafa);
        }
        .isles-panel-title-wrap {
            display: flex;
            flex-direction: column;
            gap: 2px;
        }
        .isles-panel-title {
            font-size: 14px;
            font-weight: 600;
            color: var(--arc-foreground, #111113);
        }
        .isles-panel-desc {
            font-size: 12px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-segmented {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 4px;
            height: 36px;
            padding: 3px;
            border-radius: 8px;
            border: 1px solid var(--arc-border, #d4d4d8);
            background-color: var(--arc-surface-muted, #f4f4f5);
            box-sizing: border-box;
        }
        .isles-seg-item {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: center;
            gap: 6px;
            flex: 1;
            height: 28px;
            border-radius: 6px;
            border: 1px solid transparent;
            font-size: 12px;
            font-weight: 500;
            color: var(--arc-text-secondary, #52525b);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-seg-item:hover {
            color: var(--arc-foreground, #111113);
        }
        .isles-seg-item-active,
        .isles-seg-item-active:hover {
            background-color: var(--arc-surface-raised, #ffffff);
            border-color: var(--arc-border-subtle, #e4e4e7);
            color: var(--arc-foreground, #111113);
            font-weight: 600;
        }
        .isles-kv-row {
            display: flex;
            flex-direction: row;
            align-items: baseline;
            gap: 14px;
            font-size: 12px;
        }
        .isles-kv-key {
            width: 152px;
            min-width: 152px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-kv-val {
            flex: 1;
            min-width: 0;
            color: var(--arc-foreground, #18181b);
        }
        div[data-slot="arc-dialog-content"].isles-dialog-card {
            width: 500px;
            max-width: calc(100% - 32px);
            padding: 0;
            gap: 0;
            border-radius: 14px;
            overflow: hidden;
        }
        .isles-dialog-head {
            display: flex;
            flex-direction: row;
            align-items: flex-start;
            justify-content: space-between;
            gap: 12px;
            width: 100%;
            padding: 18px 22px 15px 22px;
            border-bottom: 1px solid var(--arc-border-subtle, #ececef);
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
            border-radius: 7px;
            color: var(--arc-text-muted, #71717a);
            background-color: transparent;
            cursor: pointer;
        }
        .isles-dialog-close-btn:hover {
            background-color: var(--arc-surface-muted, #f4f4f5);
            color: var(--arc-foreground, #111113);
        }
        .isles-dialog-body {
            display: flex;
            flex-direction: column;
            gap: 16px;
            width: 100%;
            min-width: 0;
            padding: 20px 22px;
            box-sizing: border-box;
        }
        .isles-dialog-foot {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-end;
            gap: 10px;
            width: 100%;
            padding: 13px 22px;
            border-top: 1px solid var(--arc-border-subtle, #ececef);
            background-color: var(--arc-surface-muted, #fafafa);
            box-sizing: border-box;
        }
        .isles-dialog-error {
            padding: 9px 12px;
            border-radius: 8px;
            font-size: 12px;
            border: 1px solid var(--arc-danger, #ef4444);
            background-color: var(--arc-danger-subtle, #fee2e2);
            color: var(--arc-danger, #dc2626);
        }
        .isles-proxy-preview {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 10px;
            padding: 9px 12px;
            border-radius: 8px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface-muted, #fafafa);
            font-size: 12px;
        }
        .isles-proxy-formats {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 6px;
        }
        .isles-format-chip {
            padding: 2px 8px;
            border-radius: 5px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface-muted, #f4f4f5);
            color: var(--arc-text-secondary, #52525b);
            font-size: 11px;
        }
        .isles-health-ok {
            padding: 1px 7px;
            border-radius: 5px;
            font-size: 11px;
            font-weight: 500;
            color: #15803d;
            background-color: #dcfce7;
            border: 1px solid #86efac;
        }
        .isles-health-fail {
            padding: 1px 7px;
            border-radius: 5px;
            font-size: 11px;
            font-weight: 500;
            color: #dc2626;
            background-color: #fee2e2;
            border: 1px solid #fca5a5;
        }
        .isles-col-check {
            width: 28px;
            min-width: 28px;
            display: flex;
            align-items: center;
            justify-content: center;
        }
        .isles-checkbox {
            width: 16px;
            height: 16px;
            min-width: 16px;
            border-radius: 4px;
            border: 1px solid var(--arc-border, #d4d4d8);
            background-color: var(--arc-surface-raised, #ffffff);
            display: flex;
            align-items: center;
            justify-content: center;
            cursor: pointer;
            box-sizing: border-box;
        }
        .isles-checkbox-checked {
            background-color: var(--arc-primary, #18181b);
            border-color: var(--arc-primary, #18181b);
            color: #ffffff;
        }
        .isles-checkbox-mark {
            font-size: 11px;
            font-weight: 700;
            color: #ffffff;
            line-height: 1;
        }
        .isles-bulk-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            flex-wrap: wrap;
            gap: 8px;
            padding: 10px 14px;
            border-radius: 10px;
            border: 1px solid var(--arc-border, #d4d4d8);
            background-color: var(--arc-surface-muted, #f4f4f5);
        }
        .isles-bulk-count {
            font-size: 12px;
            font-weight: 600;
            color: var(--arc-foreground, #111113);
            margin-right: 4px;
        }
        .isles-bulk-proxy-select {
            width: 180px;
            min-width: 160px;
        }
        .isles-bulk-group-input {
            width: 130px;
            min-width: 110px;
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
            border-radius: 8px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface-raised, #ffffff);
            cursor: pointer;
        }
        .isles-sync-follower-checked {
            border-color: var(--arc-primary, #18181b);
            background-color: var(--arc-surface-muted, #f4f4f5);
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
            border-radius: 999px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface-raised, #ffffff);
            color: var(--arc-text-secondary, #52525b);
            font-size: 12px;
            cursor: pointer;
        }
        .isles-group-chip:hover {
            border-color: var(--arc-border, #d4d4d8);
            color: var(--arc-foreground, #111113);
        }
        .isles-group-chip-active {
            border-color: var(--arc-primary, #18181b);
            background-color: var(--arc-primary, #18181b);
            color: #ffffff;
        }
        .isles-group-chip-count {
            font-size: 11px;
            opacity: 0.78;
        }
        .isles-metrics-row {
            display: flex;
            flex-direction: row;
            gap: 12px;
            width: 100%;
        }
        .isles-metric-card {
            flex: 1 1 0;
            display: flex;
            flex-direction: column;
            gap: 4px;
            padding: 12px 16px;
            border-radius: 10px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface-raised, #ffffff);
        }
        .isles-metric-label {
            font-size: 11px;
            color: var(--arc-text-muted, #71717a);
        }
        .isles-metric-value {
            font-size: 20px;
            font-weight: 600;
            color: var(--arc-foreground, #111113);
        }
        .isles-auto-row {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: space-between;
            gap: 12px;
            padding: 10px 12px;
            border-radius: 8px;
            border: 1px solid var(--arc-border-subtle, #e4e4e7);
            background-color: var(--arc-surface-muted, #fafafa);
        }
        .isles-auto-meta {
            display: flex;
            flex-direction: column;
            gap: 3px;
            min-width: 0;
            flex: 1 1 auto;
        }
        .isles-auto-error {
            font-size: 11px;
            color: var(--arc-danger, #dc2626);
        }
        .isles-auto-actions {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 6px;
            flex-shrink: 0;
        }
        """;
}

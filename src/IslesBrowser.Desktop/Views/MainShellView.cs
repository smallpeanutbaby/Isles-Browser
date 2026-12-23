using System.Globalization;
using System.Security.Cryptography;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Infrastructure.Storage;
using ArcAlert = AwA.Arc.Alert;
using ArcBadge = AwA.Arc.Badge;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;
using ArcStatusDot = AwA.Arc.StatusDot;
using ArcTextarea = AwA.Arc.Textarea;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 基于 AwAUI 与 AwA.Arc 构建的桌面端主壳子视图，提供极简侧边栏导航、表格式列表工作区、
/// 统一表单模态弹窗以及支持即时切换的多语言系统。
/// </summary>
public sealed class MainShellView : Component, IDisposable
{
    private const string DirectProxyOptionValue = "__direct__";

    private const string ShellCss = """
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
            width: 176px;
            min-width: 176px;
        }
        .isles-col-actions-header {
            display: flex;
            justify-content: flex-end;
            width: 176px;
            min-width: 176px;
        }
        .isles-row-title-line {
            display: flex;
            flex-direction: row;
            align-items: center;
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
        """;

    private readonly IProfileRepository _profiles;
    private readonly IProxyRepository _proxies;
    private readonly ISettingsStore _settingsStore;
    private readonly IKernelLocator _kernelLocator;
    private readonly IProfileLauncher _launcher;
    private readonly ICheckupServer _checkupServer;
    private readonly IWorkspaceTransferService _transferService;
    private readonly AppPaths _paths;

    private readonly State<NavSection> _activeSection = new(NavSection.Profiles);
    private readonly State<IReadOnlyList<BrowserProfile>> _profileItems = new([]);
    private readonly State<IReadOnlyList<ProxyServer>> _proxyItems = new([]);
    private readonly State<IReadOnlyDictionary<Guid, ProfileSessionInfo>> _runningSessions = new(new Dictionary<Guid, ProfileSessionInfo>());
    private readonly State<IReadOnlySet<Guid>> _launchingIds = new(new HashSet<Guid>());
    private readonly State<string> _profileSearch = new(string.Empty);
    private readonly State<string> _proxySearch = new(string.Empty);

    private readonly State<bool> _showCreateProfileDialog = new(false);
    private readonly State<string> _newProfileName = new(string.Empty);
    private readonly State<string> _newProfileGroup = new(string.Empty);
    private readonly State<string> _newProfileProxyId = new(DirectProxyOptionValue);
    private readonly State<string> _newProfileNotes = new(string.Empty);
    private readonly State<string?> _profileDialogError = new((string?)null);

    private readonly State<bool> _showCreateProxyDialog = new(false);
    private readonly State<string> _newProxyRaw = new(string.Empty);
    private readonly State<string> _newProxyName = new(string.Empty);
    private readonly State<string?> _proxyDialogError = new((string?)null);

    private readonly State<bool> _showBatchProxyDialog = new(false);
    private readonly State<string> _batchProxyRaw = new(string.Empty);
    private readonly State<string?> _batchProxyError = new((string?)null);
    private readonly State<bool> _batchProxyBusy = new(false);

    private readonly State<bool> _showBackupDialog = new(false);
    private readonly State<bool> _backupImportMode = new(false);
    private readonly State<string> _backupFilePath = new(string.Empty);
    private readonly State<string> _backupPassphrase = new(string.Empty);
    private readonly State<bool> _backupIncludePasswords = new(true);
    private readonly State<string?> _backupDialogError = new((string?)null);
    private readonly State<bool> _backupBusy = new(false);

    private readonly State<string> _kernelPathInput = new(string.Empty);
    private readonly State<string> _ipLookupInput = new(AppSettings.DefaultIpLookupUrl);
    private readonly State<KernelInfo?> _kernelInfo = new((KernelInfo?)null);
    private readonly State<bool> _darkTheme;
    private readonly State<bool> _isMaximized = new(false);
    private readonly State<string> _languagePreference;
    private readonly State<string?> _statusMessage = new((string?)null);
    private readonly State<AlertTone> _statusTone = new(AlertTone.Info);
    private CancellationTokenSource? _lifecycleCts;

    /// <summary>
    /// 初始化桌面端主壳子视图。
    /// </summary>
    /// <param name="profiles">
    /// 本地浏览器环境仓储。
    /// </param>
    /// <param name="proxies">
    /// 本地代理池仓储。
    /// </param>
    /// <param name="settingsStore">
    /// 本地配置存储器。
    /// </param>
    /// <param name="kernelLocator">
    /// 本地内核定位器。
    /// </param>
    /// <param name="launcher">
    /// 浏览器环境运行时启动与会话管理器。
    /// </param>
    /// <param name="checkupServer">
    /// 本地回环离线指纹自检页服务。
    /// </param>
    /// <param name="transferService">
    /// 批量代理导入与口令加密工作区备份恢复服务。
    /// </param>
    /// <param name="paths">
    /// 本机数据路径解析器。
    /// </param>
    /// <param name="initialDarkTheme">
    /// 启动时的初始深色主题状态。
    /// </param>
    /// <param name="initialLanguage">
    /// 启动时的初始界面语言偏好（如 <c>auto</c>、<c>zh-CN</c>、<c>en-US</c>）。
    /// </param>
    public MainShellView(
        IProfileRepository profiles,
        IProxyRepository proxies,
        ISettingsStore settingsStore,
        IKernelLocator kernelLocator,
        IProfileLauncher launcher,
        ICheckupServer checkupServer,
        IWorkspaceTransferService transferService,
        AppPaths paths,
        bool initialDarkTheme = false,
        string? initialLanguage = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _proxies = proxies ?? throw new ArgumentNullException(nameof(proxies));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _kernelLocator = kernelLocator ?? throw new ArgumentNullException(nameof(kernelLocator));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _checkupServer = checkupServer ?? throw new ArgumentNullException(nameof(checkupServer));
        _transferService = transferService ?? throw new ArgumentNullException(nameof(transferService));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _darkTheme = new State<bool>(initialDarkTheme);
        _languagePreference = new State<string>(AppLocalizer.NormalizePreference(initialLanguage));
    }

    /// <summary>
    /// 获取当前选中的侧边栏分区（不触发响应式订阅，供测试与外部查询）。
    /// </summary>
    public NavSection ActiveSection => _activeSection.Peek();

    /// <summary>
    /// 获取当前实际生效的界面语言代码（不触发响应式订阅，供测试与外部查询）。
    /// </summary>
    public string ActiveLocale => AppLocalizer.ResolveEffectiveCode(_languagePreference.Peek());

    /// <summary>
    /// 获取组件作用域外挂载的布局样式表。
    /// </summary>
    protected override string GlobalStyleSheet => ShellCss;

    /// <summary>
    /// 取消未完成的异步加载任务、解除运行时事件订阅并释放生命周期取消令牌源。
    /// </summary>
    public void Dispose()
    {
        _launcher.SessionsChanged -= OnLauncherSessionsChanged;
        _lifecycleCts?.Cancel();
        _lifecycleCts?.Dispose();
        _lifecycleCts = null;
    }

    /// <summary>
    /// 组件挂载时绑定 Arc 主题、订阅会话状态事件并异步加载本机配置、环境列表与代理池数据。
    /// </summary>
    protected override void OnMount()
    {
        base.OnMount();
        _lifecycleCts?.Dispose();
        _lifecycleCts = new CancellationTokenSource();
        if (Root is not null)
        {
            ArcTheme.Attach(Root);
        }

        _launcher.SessionsChanged -= OnLauncherSessionsChanged;
        _launcher.SessionsChanged += OnLauncherSessionsChanged;
        _runningSessions.Value = _launcher.GetRunningSessions();
        _ = LoadInitialDataAsync(_lifecycleCts.Token);
    }

    /// <summary>
    /// 组件卸载时取消进行中的异步读取并释放生命周期令牌源。
    /// </summary>
    protected override void OnUnmount()
    {
        Dispose();
        base.OnUnmount();
    }

    /// <summary>
    /// 构建主壳子（左侧导航栏 + 右侧工作区 + 模态创建弹窗）的声明式节点树。
    /// </summary>
    /// <returns>
    /// 根节点。
    /// </returns>
    protected override Node Build()
    {
        var locale = AppLocalizer.ResolveEffectiveCode(_languagePreference.Value);
        var section = _activeSection.Value;
        var kernel = _kernelInfo.Value;
        var message = _statusMessage.Value;
        var tone = _statusTone.Value;

        var mainChildren = new List<Node>();
        if (!string.IsNullOrWhiteSpace(message))
        {
            mainChildren.Add(new ArcAlert
            {
                Tone = tone,
                Title = tone == AlertTone.Danger ? T(locale, "alert.error") : T(locale, "alert.info"),
                Description = message,
                Dismissible = true,
                OnDismiss = () => _statusMessage.Value = null,
            });
        }

        mainChildren.Add(section switch
        {
            NavSection.Profiles => BuildProfilesPage(locale),
            NavSection.Proxies => BuildProxiesPage(locale),
            NavSection.Settings => BuildSettingsPage(locale, kernel),
            _ => BuildProfilesPage(locale),
        });

        mainChildren.Add(BuildCreateProfileDialog(locale));
        mainChildren.Add(BuildCreateProxyDialog(locale));
        mainChildren.Add(BuildBatchProxyDialog(locale));
        mainChildren.Add(BuildBackupDialog(locale));

        return new Div
        {
            Class = "isles-shell",
            Children =
            [
                BuildSidebar(locale, section, kernel),
                new Div
                {
                    Class = "isles-right-col",
                    Children =
                    [
                        BuildWindowTitleBar(),
                        new Div
                        {
                            Class = "isles-main",
                            Children = [.. mainChildren],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建无边框窗口顶部极简拖拽条与右侧最小化/最大化/关闭控制按钮。
    /// 通过 <c>data-window-region</c> 接入 Win32 原生非客户区命中测试（支持原生拖拽、双击最大化与 Windows 11 贴靠布局）。
    /// </summary>
    /// <returns>
    /// 窗口顶部控制条节点。
    /// </returns>
    private Div BuildWindowTitleBar()
    {
        var window = Root?.Host?.Window;
        var maximized = window is not null
            ? window.WindowState == AwAUI.Platform.WindowState.Maximized
            : _isMaximized.Value;
        _ = _isMaximized.Value;
        return new Div
        {
            Class = "isles-titlebar",
            Children =
            [
                new Div
                {
                    Class = "isles-titlebar-drag",
                    Attributes = { ["data-window-region"] = "drag" },
                },
                new Div
                {
                    Class = "isles-win-controls",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-win-btn",
                            Attributes = { ["data-window-region"] = "minimize" },
                            OnClick = _ => OnMinimizeWindow(),
                            Children = [new Icon(ArcIcons.Minus) { Size = "14px" }],
                        },
                        new Div
                        {
                            Class = "isles-win-btn",
                            Attributes = { ["data-window-region"] = "maximize" },
                            OnClick = _ => OnToggleMaximizeWindow(),
                            Children = [new Icon(maximized ? ArcIcons.Copy : ArcIcons.Square) { Size = "12px" }],
                        },
                        new Div
                        {
                            Class = "isles-win-btn isles-win-btn-close",
                            Attributes = { ["data-window-region"] = "close" },
                            OnClick = _ => OnCloseWindow(),
                            Children = [new Icon(ArcIcons.X) { Size = "14px" }],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 根据指定语言代码查找本地化词条。
    /// </summary>
    /// <param name="locale">
    /// 已解析的内置语言代码。
    /// </param>
    /// <param name="key">
    /// 词条键名。
    /// </param>
    /// <returns>
    /// 本地化文本。
    /// </returns>
    private static string T(string locale, string key) => AppLocalizer.Get(locale, key);

    /// <summary>
    /// 根据指定语言代码与参数格式化本地化词条。
    /// </summary>
    /// <param name="locale">
    /// 已解析的内置语言代码。
    /// </param>
    /// <param name="key">
    /// 词条键名。
    /// </param>
    /// <param name="args">
    /// 模板占位符参数。
    /// </param>
    /// <returns>
    /// 格式化后的本地化文本。
    /// </returns>
    private static string Tf(string locale, string key, params object[] args) => AppLocalizer.Format(locale, key, args);

    /// <summary>
    /// 将内核定位来源标识映射为面向用户的本地化标签。
    /// </summary>
    /// <param name="locale">
    /// 当前界面语言代码。
    /// </param>
    /// <param name="sourceLabel">
    /// 内核定位来源原始标识。
    /// </param>
    /// <returns>
    /// 本地化后的来源标签。
    /// </returns>
    private static string LocalizeKernelSource(string locale, string sourceLabel) => sourceLabel switch
    {
        "settings" => T(locale, "settings.kernel.source.settings"),
        "app-kernel" => T(locale, "settings.kernel.source.appKernel"),
        "repo-kernel-current" => T(locale, "settings.kernel.source.repoCurrent"),
        "env:ISLES_KERNEL_PATH" => T(locale, "settings.kernel.source.envVar"),
        _ => sourceLabel,
    };

    /// <summary>
    /// 构建左侧边栏（品牌几何徽标、带图标的柔和选中态导航项、内核就绪入口、多语言快切与浅/深色切换）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <param name="active">
    /// 当前激活的一级导航分区。
    /// </param>
    /// <param name="kernel">
    /// 已探测到的内核元数据；未配置时为 <see langword="null"/>。
    /// </param>
    /// <returns>
    /// 侧边栏容器节点。
    /// </returns>
    private Div BuildSidebar(string locale, NavSection active, KernelInfo? kernel)
    {
        var isDark = _darkTheme.Value;
        var profileCount = _profileItems.Value.Count;
        var proxyCount = _proxyItems.Value.Count;
        var descriptor = AppLocalizer.GetDescriptor(locale);

        return new Div
        {
            Class = "isles-sidebar",
            Children =
            [
                new Div
                {
                    Class = "isles-sidebar-top",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-brand",
                            Attributes = { ["data-window-region"] = "drag" },
                            Children =
                            [
                                new Svg(isDark ? BrandAssets.DarkEmblem : BrandAssets.LightEmblem)
                                {
                                    Width = 30,
                                    Height = 30,
                                },
                                new Div
                                {
                                    Class = "isles-brand-text",
                                    Children =
                                    [
                                        new Text("Isles Browser") { Class = "isles-brand-title" },
                                        new Text(T(locale, "brand.subtitle")) { Class = "isles-brand-sub" },
                                    ],
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-nav",
                            Children =
                            [
                                BuildNavItem(T(locale, "nav.profiles"), ArcIcons.Globe, NavSection.Profiles, active, profileCount > 0 ? profileCount.ToString(CultureInfo.InvariantCulture) : null),
                                BuildNavItem(T(locale, "nav.proxies"), ArcIcons.Server, NavSection.Proxies, active, proxyCount > 0 ? proxyCount.ToString(CultureInfo.InvariantCulture) : null),
                                BuildNavItem(T(locale, "nav.settings"), ArcIcons.Settings, NavSection.Settings, active, null),
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-sidebar-footer",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-kernel-pill",
                            OnClick = _ => _activeSection.Value = NavSection.Settings,
                            Children =
                            [
                                new ArcStatusDot
                                {
                                    Tone = kernel is not null ? StatusDotTone.Success : StatusDotTone.Warning,
                                    Label = kernel is not null ? Tf(locale, "kernel.status.ready", kernel.Version) : T(locale, "kernel.status.missing"),
                                    ShowLabel = true,
                                },
                                new Text(kernel is not null ? T(locale, "kernel.action.ready") : T(locale, "kernel.action.configure")) { Class = "isles-kernel-action" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-footer-row",
                            Children =
                            [
                                new Text("v0.1.0 · MIT") { Class = "isles-version-text" },
                                new Div
                                {
                                    Class = "isles-footer-actions",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-lang-btn",
                                            OnClick = _ => OnLanguageChanged(AppLocalizer.GetNextLocaleCode(locale)),
                                            Children =
                                            [
                                                new Icon(ArcIcons.Languages) { Size = "13px" },
                                                new Text(descriptor.ShortLabel),
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-theme-icon-btn",
                                            OnClick = _ => OnThemeToggled(!isDark),
                                            Children = [new Icon(isDark ? ArcIcons.Sun : ArcIcons.Moon) { Size = "14px" }],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建单个侧边栏导航项（采用轻柔中性高亮底色与细描边）。
    /// </summary>
    /// <param name="label">
    /// 导航项本地化名称。
    /// </param>
    /// <param name="icon">
    /// 16px Lucide 线条图标。
    /// </param>
    /// <param name="target">
    /// 目标导航分区。
    /// </param>
    /// <param name="active">
    /// 当前激活分区。
    /// </param>
    /// <param name="countBadge">
    /// 可选右侧轻量数字提示。
    /// </param>
    /// <returns>
    /// 导航项节点。
    /// </returns>
    private Div BuildNavItem(string label, AwAUI.Svg.SvgDocument icon, NavSection target, NavSection active, string? countBadge)
    {
        var isActive = target == active;
        var children = new List<Node>
        {
            new Div
            {
                Class = "isles-nav-left",
                Children =
                [
                    new Icon(icon) { Size = "16px" },
                    new Text(label) { Class = isActive ? "isles-nav-label-active" : "isles-nav-label" },
                ],
            },
        };

        if (!string.IsNullOrEmpty(countBadge))
        {
            children.Add(new Text(countBadge) { Class = "isles-nav-count" });
        }

        return new Div
        {
            Class = isActive ? "isles-nav-item isles-nav-item-active" : "isles-nav-item",
            OnClick = _ => _activeSection.Value = target,
            Children = [.. children],
        };
    }

    /// <summary>
    /// 构建环境管理主工作区（简洁顶栏、固定宽度搜索栏、表头与行分割列表）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <returns>
    /// 环境管理页节点。
    /// </returns>
    private Div BuildProfilesPage(string locale)
    {
        var all = _profileItems.Value;
        var proxyLookup = _proxyItems.Value.ToDictionary(p => p.Id);
        var query = _profileSearch.Value.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? all
            : all.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (p.GroupName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.Notes?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

        Node contentNode;
        if (filtered.Count == 0)
        {
            var emptyChildren = new List<Node>
            {
                new Div
                {
                    Class = "isles-empty-icon",
                    Children = [new Icon(ArcIcons.Globe) { Size = "20px" }],
                },
                new Text(all.Count == 0 ? T(locale, "profiles.empty.title") : T(locale, "profiles.emptySearch.title")) { Class = "isles-empty-title" },
                new Text(all.Count == 0 ? T(locale, "profiles.empty.desc") : T(locale, "profiles.emptySearch.desc")) { Class = "isles-empty-desc" },
            };

            if (all.Count == 0)
            {
                emptyChildren.Add(new ArcButton
                {
                    Variant = ButtonVariant.Primary,
                    Size = ControlSize.Small,
                    OnClick = _ => OpenCreateProfileDialog(),
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-btn-content",
                            Children =
                            [
                                new Icon(ArcIcons.Plus) { Size = "14px" },
                                new Text(T(locale, "profiles.createBtn")),
                            ],
                        },
                    ],
                });
            }

            contentNode = new Div { Class = "isles-empty-box", Children = [.. emptyChildren] };
        }
        else
        {
            var runningMap = _runningSessions.Value;
            var launchingSet = _launchingIds.Value;
            var rows = new List<Node>();
            foreach (var profile in filtered)
            {
                var p = profile;
                var isRunning = runningMap.TryGetValue(p.Id, out var activeSession);
                var isLaunching = launchingSet.Contains(p.Id);
                var titleChildren = new List<Node> { new Text(p.Name) { Class = "isles-row-title" } };
                if (!string.IsNullOrWhiteSpace(p.GroupName))
                {
                    titleChildren.Add(new Text(p.GroupName) { Class = "isles-inline-tag" });
                }

                if (isRunning && activeSession is not null)
                {
                    titleChildren.Add(new ArcStatusDot
                    {
                        Tone = StatusDotTone.Success,
                        Label = Tf(locale, "profiles.status.running", activeSession.Timezone),
                        ShowLabel = true,
                    });
                }

                var proxyNodeChildren = new List<Node>();
                if (p.ProxyId is Guid pid && proxyLookup.TryGetValue(pid, out var boundProxy))
                {
                    proxyNodeChildren.Add(new Text($"{boundProxy.Protocol.ToString().ToUpperInvariant()} · {boundProxy.Host}:{boundProxy.Port}") { Class = "isles-proxy-endpoint" });
                    proxyNodeChildren.Add(new Text(boundProxy.Name) { Class = "isles-inline-tag" });
                }
                else
                {
                    proxyNodeChildren.Add(new Text(T(locale, "profiles.proxyDirect")) { Class = "isles-row-sub" });
                }

                var subInfo = string.IsNullOrWhiteSpace(p.Notes)
                    ? $"ID: {p.Id.ToString("N")[..8]}"
                    : $"ID: {p.Id.ToString("N")[..8]} · {p.Notes}";
                var createdDisplay = p.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

                rows.Add(new Div
                {
                    Class = "isles-table-row",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-col-name",
                            Children =
                            [
                                new Div { Class = "isles-row-title-line", Children = [.. titleChildren] },
                                new Text(subInfo) { Class = "isles-row-sub" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-col-proxy",
                            Children = [.. proxyNodeChildren],
                        },
                        new Text(createdDisplay) { Class = "isles-col-time" },
                        new Div
                        {
                            Class = "isles-col-actions",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-icon-btn",
                                    OnClick = evt => { _ = LaunchProfileCheckupAsync(p); },
                                    Children = [new Icon(ArcIcons.ShieldCheck) { Size = "15px" }],
                                },
                                isRunning
                                    ? new ArcButton
                                    {
                                        Variant = ButtonVariant.Secondary,
                                        Size = ControlSize.Small,
                                        OnClick = evt => { _ = StopProfileAsync(p.Id, p.Name); },
                                        Children = [new Text(T(locale, "common.stop"))],
                                    }
                                    : new ArcButton
                                    {
                                        Variant = _kernelInfo.Value is not null ? ButtonVariant.Primary : ButtonVariant.Secondary,
                                        Size = ControlSize.Small,
                                        Disabled = isLaunching,
                                        OnClick = evt => { _ = LaunchProfileAsync(p); },
                                        Children = [new Text(isLaunching ? T(locale, "common.launching") : T(locale, "common.open"))],
                                    },
                                new Div
                                {
                                    Class = "isles-icon-danger",
                                    OnClick = evt => { _ = DeleteProfileAsync(p.Id, p.Name); },
                                    Children = [new Icon(ArcIcons.Trash2) { Size = "15px" }],
                                },
                            ],
                        },
                    ],
                });
            }

            contentNode = new Div
            {
                Class = "isles-table-body",
                Children =
                [
                    new Div
                    {
                        Class = "isles-table-header",
                        Children =
                        [
                            new Text(T(locale, "profiles.col.name")) { Class = "isles-col-name" },
                            new Text(T(locale, "profiles.col.proxy")) { Class = "isles-col-proxy" },
                            new Text(T(locale, "common.createdAt")) { Class = "isles-col-time" },
                            new Div { Class = "isles-col-actions-header", Children = [new Text(T(locale, "common.actions"))] },
                        ],
                    },
                    .. rows,
                ],
            };
        }

        return new Div
        {
            Class = "isles-page",
            Children =
            [
                new Div
                {
                    Class = "isles-page-header",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-page-title-group",
                            Children =
                            [
                                new Text(T(locale, "profiles.title")) { Class = "isles-page-title" },
                                new Text(Tf(locale, "profiles.subtitle", all.Count)) { Class = "isles-page-subtitle" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-header-actions",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => OpenBackupDialog(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Archive) { Size = "14px" },
                                                new Text(T(locale, "profiles.backupBtn")),
                                            ],
                                        },
                                    ],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => OpenCreateProfileDialog(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Plus) { Size = "15px" },
                                                new Text(T(locale, "profiles.createBtn")),
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-toolbar",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-search-wrap",
                            Children =
                            [
                                new ArcInput
                                {
                                    Size = ControlSize.Small,
                                    Leading = new Icon(ArcIcons.Search) { Size = "14px" },
                                    Placeholder = T(locale, "profiles.searchPlaceholder"),
                                    Value = _profileSearch.Value,
                                    ValueChanged = v => _profileSearch.Value = v,
                                },
                            ],
                        },
                        new ArcButton
                        {
                            Variant = ButtonVariant.Secondary,
                            Size = ControlSize.Small,
                            OnClick = evt => { _ = RefreshListsAsync(); },
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-btn-content",
                                    Children =
                                    [
                                        new Icon(ArcIcons.RefreshCw) { Size = "14px" },
                                        new Text(T(locale, "common.refresh")),
                                    ],
                                },
                            ],
                        },
                    ],
                },
                contentNode,
            ],
        };
    }

    /// <summary>
    /// 构建本地代理池管理页（简洁表格行布局 + 右上角弹窗添加代理）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <returns>
    /// 代理池管理页节点。
    /// </returns>
    private Div BuildProxiesPage(string locale)
    {
        var all = _proxyItems.Value;
        var query = _proxySearch.Value.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? all
            : all.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Host.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Protocol.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        Node contentNode;
        if (filtered.Count == 0)
        {
            var emptyChildren = new List<Node>
            {
                new Div
                {
                    Class = "isles-empty-icon",
                    Children = [new Icon(ArcIcons.Server) { Size = "20px" }],
                },
                new Text(all.Count == 0 ? T(locale, "proxies.empty.title") : T(locale, "proxies.emptySearch.title")) { Class = "isles-empty-title" },
                new Text(all.Count == 0 ? T(locale, "proxies.empty.desc") : T(locale, "proxies.emptySearch.desc")) { Class = "isles-empty-desc" },
            };

            if (all.Count == 0)
            {
                emptyChildren.Add(new ArcButton
                {
                    Variant = ButtonVariant.Primary,
                    Size = ControlSize.Small,
                    OnClick = _ => OpenCreateProxyDialog(),
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-btn-content",
                            Children =
                            [
                                new Icon(ArcIcons.Plus) { Size = "14px" },
                                new Text(T(locale, "proxies.addBtn")),
                            ],
                        },
                    ],
                });
            }

            contentNode = new Div { Class = "isles-empty-box", Children = [.. emptyChildren] };
        }
        else
        {
            var rows = new List<Node>();
            foreach (var proxy in filtered)
            {
                var item = proxy;
                var createdDisplay = item.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

                rows.Add(new Div
                {
                    Class = "isles-table-row",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-col-name",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-row-title-line",
                                    Children =
                                    [
                                        new Text(item.Name) { Class = "isles-row-title" },
                                        new Text(item.Protocol.ToString().ToUpperInvariant()) { Class = "isles-inline-tag" },
                                    ],
                                },
                                new Text(item.Username is null ? T(locale, "proxies.noAuth") : Tf(locale, "proxies.username", item.Username)) { Class = "isles-row-sub" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-col-proxy",
                            Children =
                            [
                                new Text(item.EndpointDisplay) { Class = "isles-proxy-endpoint" },
                                new Text(item.HasPassword ? T(locale, "proxies.passwordEncrypted") : T(locale, "proxies.noPassword")) { Class = "isles-inline-tag" },
                            ],
                        },
                        new Text(createdDisplay) { Class = "isles-col-time" },
                        new Div
                        {
                            Class = "isles-col-actions",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-icon-danger",
                                    OnClick = evt => { _ = DeleteProxyAsync(item.Id, item.Name); },
                                    Children = [new Icon(ArcIcons.Trash2) { Size = "15px" }],
                                },
                            ],
                        },
                    ],
                });
            }

            contentNode = new Div
            {
                Class = "isles-table-body",
                Children =
                [
                    new Div
                    {
                        Class = "isles-table-header",
                        Children =
                        [
                            new Text(T(locale, "proxies.col.name")) { Class = "isles-col-name" },
                            new Text(T(locale, "proxies.col.endpoint")) { Class = "isles-col-proxy" },
                            new Text(T(locale, "common.createdAt")) { Class = "isles-col-time" },
                            new Div { Class = "isles-col-actions-header", Children = [new Text(T(locale, "common.actions"))] },
                        ],
                    },
                    .. rows,
                ],
            };
        }

        return new Div
        {
            Class = "isles-page",
            Children =
            [
                new Div
                {
                    Class = "isles-page-header",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-page-title-group",
                            Children =
                            [
                                new Text(T(locale, "proxies.title")) { Class = "isles-page-title" },
                                new Text(Tf(locale, "proxies.subtitle", all.Count)) { Class = "isles-page-subtitle" },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-header-actions",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => OpenBatchProxyDialog(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Upload) { Size = "14px" },
                                                new Text(T(locale, "proxies.batchImportBtn")),
                                            ],
                                        },
                                    ],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => OpenCreateProxyDialog(),
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-btn-content",
                                            Children =
                                            [
                                                new Icon(ArcIcons.Plus) { Size = "15px" },
                                                new Text(T(locale, "proxies.addBtn")),
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-toolbar",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-search-wrap",
                            Children =
                            [
                                new ArcInput
                                {
                                    Size = ControlSize.Small,
                                    Leading = new Icon(ArcIcons.Search) { Size = "14px" },
                                    Placeholder = T(locale, "proxies.searchPlaceholder"),
                                    Value = _proxySearch.Value,
                                    ValueChanged = v => _proxySearch.Value = v,
                                },
                            ],
                        },
                        new ArcButton
                        {
                            Variant = ButtonVariant.Secondary,
                            Size = ControlSize.Small,
                            OnClick = evt => { _ = RefreshListsAsync(); },
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-btn-content",
                                    Children =
                                    [
                                        new Icon(ArcIcons.RefreshCw) { Size = "14px" },
                                        new Text(T(locale, "common.refresh")),
                                    ],
                                },
                            ],
                        },
                    ],
                },
                contentNode,
            ],
        };
    }

    /// <summary>
    /// 构建设置页（结构化三段式表单卡片：外观与语言、浏览器内核配置、本地存储与开源合规）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <param name="kernel">
    /// 当前定位到的内核信息。
    /// </param>
    /// <returns>
    /// 设置页节点。
    /// </returns>
    private Div BuildSettingsPage(string locale, KernelInfo? kernel)
    {
        var isDark = _darkTheme.Value;
        var systemResolved = AppLocalizer.GetDescriptor(AppLocalizer.ResolveEffectiveCode(AppSettings.DefaultLanguage));
        var languageOptions = new List<ArcSelectOption>
        {
            new(
                AppSettings.DefaultLanguage,
                Tf(locale, "settings.appearance.languageAuto", systemResolved.NativeName),
                T(locale, "settings.appearance.languageAutoDesc"),
                null,
                true),
        };
        foreach (var item in AppLocalizer.SupportedLocales)
        {
            languageOptions.Add(new ArcSelectOption(item.Code, item.NativeName, item.Code, null, true));
        }

        var codecText = kernel?.CodecProfile switch
        {
            KernelCodecProfile.Oss => T(locale, "settings.kernel.codecOss"),
            KernelCodecProfile.Full => T(locale, "settings.kernel.codecFull"),
            _ => T(locale, "settings.kernel.codecUnknown"),
        };

        return new Div
        {
            Class = "isles-page",
            Children =
            [
                new Div
                {
                    Class = "isles-page-title-group",
                    Children =
                    [
                        new Text(T(locale, "settings.title")) { Class = "isles-page-title" },
                        new Text(T(locale, "settings.subtitle")) { Class = "isles-page-subtitle" },
                    ],
                },
                new Div
                {
                    Class = "isles-settings-stack",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-card",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-card-head",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-panel-title-wrap",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.appearance.title")) { Class = "isles-panel-title" },
                                                new Text(T(locale, "settings.appearance.desc")) { Class = "isles-panel-desc" },
                                            ],
                                        },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-card-body isles-form",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-form-row",
                                            Children =
                                            [
                                                new Div
                                                {
                                                    Class = "isles-form-col-wide",
                                                    Children =
                                                    [
                                                        new Div
                                                        {
                                                            Class = "isles-field",
                                                            Children =
                                                            [
                                                                new Text(T(locale, "settings.appearance.languageLabel")) { Class = "isles-field-label" },
                                                                new ArcSelect
                                                                {
                                                                    Size = ControlSize.Medium,
                                                                    Options = languageOptions,
                                                                    Value = _languagePreference.Value,
                                                                    ValueChanged = OnLanguageChanged,
                                                                },
                                                            ],
                                                        },
                                                    ],
                                                },
                                                new Div
                                                {
                                                    Class = "isles-form-col",
                                                    Children =
                                                    [
                                                        new Div
                                                        {
                                                            Class = "isles-field",
                                                            Children =
                                                            [
                                                                new Text(T(locale, "settings.appearance.themeLabel")) { Class = "isles-field-label" },
                                                                new Div
                                                                {
                                                                    Class = "isles-segmented",
                                                                    Children =
                                                                    [
                                                                        new Div
                                                                        {
                                                                            Class = !isDark ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                                            OnClick = _ => OnThemeToggled(false),
                                                                            Children =
                                                                            [
                                                                                new Icon(ArcIcons.Sun) { Size = "14px" },
                                                                                new Text(T(locale, "theme.light")),
                                                                            ],
                                                                        },
                                                                        new Div
                                                                        {
                                                                            Class = isDark ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                                                            OnClick = _ => OnThemeToggled(true),
                                                                            Children =
                                                                            [
                                                                                new Icon(ArcIcons.Moon) { Size = "14px" },
                                                                                new Text(T(locale, "theme.dark")),
                                                                            ],
                                                                        },
                                                                    ],
                                                                },
                                                            ],
                                                        },
                                                    ],
                                                },
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-card",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-card-head",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-panel-title-wrap",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.kernel.title")) { Class = "isles-panel-title" },
                                                new Text(T(locale, "settings.kernel.desc")) { Class = "isles-panel-desc" },
                                            ],
                                        },
                                        new ArcBadge
                                        {
                                            Variant = kernel is not null ? BadgeVariant.Success : BadgeVariant.Warning,
                                            ShowDot = true,
                                            Children = [new Text(kernel is not null ? Tf(locale, "settings.kernel.badgeReady", kernel.Version) : T(locale, "settings.kernel.badgeMissing"))],
                                        },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-card-body isles-form",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-field",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.kernel.pathLabel")) { Class = "isles-field-label" },
                                                new ArcInput
                                                {
                                                    Size = ControlSize.Medium,
                                                    Placeholder = T(locale, "settings.kernel.pathPlaceholder"),
                                                    Value = _kernelPathInput.Value,
                                                    ValueChanged = v => _kernelPathInput.Value = v,
                                                },
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-field",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.kernel.ipLookupLabel")) { Class = "isles-field-label" },
                                                new ArcInput
                                                {
                                                    Size = ControlSize.Medium,
                                                    Placeholder = AppSettings.DefaultIpLookupUrl,
                                                    Value = _ipLookupInput.Value,
                                                    ValueChanged = v => _ipLookupInput.Value = v,
                                                },
                                            ],
                                        },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-card-foot",
                                    Children =
                                    [
                                        new Text(kernel is not null
                                            ? $"{codecText} · {kernel.ExecutablePath}"
                                            : T(locale, "settings.kernel.hintMissing"))
                                        {
                                            Class = "isles-field-hint",
                                        },
                                        new ArcButton
                                        {
                                            Variant = ButtonVariant.Primary,
                                            Size = ControlSize.Small,
                                            OnClick = evt => { _ = SaveSettingsAsync(); },
                                            Children = [new Text(T(locale, "settings.kernel.saveBtn"))],
                                        },
                                    ],
                                },
                            ],
                        },
                        new Div
                        {
                            Class = "isles-card",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-card-head",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-panel-title-wrap",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.storage.title")) { Class = "isles-panel-title" },
                                                new Text(T(locale, "settings.storage.desc")) { Class = "isles-panel-desc" },
                                            ],
                                        },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-card-body",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Class = "isles-kv-row",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.storage.dataDirKey")) { Class = "isles-kv-key" },
                                                new Text(_paths.DataDirectory) { Class = "isles-kv-val" },
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-kv-row",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.storage.desktopLicenseKey")) { Class = "isles-kv-key" },
                                                new Text(T(locale, "settings.storage.desktopLicenseVal")) { Class = "isles-kv-val" },
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-kv-row",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.storage.kernelLicenseKey")) { Class = "isles-kv-key" },
                                                new Text(T(locale, "settings.storage.kernelLicenseVal")) { Class = "isles-kv-val" },
                                            ],
                                        },
                                        new Div
                                        {
                                            Class = "isles-kv-row",
                                            Children =
                                            [
                                                new Text(T(locale, "settings.storage.widevineKey")) { Class = "isles-kv-key" },
                                                new Text(T(locale, "settings.storage.widevineVal")) { Class = "isles-kv-val" },
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建“创建浏览器环境”模态对话框（三段式顶栏/两列表单主体/底部操作条，统一控件高度与圆角）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <returns>
    /// 模态对话框节点。
    /// </returns>
    private ArcDialog BuildCreateProfileDialog(string locale)
    {
        var proxyOptions = new List<ArcSelectOption>
        {
            new(
                DirectProxyOptionValue,
                T(locale, "profiles.proxyDirect"),
                T(locale, "dialog.profile.proxyDirectDesc"),
                null,
                true),
        };
        foreach (var proxy in _proxyItems.Value)
        {
            proxyOptions.Add(new ArcSelectOption(
                proxy.Id.ToString("D"),
                $"{proxy.Name} ({proxy.Protocol.ToString().ToUpperInvariant()})",
                proxy.EndpointDisplay,
                null,
                true));
        }

        var bodyChildren = new List<Node>();
        var err = _profileDialogError.Value;
        if (!string.IsNullOrWhiteSpace(err))
        {
            bodyChildren.Add(new Text(err) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col-wide",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-field",
                            Children =
                            [
                                new Text(T(locale, "dialog.profile.nameLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = T(locale, "dialog.profile.namePlaceholder"),
                                    Value = _newProfileName.Value,
                                    ValueChanged = v => _newProfileName.Value = v,
                                },
                            ],
                        },
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-field",
                            Children =
                            [
                                new Text(T(locale, "dialog.profile.groupLabel")) { Class = "isles-field-label" },
                                new ArcInput
                                {
                                    Size = ControlSize.Medium,
                                    Placeholder = T(locale, "dialog.profile.groupPlaceholder"),
                                    Value = _newProfileGroup.Value,
                                    ValueChanged = v => _newProfileGroup.Value = v,
                                },
                            ],
                        },
                    ],
                },
            ],
        });

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(T(locale, "dialog.profile.proxyLabel")) { Class = "isles-field-label" },
                new ArcSelect
                {
                    Size = ControlSize.Medium,
                    Options = proxyOptions,
                    Value = _newProfileProxyId.Value,
                    ValueChanged = v => _newProfileProxyId.Value = v,
                    Placeholder = T(locale, "dialog.profile.proxyPlaceholder"),
                },
            ],
        });

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(T(locale, "dialog.profile.notesLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = T(locale, "dialog.profile.notesPlaceholder"),
                    Value = _newProfileNotes.Value,
                    ValueChanged = v => _newProfileNotes.Value = v,
                },
            ],
        });

        return new ArcDialog
        {
            Open = _showCreateProfileDialog.Value,
            OpenChanged = open => _showCreateProfileDialog.Value = open,
            Modal = true,
            Children =
            [
                new ArcDialogContent
                {
                    ShowCloseButton = false,
                    Class = "isles-dialog-card p-0 gap-0 max-w-[500px] overflow-hidden",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-dialog-head",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-dialog-head-text",
                                    Children =
                                    [
                                        new ArcDialogTitle { Children = [new Text(T(locale, "dialog.profile.title"))] },
                                        new ArcDialogDescription { Children = [new Text(T(locale, "dialog.profile.desc"))] },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-dialog-close-btn",
                                    OnClick = _ => _showCreateProfileDialog.Value = false,
                                    Children = [new Icon(ArcIcons.X) { Size = "16px" }],
                                },
                            ],
                        },
                        new Div { Class = "isles-dialog-body isles-form", Children = [.. bodyChildren] },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => _showCreateProfileDialog.Value = false,
                                    Children = [new Text(T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    OnClick = evt => { _ = CreateProfileAsync(); },
                                    Children = [new Text(T(locale, "dialog.profile.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建“添加上游代理”模态对话框（含实时连接串解析预览与可选自定义名称）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <returns>
    /// 模态对话框节点。
    /// </returns>
    private ArcDialog BuildCreateProxyDialog(string locale)
    {
        var rawInput = _newProxyRaw.Value;
        ProxyDraft? previewDraft = null;
        var hasPreview = !string.IsNullOrWhiteSpace(rawInput)
            && ProxyParser.TryParse(rawInput, out previewDraft, out _)
            && previewDraft is not null;

        var bodyChildren = new List<Node>();
        var err = _proxyDialogError.Value;
        if (!string.IsNullOrWhiteSpace(err))
        {
            bodyChildren.Add(new Text(err) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(T(locale, "dialog.proxy.inputLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = T(locale, "dialog.proxy.inputPlaceholder"),
                    Value = rawInput,
                    ValueChanged = v => _newProxyRaw.Value = v,
                },
                new Text(T(locale, "dialog.proxy.inputHint")) { Class = "isles-field-hint" },
            ],
        });

        if (hasPreview && previewDraft is not null)
        {
            var hasAuth = !string.IsNullOrWhiteSpace(previewDraft.Username) || !string.IsNullOrWhiteSpace(previewDraft.Password);
            bodyChildren.Add(new Div
            {
                Class = "isles-proxy-preview",
                Children =
                [
                    new ArcStatusDot
                    {
                        Tone = StatusDotTone.Success,
                        Label = Tf(locale, "dialog.proxy.previewValid", previewDraft.Protocol.ToString().ToUpperInvariant(), previewDraft.Host, previewDraft.Port),
                        ShowLabel = true,
                    },
                    new Text(hasAuth ? T(locale, "dialog.proxy.previewAuth") : T(locale, "dialog.proxy.previewNoAuth")) { Class = "isles-inline-tag" },
                ],
            });
        }
        else
        {
            bodyChildren.Add(new Div
            {
                Class = "isles-proxy-formats",
                Children =
                [
                    new Text(T(locale, "dialog.proxy.formatsLabel")) { Class = "isles-field-hint" },
                    new Text("socks5://user:pass@host:port") { Class = "isles-format-chip" },
                    new Text("http://host:port") { Class = "isles-format-chip" },
                    new Text("host:port:user:pass") { Class = "isles-format-chip" },
                ],
            });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(T(locale, "dialog.proxy.nameLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = T(locale, "dialog.proxy.namePlaceholder"),
                    Value = _newProxyName.Value,
                    ValueChanged = v => _newProxyName.Value = v,
                },
            ],
        });

        return new ArcDialog
        {
            Open = _showCreateProxyDialog.Value,
            OpenChanged = open => _showCreateProxyDialog.Value = open,
            Modal = true,
            Children =
            [
                new ArcDialogContent
                {
                    ShowCloseButton = false,
                    Class = "isles-dialog-card p-0 gap-0 max-w-[500px] overflow-hidden",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-dialog-head",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-dialog-head-text",
                                    Children =
                                    [
                                        new ArcDialogTitle { Children = [new Text(T(locale, "dialog.proxy.title"))] },
                                        new ArcDialogDescription { Children = [new Text(T(locale, "dialog.proxy.desc"))] },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-dialog-close-btn",
                                    OnClick = _ => _showCreateProxyDialog.Value = false,
                                    Children = [new Icon(ArcIcons.X) { Size = "16px" }],
                                },
                            ],
                        },
                        new Div { Class = "isles-dialog-body isles-form", Children = [.. bodyChildren] },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => _showCreateProxyDialog.Value = false,
                                    Children = [new Text(T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    OnClick = evt => { _ = CreateProxyAsync(); },
                                    Children = [new Text(T(locale, "dialog.proxy.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建“批量导入代理”模态对话框（支持多行代理实时统计与首条错误预览）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <returns>
    /// 模态对话框节点。
    /// </returns>
    private ArcDialog BuildBatchProxyDialog(string locale)
    {
        var raw = _batchProxyRaw.Value;
        var parsed = BatchProxyParser.ParseLines(raw);
        var busy = _batchProxyBusy.Value;

        var bodyChildren = new List<Node>();
        var err = _batchProxyError.Value;
        if (!string.IsNullOrWhiteSpace(err))
        {
            bodyChildren.Add(new Text(err) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(T(locale, "dialog.batchProxy.inputLabel")) { Class = "isles-field-label" },
                new ArcTextarea
                {
                    Rows = 7,
                    Placeholder = T(locale, "dialog.batchProxy.inputPlaceholder"),
                    Value = raw,
                    ValueChanged = v => _batchProxyRaw.Value = v,
                },
            ],
        });

        if (parsed.ValidDrafts.Count > 0 || parsed.Errors.Count > 0)
        {
            var previewChildren = new List<Node>
            {
                new ArcStatusDot
                {
                    Tone = parsed.ValidDrafts.Count > 0 ? StatusDotTone.Success : StatusDotTone.Warning,
                    Label = Tf(locale, "dialog.batchProxy.previewSummary", parsed.ValidDrafts.Count),
                    ShowLabel = true,
                },
            };

            if (parsed.Errors.Count > 0)
            {
                previewChildren.Add(new Text(Tf(locale, "dialog.batchProxy.previewErrors", parsed.Errors.Count)) { Class = "isles-inline-tag" });
            }

            bodyChildren.Add(new Div { Class = "isles-proxy-preview", Children = [.. previewChildren] });

            if (parsed.Errors.Count > 0)
            {
                var first = parsed.Errors[0];
                bodyChildren.Add(new Text(Tf(locale, "dialog.batchProxy.firstError", first.LineNumber, first.RawLine)) { Class = "isles-batch-error-line" });
            }
        }

        return new ArcDialog
        {
            Open = _showBatchProxyDialog.Value,
            OpenChanged = open => _showBatchProxyDialog.Value = open,
            Modal = true,
            Children =
            [
                new ArcDialogContent
                {
                    ShowCloseButton = false,
                    Class = "isles-dialog-card p-0 gap-0 max-w-[500px] overflow-hidden",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-dialog-head",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-dialog-head-text",
                                    Children =
                                    [
                                        new ArcDialogTitle { Children = [new Text(T(locale, "dialog.batchProxy.title"))] },
                                        new ArcDialogDescription { Children = [new Text(T(locale, "dialog.batchProxy.desc"))] },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-dialog-close-btn",
                                    OnClick = _ => _showBatchProxyDialog.Value = false,
                                    Children = [new Icon(ArcIcons.X) { Size = "16px" }],
                                },
                            ],
                        },
                        new Div { Class = "isles-dialog-body isles-form", Children = [.. bodyChildren] },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => _showBatchProxyDialog.Value = false,
                                    Children = [new Text(T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = busy || parsed.ValidDrafts.Count == 0,
                                    OnClick = evt => { _ = ImportBatchProxiesAsync(); },
                                    Children = [new Text(T(locale, "dialog.batchProxy.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 构建“加密备份与恢复”模态对话框（支持导出口令加密 <c>.islesbackup</c> 归档或从备份包跨机恢复）。
    /// </summary>
    /// <param name="locale">
    /// 当前生效的界面语言代码。
    /// </param>
    /// <returns>
    /// 模态对话框节点。
    /// </returns>
    private ArcDialog BuildBackupDialog(string locale)
    {
        var importMode = _backupImportMode.Value;
        var includePasswords = _backupIncludePasswords.Value;
        var busy = _backupBusy.Value;

        var bodyChildren = new List<Node>();
        var err = _backupDialogError.Value;
        if (!string.IsNullOrWhiteSpace(err))
        {
            bodyChildren.Add(new Text(err) { Class = "isles-dialog-error" });
        }

        bodyChildren.Add(new Div
        {
            Class = "isles-segmented",
            Children =
            [
                new Div
                {
                    Class = !importMode ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                    OnClick = _ =>
                    {
                        _backupImportMode.Value = false;
                        _backupDialogError.Value = null;
                    },
                    Children =
                    [
                        new Icon(ArcIcons.Download) { Size = "13px" },
                        new Text(T(locale, "dialog.backup.tabExport")),
                    ],
                },
                new Div
                {
                    Class = importMode ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                    OnClick = _ =>
                    {
                        _backupImportMode.Value = true;
                        _backupDialogError.Value = null;
                    },
                    Children =
                    [
                        new Icon(ArcIcons.Upload) { Size = "13px" },
                        new Text(T(locale, "dialog.backup.tabImport")),
                    ],
                },
            ],
        });

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(T(locale, importMode ? "dialog.backup.pathLabelImport" : "dialog.backup.pathLabelExport")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = T(locale, "dialog.backup.pathPlaceholder"),
                    Value = _backupFilePath.Value,
                    ValueChanged = v => _backupFilePath.Value = v,
                },
            ],
        });

        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(T(locale, "dialog.backup.passphraseLabel")) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    InputType = "password",
                    Placeholder = T(locale, "dialog.backup.passphrasePlaceholder"),
                    Value = _backupPassphrase.Value,
                    ValueChanged = v => _backupPassphrase.Value = v,
                },
            ],
        });

        if (!importMode)
        {
            bodyChildren.Add(new Div
            {
                Class = "isles-field",
                Children =
                [
                    new Text(T(locale, "dialog.backup.includeSecretsLabel")) { Class = "isles-field-label" },
                    new Div
                    {
                        Class = "isles-segmented",
                        Children =
                        [
                            new Div
                            {
                                Class = includePasswords ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                OnClick = _ => _backupIncludePasswords.Value = true,
                                Children = [new Text(T(locale, "dialog.backup.includeSecretsOn"))],
                            },
                            new Div
                            {
                                Class = !includePasswords ? "isles-seg-item isles-seg-item-active" : "isles-seg-item",
                                OnClick = _ => _backupIncludePasswords.Value = false,
                                Children = [new Text(T(locale, "dialog.backup.includeSecretsOff"))],
                            },
                        ],
                    },
                ],
            });
        }

        bodyChildren.Add(new Text(T(locale, importMode ? "dialog.backup.hintImport" : "dialog.backup.hintExport")) { Class = "isles-field-hint" });

        return new ArcDialog
        {
            Open = _showBackupDialog.Value,
            OpenChanged = open => _showBackupDialog.Value = open,
            Modal = true,
            Children =
            [
                new ArcDialogContent
                {
                    ShowCloseButton = false,
                    Class = "isles-dialog-card p-0 gap-0 max-w-[500px] overflow-hidden",
                    Children =
                    [
                        new Div
                        {
                            Class = "isles-dialog-head",
                            Children =
                            [
                                new Div
                                {
                                    Class = "isles-dialog-head-text",
                                    Children =
                                    [
                                        new ArcDialogTitle { Children = [new Text(T(locale, "dialog.backup.title"))] },
                                        new ArcDialogDescription { Children = [new Text(T(locale, "dialog.backup.desc"))] },
                                    ],
                                },
                                new Div
                                {
                                    Class = "isles-dialog-close-btn",
                                    OnClick = _ => _showBackupDialog.Value = false,
                                    Children = [new Icon(ArcIcons.X) { Size = "16px" }],
                                },
                            ],
                        },
                        new Div { Class = "isles-dialog-body isles-form", Children = [.. bodyChildren] },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    OnClick = _ => _showBackupDialog.Value = false,
                                    Children = [new Text(T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = evt => { _ = ExecuteBackupActionAsync(); },
                                    Children = [new Text(T(locale, importMode ? "dialog.backup.submitImport" : "dialog.backup.submitExport"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>
    /// 重置创建环境表单并打开模态对话框。
    /// </summary>
    private void OpenCreateProfileDialog()
    {
        Reactive.Batch(() =>
        {
            _newProfileName.Value = string.Empty;
            _newProfileGroup.Value = string.Empty;
            _newProfileProxyId.Value = DirectProxyOptionValue;
            _newProfileNotes.Value = string.Empty;
            _profileDialogError.Value = null;
            _showCreateProfileDialog.Value = true;
        });
    }

    /// <summary>
    /// 重置添加代理表单并打开模态对话框。
    /// </summary>
    private void OpenCreateProxyDialog()
    {
        Reactive.Batch(() =>
        {
            _newProxyRaw.Value = string.Empty;
            _newProxyName.Value = string.Empty;
            _proxyDialogError.Value = null;
            _showCreateProxyDialog.Value = true;
        });
    }

    /// <summary>
    /// 重置批量代理导入表单并打开模态对话框。
    /// </summary>
    private void OpenBatchProxyDialog()
    {
        Reactive.Batch(() =>
        {
            _batchProxyRaw.Value = string.Empty;
            _batchProxyError.Value = null;
            _batchProxyBusy.Value = false;
            _showBatchProxyDialog.Value = true;
        });
    }

    /// <summary>
    /// 初始化默认备份路径并打开加密备份/恢复模态对话框。
    /// </summary>
    private void OpenBackupDialog()
    {
        var defaultPath = Path.Combine(
            _paths.DataDirectory,
            "backups",
            $"isles-backup-{DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.islesbackup");

        Reactive.Batch(() =>
        {
            _backupImportMode.Value = false;
            _backupFilePath.Value = defaultPath;
            _backupPassphrase.Value = string.Empty;
            _backupIncludePasswords.Value = true;
            _backupDialogError.Value = null;
            _backupBusy.Value = false;
            _showBackupDialog.Value = true;
        });
    }

    /// <summary>
    /// 异步加载初始设置、环境列表、代理池和本机内核信息，并切回 UI 线程刷新状态。
    /// </summary>
    /// <param name="cancellationToken">
    /// 组件生命周期取消令牌。
    /// </param>
    /// <returns>
    /// 加载完成后的异步任务。
    /// </returns>
    private async Task LoadInitialDataAsync(CancellationToken cancellationToken)
    {
        try
        {
            var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            var profiles = await _profiles.ListAsync(cancellationToken).ConfigureAwait(false);
            var proxies = await _proxies.ListAsync(cancellationToken).ConfigureAwait(false);
            var kernel = _kernelLocator.Locate(settings.KernelPath);

            RunOnUi(() =>
            {
                if (cancellationToken.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _kernelPathInput.Value = settings.KernelPath ?? string.Empty;
                    _ipLookupInput.Value = settings.IpLookupUrl;
                    _darkTheme.Value = settings.PreferDarkTheme;
                    _languagePreference.Value = AppLocalizer.NormalizePreference(settings.Language);
                    _profileItems.Value = profiles;
                    _proxyItems.Value = proxies;
                    _kernelInfo.Value = kernel;
                });
            });
        }
        catch (OperationCanceledException)
        {
            // 视图在初始加载完成前已卸载。
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Notify(AlertTone.Danger, Tf(ActiveLocale, "error.loadFailed", ex.Message));
        }
    }

    /// <summary>
    /// 重新从本地 SQLite 刷新环境与代理列表。
    /// </summary>
    /// <returns>
    /// 刷新完成后的异步任务。
    /// </returns>
    private async Task RefreshListsAsync()
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            var profiles = await _profiles.ListAsync(ct).ConfigureAwait(false);
            var proxies = await _proxies.ListAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = profiles;
                    _proxyItems.Value = proxies;
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Notify(AlertTone.Danger, Tf(ActiveLocale, "error.refreshFailed", ex.Message));
        }
    }

    /// <summary>
    /// 根据弹窗输入创建新的浏览器环境并刷新列表。
    /// </summary>
    /// <returns>
    /// 创建并刷新完成后的异步任务。
    /// </returns>
    private async Task CreateProfileAsync()
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        var rawName = _newProfileName.Peek();
        if (string.IsNullOrWhiteSpace(rawName))
        {
            _profileDialogError.Value = T(ActiveLocale, "dialog.profile.errNameRequired");
            return;
        }

        try
        {
            var selectedProxy = _newProfileProxyId.Peek();
            Guid? proxyId = Guid.TryParse(selectedProxy, out var parsedId) ? parsedId : null;
            var draft = new ProfileDraft(rawName, _newProfileGroup.Peek(), proxyId, _newProfileNotes.Peek());
            var created = await _profiles.CreateAsync(draft, ct).ConfigureAwait(false);
            var updated = await _profiles.ListAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _showCreateProfileDialog.Value = false;
                    _profileDialogError.Value = null;
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = Tf(ActiveLocale, "profiles.created", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _profileDialogError.Value = ex.Message;
                }
            });
        }
    }

    /// <summary>
    /// 删除指定浏览器环境并刷新列表。
    /// </summary>
    /// <param name="id">
    /// 要删除的环境唯一标识。
    /// </param>
    /// <param name="name">
    /// 环境显示名，用于操作反馈提示。
    /// </param>
    /// <returns>
    /// 删除完成后的异步任务。
    /// </returns>
    private async Task DeleteProfileAsync(Guid id, string name)
    {
        if (_launcher.IsRunning(id))
        {
            Notify(AlertTone.Warning, Tf(ActiveLocale, "profiles.deleteWhileRunning", name));
            return;
        }

        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            await _profiles.DeleteAsync(id, ct).ConfigureAwait(false);
            var updated = await _profiles.ListAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = Tf(ActiveLocale, "profiles.deleted", name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 解析代理弹窗输入并写入本地 SQLite 代理池（若填写了自定义名称则覆盖默认名称）。
    /// </summary>
    /// <returns>
    /// 添加并刷新完成后的异步任务。
    /// </returns>
    private async Task CreateProxyAsync()
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        if (!ProxyParser.TryParse(_newProxyRaw.Peek(), out var draft, out var error) || draft is null)
        {
            var locale = ActiveLocale;
            _proxyDialogError.Value = locale.Equals(AppLocalizer.EnUsCode, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(error)
                ? error
                : T(locale, "dialog.proxy.errInvalid");
            return;
        }

        var customName = _newProxyName.Peek().Trim();
        if (!string.IsNullOrEmpty(customName))
        {
            draft = draft with { Name = customName };
        }

        try
        {
            var created = await _proxies.CreateAsync(draft, ct).ConfigureAwait(false);
            var updated = await _proxies.ListAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _showCreateProxyDialog.Value = false;
                    _proxyDialogError.Value = null;
                    _proxyItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = Tf(ActiveLocale, "proxies.created", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or CryptographicException or PlatformNotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _proxyDialogError.Value = ex.Message;
                }
            });
        }
    }

    /// <summary>
    /// 删除指定代理并同时刷新代理池与环境列表（反映外键解绑后的状态）。
    /// </summary>
    /// <param name="id">
    /// 要删除的代理唯一标识。
    /// </param>
    /// <param name="name">
    /// 代理显示名，用于操作反馈提示。
    /// </param>
    /// <returns>
    /// 删除完成后的异步任务。
    /// </returns>
    private async Task DeleteProxyAsync(Guid id, string name)
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            await _proxies.DeleteAsync(id, ct).ConfigureAwait(false);
            var updatedProxies = await _proxies.ListAsync(ct).ConfigureAwait(false);
            var updatedProfiles = await _profiles.ListAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _proxyItems.Value = updatedProxies;
                    _profileItems.Value = updatedProfiles;
                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = Tf(ActiveLocale, "proxies.deleted", name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 通过原子读改写保存内核路径与出口查询地址（不覆盖并发切换的主题或语言偏好），并立即重新探测可用内核。
    /// </summary>
    /// <returns>
    /// 保存与探测完成后的异步任务。
    /// </returns>
    private async Task SaveSettingsAsync()
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            var kernelPath = _kernelPathInput.Peek();
            var ipLookupUrl = _ipLookupInput.Peek();
            var saved = await _settingsStore.UpdateAsync(
                existing => existing with
                {
                    KernelPath = kernelPath,
                    IpLookupUrl = ipLookupUrl,
                },
                ct).ConfigureAwait(false);
            var detected = _kernelLocator.Locate(saved.KernelPath);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                var locale = ActiveLocale;
                Reactive.Batch(() =>
                {
                    _kernelInfo.Value = detected;
                    _statusTone.Value = detected is not null ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = detected is not null
                        ? Tf(locale, "settings.kernel.savedFound", detected.Version, LocalizeKernelSource(locale, detected.SourceLabel))
                        : T(locale, "settings.kernel.savedMissing");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(AlertTone.Danger, Tf(ActiveLocale, "error.saveSettingsFailed", ex.Message));
        }
    }

    /// <summary>
    /// 响应浅/深色主题切换，实时应用统一 Arc 主题、同步原生标题栏外观并异步落盘。
    /// </summary>
    /// <param name="isDark">
    /// 切换后的深色主题状态。
    /// </param>
    private void OnThemeToggled(bool isDark)
    {
        if (_darkTheme.Peek() == isDark)
        {
            return;
        }

        _darkTheme.Value = isDark;
        ArcTheme.Apply(t => AppTheme.Configure(t, isDark));
        Root?.Host?.Window?.SetTheme(isDark ? AwAUI.Platform.WindowTheme.Dark : AwAUI.Platform.WindowTheme.Light);
        _ = PersistThemeAsync(isDark);
    }

    /// <summary>
    /// 响应界面语言切换，立即重绘界面并异步原子落盘到本机配置。
    /// </summary>
    /// <param name="preference">
    /// 目标语言偏好（<c>auto</c> 或内置语言代码）。
    /// </param>
    private void OnLanguageChanged(string preference)
    {
        var normalized = AppLocalizer.NormalizePreference(preference);
        if (_languagePreference.Peek().Equals(normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _languagePreference.Value = normalized;
        _ = PersistLanguageAsync(normalized);
    }

    /// <summary>
    /// 通过原子读改写将主题偏好持久化到本机 <c>settings.json</c>（不覆盖并发保存的其他设置字段）。
    /// </summary>
    /// <param name="isDark">
    /// 要保存的深色主题标记。
    /// </param>
    /// <returns>
    /// 持久化完成后的异步任务。
    /// </returns>
    private async Task PersistThemeAsync(bool isDark)
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            await _settingsStore.UpdateAsync(
                current => current with { PreferDarkTheme = isDark },
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 磁盘写失败或权限不足时保持界面主题响应不崩溃。
        }
    }

    /// <summary>
    /// 通过原子读改写将界面语言偏好持久化到本机 <c>settings.json</c>（不覆盖并发保存的其他设置字段）。
    /// </summary>
    /// <param name="languagePreference">
    /// 归一化后的语言偏好值。
    /// </param>
    /// <returns>
    /// 持久化完成后的异步任务。
    /// </returns>
    private async Task PersistLanguageAsync(string languagePreference)
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            await _settingsStore.UpdateAsync(
                current => current with { Language = languagePreference },
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 磁盘写失败或权限不足时保持界面语言切换响应不崩溃。
        }
    }

    /// <summary>
    /// 批量解析并导入多行代理至本地 SQLite 代理池。
    /// </summary>
    /// <returns>
    /// 批量导入并刷新完成后的异步任务。
    /// </returns>
    private async Task ImportBatchProxiesAsync()
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        var raw = _batchProxyRaw.Peek();
        var preview = BatchProxyParser.ParseLines(raw);
        if (preview.ValidDrafts.Count == 0)
        {
            _batchProxyError.Value = T(ActiveLocale, "dialog.batchProxy.errEmpty");
            return;
        }

        _batchProxyBusy.Value = true;
        _batchProxyError.Value = null;
        try
        {
            var outcome = await _transferService.ImportProxiesFromTextAsync(raw, ct).ConfigureAwait(false);
            var updatedProxies = await _proxies.ListAsync(ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                var locale = ActiveLocale;
                Reactive.Batch(() =>
                {
                    _batchProxyBusy.Value = false;
                    _showBatchProxyDialog.Value = false;
                    _batchProxyError.Value = null;
                    _proxyItems.Value = updatedProxies;
                    _statusTone.Value = outcome.Errors.Count == 0 ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = outcome.Errors.Count == 0
                        ? Tf(locale, "proxies.batchImported", outcome.ImportedCount)
                        : Tf(locale, "proxies.batchImportedPartial", outcome.ImportedCount, outcome.Errors.Count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or PlatformNotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _batchProxyBusy.Value = false;
                    _batchProxyError.Value = ex.Message;
                }
            });
        }
    }

    /// <summary>
    /// 执行工作区加密导出或从 <c>.islesbackup</c> 密文包解密恢复。
    /// </summary>
    /// <returns>
    /// 导出或导入完成后的异步任务。
    /// </returns>
    private async Task ExecuteBackupActionAsync()
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        var locale = ActiveLocale;
        var importMode = _backupImportMode.Peek();
        var filePath = _backupFilePath.Peek().Trim();
        var passphrase = _backupPassphrase.Peek();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _backupDialogError.Value = T(locale, "dialog.backup.errPathRequired");
            return;
        }

        if (string.IsNullOrEmpty(passphrase) || (!importMode && passphrase.Length < BackupArchiveCrypto.MinimumPassphraseLength))
        {
            _backupDialogError.Value = T(locale, "dialog.backup.errPassphraseShort");
            return;
        }

        _backupBusy.Value = true;
        _backupDialogError.Value = null;
        try
        {
            if (!importMode)
            {
                var includePasswords = _backupIncludePasswords.Peek();
                var archiveJson = await _transferService.ExportEncryptedBackupAsync(passphrase, includePasswords, ct).ConfigureAwait(false);
                var parentDir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                await File.WriteAllTextAsync(filePath, archiveJson, ct).ConfigureAwait(false);
                var profileCount = _profileItems.Peek().Count;
                var proxyCount = _proxyItems.Peek().Count;
                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested || !IsMounted)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _backupBusy.Value = false;
                        _backupPassphrase.Value = string.Empty;
                        _showBackupDialog.Value = false;
                        _statusTone.Value = AlertTone.Success;
                        _statusMessage.Value = Tf(ActiveLocale, "backup.exported", profileCount, proxyCount, filePath);
                    });
                });
            }
            else
            {
                if (!File.Exists(filePath))
                {
                    RunOnUi(() =>
                    {
                        if (IsMounted)
                        {
                            _backupBusy.Value = false;
                            _backupDialogError.Value = T(ActiveLocale, "dialog.backup.errFileNotFound");
                        }
                    });
                    return;
                }

                var archiveJson = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
                var result = await _transferService.ImportEncryptedBackupAsync(archiveJson, passphrase, ct).ConfigureAwait(false);
                var updatedProfiles = await _profiles.ListAsync(ct).ConfigureAwait(false);
                var updatedProxies = await _proxies.ListAsync(ct).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested || !IsMounted)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _backupBusy.Value = false;
                        _backupPassphrase.Value = string.Empty;
                        _showBackupDialog.Value = false;
                        _profileItems.Value = updatedProfiles;
                        _proxyItems.Value = updatedProxies;
                        _statusTone.Value = AlertTone.Success;
                        _statusMessage.Value = Tf(ActiveLocale, "backup.imported", result.ImportedProfiles, result.ImportedProxies);
                    });
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _backupBusy.Value = false;
                    _backupDialogError.Value = T(ActiveLocale, "dialog.backup.errDecryptFailed");
                }
            });
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or PlatformNotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _backupBusy.Value = false;
                    _backupDialogError.Value = ex.Message;
                }
            });
        }
    }

    /// <summary>
    /// 启动指定环境并直接打开本机离线指纹自检页（若环境已在运行则提示可直接粘贴打开的自检地址）。
    /// </summary>
    /// <param name="profile">
    /// 待自检的浏览器环境元数据。
    /// </param>
    /// <returns>
    /// 自检启动流程完成后的异步任务。
    /// </returns>
    private async Task LaunchProfileCheckupAsync(BrowserProfile profile)
    {
        var locale = ActiveLocale;
        var checkupUrl = _checkupServer.GetCheckupUrl(locale, profile.Name, _darkTheme.Peek());
        if (_launcher.IsRunning(profile.Id))
        {
            Notify(AlertTone.Info, Tf(locale, "profiles.checkupAlreadyRunning", profile.Name, checkupUrl));
            return;
        }

        await LaunchProfileAsync(profile, checkupUrl).ConfigureAwait(false);
    }

    /// <summary>
    /// 启动指定隔离浏览器环境（自动拉起本地代理中继、生成合规人格并通过匿名管道启动内核）。
    /// </summary>
    /// <param name="profile">
    /// 待启动的环境元数据。
    /// </param>
    /// <param name="initialUrl">
    /// 可选启动后立即打开的初始页面地址（例如本地回环离线指纹自检页）。
    /// </param>
    /// <returns>
    /// 启动流程完成后的异步任务。
    /// </returns>
    private async Task LaunchProfileAsync(BrowserProfile profile, string? initialUrl = null)
    {
        var kernel = _kernelInfo.Peek();
        if (kernel is null)
        {
            Notify(AlertTone.Warning, T(ActiveLocale, "profiles.launch.noKernel"));
            return;
        }

        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        SetLaunchingState(profile.Id, true);
        try
        {
            var settings = await _settingsStore.LoadAsync(ct).ConfigureAwait(false);
            var result = await _launcher.LaunchAsync(profile, kernel, settings, initialUrl, ct).ConfigureAwait(false);
            var locale = ActiveLocale;
            if (result.Succeeded && result.Session is not null)
            {
                var successMsg = string.IsNullOrWhiteSpace(initialUrl)
                    ? Tf(locale, "profiles.launched", profile.Name, result.Session.ProcessId, result.Session.Timezone)
                    : Tf(locale, "profiles.checkupLaunched", profile.Name, result.Session.ProcessId);
                Notify(AlertTone.Success, successMsg);
            }
            else if (result.ExitCode == KernelSwitches.ConfigRejectedExitCode)
            {
                Notify(AlertTone.Danger, T(locale, "profiles.launch.configRejected"));
            }
            else
            {
                Notify(AlertTone.Danger, Tf(locale, "profiles.launch.failed", profile.Name, result.ErrorMessage ?? "Unknown error"));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(AlertTone.Danger, Tf(ActiveLocale, "profiles.launch.failed", profile.Name, ex.Message));
        }
        finally
        {
            SetLaunchingState(profile.Id, false);
        }
    }

    /// <summary>
    /// 停止运行中的浏览器环境并释放对应的本地代理中继端口。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="profileName">
    /// 环境显示名称。
    /// </param>
    /// <returns>
    /// 停止完成后的异步任务。
    /// </returns>
    private async Task StopProfileAsync(Guid profileId, string profileName)
    {
        var ct = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            if (await _launcher.StopAsync(profileId, ct).ConfigureAwait(false))
            {
                Notify(AlertTone.Info, Tf(ActiveLocale, "profiles.stopped", profileName));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>
    /// 响应后台启动器会话变化事件，在 UI 线程同步最新的运行态环境字典。
    /// </summary>
    /// <param name="sender">
    /// 事件源。
    /// </param>
    /// <param name="e">
    /// 事件参数。
    /// </param>
    private void OnLauncherSessionsChanged(object? sender, EventArgs e)
    {
        var snapshot = _launcher.GetRunningSessions();
        RunOnUi(() =>
        {
            if (IsMounted)
            {
                _runningSessions.Value = snapshot;
            }
        });
    }

    /// <summary>
    /// 更新指定环境是否处于“正在启动中”的 UI 按钮防重入集合。
    /// </summary>
    /// <param name="profileId">
    /// 环境唯一标识。
    /// </param>
    /// <param name="isLaunching">
    /// 为 <see langword="true"/> 时加入集合，否则移出。
    /// </param>
    private void SetLaunchingState(Guid profileId, bool isLaunching)
    {
        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            var next = new HashSet<Guid>(_launchingIds.Peek());
            if (isLaunching)
            {
                next.Add(profileId);
            }
            else
            {
                next.Remove(profileId);
            }

            _launchingIds.Value = next;
        });
    }

    /// <summary>
    /// 最小化主窗口。
    /// </summary>
    private void OnMinimizeWindow()
    {
        Root?.Host?.Window?.SetWindowState(AwAUI.Platform.WindowState.Minimized);
    }

    /// <summary>
    /// 切换主窗口的最大化与还原状态并同步按钮图标。
    /// </summary>
    private void OnToggleMaximizeWindow()
    {
        var window = Root?.Host?.Window;
        if (window is null)
        {
            return;
        }

        var nextMaximized = window.WindowState != AwAUI.Platform.WindowState.Maximized;
        window.SetWindowState(nextMaximized ? AwAUI.Platform.WindowState.Maximized : AwAUI.Platform.WindowState.Normal);
        _isMaximized.Value = nextMaximized;
    }

    /// <summary>
    /// 关闭主窗口并退出桌面客户端。
    /// </summary>
    private void OnCloseWindow()
    {
        Root?.Host?.Window?.Close();
    }

    /// <summary>
    /// 在工作区顶部展示一条可关闭的状态提示条。
    /// </summary>
    /// <param name="tone">
    /// 提示级别（信息、成功、警告或错误）。
    /// </param>
    /// <param name="message">
    /// 展示给用户的提示文本。
    /// </param>
    private void Notify(AlertTone tone, string message)
    {
        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            Reactive.Batch(() =>
            {
                _statusTone.Value = tone;
                _statusMessage.Value = message;
            });
        });
    }

    /// <summary>
    /// 确保状态写入在 AwAUI 宿主 UI 线程上执行，避免后台异步回调引发跨线程竞争。
    /// </summary>
    /// <param name="action">
    /// 待在 UI 线程执行的回调。
    /// </param>
    private void RunOnUi(Action action)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.Post(action);
        }
    }
}

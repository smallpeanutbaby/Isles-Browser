using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// <see cref="MainShellView"/> 的批量操作、代理测速、窗口平铺/受控 CDP 多窗口同步以及设置持久化分部实现。
/// </summary>
public sealed partial class MainShellView
{
    /// <summary>切换单个环境行的多选勾选状态。</summary>
    /// <param name="profileId">环境标识。</param>
    private void ToggleSelectProfile(Guid profileId)
    {
        var next = new HashSet<Guid>(_selectedProfileIds.Peek());
        if (!next.Add(profileId))
        {
            next.Remove(profileId);
        }

        _selectedProfileIds.Value = next;
    }

    /// <summary>全选或取消全选当前筛选结果中的所有环境行。</summary>
    /// <param name="filteredIds">当前筛选视图的环境标识列表。</param>
    private void ToggleSelectAllProfiles(IReadOnlyList<Guid> filteredIds)
    {
        var current = _selectedProfileIds.Peek();
        var allSelected = filteredIds.Count > 0 && filteredIds.All(current.Contains);
        var next = new HashSet<Guid>(current);
        if (allSelected)
        {
            foreach (var id in filteredIds)
            {
                next.Remove(id);
            }
        }
        else
        {
            foreach (var id in filteredIds)
            {
                next.Add(id);
            }
        }

        _selectedProfileIds.Value = next;
    }

    /// <summary>清空当前全部多选勾选状态。</summary>
    private void ClearProfileSelection() => _selectedProfileIds.Value = new HashSet<Guid>();

    /// <summary>
    /// 按与环境列表相同的分组筛选与搜索规则，计算“当前列表可见且已勾选”的环境标识集合，
    /// 剔除已被删除或被筛选隐藏的勾选项，保证批量操作与“已选 N 项”只针对用户眼前看得到的行。
    /// </summary>
    /// <param name="profiles">全部环境列表。</param>
    /// <param name="proxies">全部代理列表（供按代理名称搜索）。</param>
    /// <param name="selectedGroupKey">当前分组筛选键值。</param>
    /// <param name="searchQuery">当前搜索框文本。</param>
    /// <param name="selectedIds">原始勾选集合。</param>
    /// <returns>可见且已勾选的环境标识集合。</returns>
    internal static HashSet<Guid> ComputeVisibleProfileSelection(
        IReadOnlyList<BrowserProfile> profiles,
        IReadOnlyList<ProxyServer> proxies,
        string? selectedGroupKey,
        string? searchQuery,
        IReadOnlySet<Guid> selectedIds)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(proxies);
        ArgumentNullException.ThrowIfNull(selectedIds);
        var visibleSelected = new HashSet<Guid>();
        if (selectedIds.Count == 0)
        {
            return visibleSelected;
        }

        var proxyLookup = proxies.ToDictionary(p => p.Id);
        var effectiveGroupKey = ProfileGroupFilter.CoerceSelection(selectedGroupKey, profiles);
        foreach (var profile in ProfileGroupFilter.Apply(profiles, proxyLookup, effectiveGroupKey, searchQuery))
        {
            if (selectedIds.Contains(profile.Id))
            {
                visibleSelected.Add(profile.Id);
            }
        }

        return visibleSelected;
    }

    /// <summary>返回当前列表可见且已勾选的环境标识列表（批量操作的唯一取数入口）。</summary>
    /// <returns>可见且已勾选的环境标识列表。</returns>
    private List<Guid> GetVisibleSelectedProfileIds() =>
        ComputeVisibleProfileSelection(
            _profileItems.Peek(),
            _proxyItems.Peek(),
            _selectedProfileGroup.Peek(),
            _profileSearch.Peek(),
            _selectedProfileIds.Peek()).ToList();

    /// <summary>切换分组筛选或搜索后，丢弃已被隐藏的勾选项，避免它们在之后被批量操作误伤或重新出现。</summary>
    private void PruneProfileSelectionToVisible()
    {
        var current = _selectedProfileIds.Peek();
        if (current.Count == 0)
        {
            return;
        }

        var visible = ComputeVisibleProfileSelection(
            _profileItems.Peek(),
            _proxyItems.Peek(),
            _selectedProfileGroup.Peek(),
            _profileSearch.Peek(),
            current);
        if (visible.Count != current.Count)
        {
            _selectedProfileIds.Value = visible;
        }
    }

    /// <summary>为当前可见勾选项打开批量永久删除二次确认弹窗（按此刻勾选快照锁定删除目标）。</summary>
    private void RequestBulkDeleteSelected()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = GetVisibleSelectedProfileIds().ToHashSet();
        if (ids.Count == 0)
        {
            return;
        }

        _pendingBulkDeleteProfiles.Value = _profileItems.Peek()
            .Where(p => ids.Contains(p.Id))
            .Select(p => (p.Id, p.Name))
            .ToList();
    }

    /// <summary>批量错峰启动已选中的全部未运行浏览器环境。</summary>
    /// <returns>批量启动完成后的异步任务。</returns>
    private async Task BulkLaunchSelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var kernel = _kernelInfo.Peek();
        if (kernel is null)
        {
            Notify(AlertTone.Warning, ShellLocalization.T(ActiveLocale, "profiles.launch.noKernel"));
            return;
        }

        var selectedSet = GetVisibleSelectedProfileIds().ToHashSet();
        var targets = _profileItems.Peek().Where(p => selectedSet.Contains(p.Id)).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (succeeded, failed, skipped, warned) = await _controller.BulkLaunchProfilesAsync(targets, kernel, 400, ct).ConfigureAwait(false);
            var message = ShellLocalization.Tf(ActiveLocale, "profiles.bulk.launched", succeeded, failed, skipped);
            Notify(
                failed == 0 && warned == 0 ? AlertTone.Success : AlertTone.Warning,
                warned == 0 ? message : ShellLocalization.Tf(ActiveLocale, "profiles.bulk.launchedEgressGap", message, warned));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>批量停止已选中的全部运行中浏览器环境。</summary>
    /// <returns>批量停止完成后的异步任务。</returns>
    private async Task BulkStopSelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = GetVisibleSelectedProfileIds();
        if (ids.Count == 0)
        {
            return;
        }

        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (stopped, failed) = await _controller.BulkStopProfilesAsync(ids, ct).ConfigureAwait(false);
            Notify(
                failed == 0 ? AlertTone.Info : AlertTone.Warning,
                ShellLocalization.Tf(ActiveLocale, "profiles.bulk.stopped", stopped, failed));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>批量将已选中的环境原子换绑为指定上游代理（或切回直连）。</summary>
    /// <returns>更新完成后的异步任务。</returns>
    private async Task BulkApplyProxySelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = GetVisibleSelectedProfileIds();
        if (ids.Count == 0)
        {
            return;
        }

        var selectedProxy = _bulkProxySelection.Peek();
        Guid? proxyId = Guid.TryParse(selectedProxy, out var parsed) ? parsed : null;
        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (count, updated) = await _controller.BulkUpdateProxyAsync(ids, proxyId, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.bulk.proxyUpdated", count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>批量更新已选环境的分组名。</summary>
    /// <returns>更新完成后的异步任务。</returns>
    private async Task BulkApplyGroupSelectedAsync()
    {
        if (_bulkBusy.Peek())
        {
            return;
        }

        var ids = GetVisibleSelectedProfileIds();
        if (ids.Count == 0)
        {
            return;
        }

        var group = _bulkGroupInput.Peek();
        var ct = GetLifecycleToken();
        _bulkBusy.Value = true;
        try
        {
            var (count, updated) = await _controller.BulkUpdateGroupAsync(ids, group, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.bulk.groupUpdated", count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _bulkBusy.Value = false;
                }
            });
        }
    }

    /// <summary>在用户确认后批量安全删除指定的已停止环境，并逐个说明没能删除或没清理干净的环境。</summary>
    /// <param name="targets">确认弹窗锁定的待删除环境。</param>
    /// <returns>批量删除完成后的异步任务。</returns>
    private async Task ExecuteBulkDeleteAsync(IReadOnlyList<(Guid Id, string Name)> targets)
    {
        if (_bulkBusy.Peek() || targets.Count == 0)
        {
            return;
        }

        var ct = GetLifecycleToken();
        var ids = targets.Select(t => t.Id).ToList();
        _bulkBusy.Value = true;
        try
        {
            // 资料目录可能很大，放到后台线程删除，避免界面卡住。
            var result = await Task.Run(() => _controller.BulkDeleteProfilesAsync(ids, ct), ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                var locale = ActiveLocale;
                var lines = new List<string> { ShellLocalization.Tf(locale, "profiles.bulk.deleted", result.Deleted, result.SkippedRunning) };
                lines.AddRange(targets
                    .Where(t => result.Failures.ContainsKey(t.Id))
                    .Select(t => ShellLocalization.Tf(locale, "profiles.bulk.deleteFailedItem", t.Name, result.Failures[t.Id])));
                var uncleaned = targets.Where(t => result.DiskCleanupErrors.ContainsKey(t.Id)).ToList();
                lines.AddRange(uncleaned.Select(t => ShellLocalization.Tf(locale, "profiles.deletedDiskWarning", t.Name, result.DiskCleanupErrors[t.Id])));

                Reactive.Batch(() =>
                {
                    // 删除失败的环境保持选中，方便直接重试。
                    _selectedProfileIds.Value = new HashSet<Guid>(result.Failures.Keys);
                    AddPendingDiskCleanups(uncleaned);
                    _statusTone.Value = lines.Count > 1 || result.SkippedRunning > 0 ? AlertTone.Warning : AlertTone.Info;
                    _statusMessage.Value = string.Join('\n', lines);
                });
            });

            // 指向已删环境的定时任务会被停用，同步刷新任务页。
            await RefreshListsAsync().ConfigureAwait(false);
            await RefreshAutomationDataAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _bulkBusy.Value = false;
                    if (ReferenceEquals(_pendingBulkDeleteProfiles.Peek(), targets))
                    {
                        _pendingBulkDeleteProfiles.Value = null;
                    }
                });
            });
        }
    }

    /// <summary>检测单条代理连通性与出口延迟并刷新列表。</summary>
    /// <param name="proxyId">代理唯一标识。</param>
    /// <param name="proxyName">代理显示名称。</param>
    /// <returns>检测完成后的异步任务。</returns>
    private async Task CheckSingleProxyHealthAsync(Guid proxyId, string proxyName)
    {
        if (_checkingProxyIds.Peek().Contains(proxyId))
        {
            return;
        }

        var nextSet = new HashSet<Guid>(_checkingProxyIds.Peek()) { proxyId };
        _checkingProxyIds.Value = nextSet;
        var ct = GetLifecycleToken();
        try
        {
            var (result, updated) = await _controller.CheckProxyHealthAsync(proxyId, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _proxyItems.Value = updated;
                    _statusTone.Value = result.Ok ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = result.Ok
                        ? ShellLocalization.Tf(ActiveLocale, "proxies.checkedOk", proxyName, result.LatencyMs ?? 0)
                        : ShellLocalization.Tf(ActiveLocale, "proxies.checkedFail", proxyName, result.ErrorMessage ?? "Error");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.ProxyHealthCheckFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    var reduced = new HashSet<Guid>(_checkingProxyIds.Peek());
                    reduced.Remove(proxyId);
                    _checkingProxyIds.Value = reduced;
                }
            });
        }
    }

    /// <summary>并发批量检测全部上游代理的连通性与出口延迟。</summary>
    /// <returns>批量检测完成后的异步任务。</returns>
    private async Task CheckAllProxiesHealthAsync()
    {
        if (_checkingAllProxies.Peek())
        {
            return;
        }

        _checkingAllProxies.Value = true;
        var ct = GetLifecycleToken();
        try
        {
            var (results, updated) = await _controller.CheckAllProxiesHealthAsync(4, ct).ConfigureAwait(false);
            var okCount = results.Count(r => r.Ok);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _proxyItems.Value = updated;
                    _statusTone.Value = okCount == results.Count ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "proxies.checkedAll", okCount, results.Count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.ProxyHealthCheckFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _checkingAllProxies.Value = false;
                }
            });
        }
    }

    /// <summary>触发窗口平铺。</summary>
    private void TileRunningWindows() => _ = TileRunningWindowsAsync();

    /// <summary>按网格模式一键排布当前运行中的受管浏览器窗口。</summary>
    /// <returns>排布完成后的异步任务。</returns>
    private async Task TileRunningWindowsAsync()
    {
        try
        {
            // 移动别的进程的窗口要等对方响应，某个浏览器卡死时不能连带卡住本窗口。
            var result = await Task.Run(() => _controller.ArrangeRunningWindows(WindowLayoutMode.Grid)).ConfigureAwait(false);
            if (result.ArrangedCount > 0)
            {
                Notify(AlertTone.Success, ShellLocalization.Tf(ActiveLocale, "profiles.tiled", result.ArrangedCount));
            }
            else
            {
                Notify(AlertTone.Info, ShellLocalization.T(ActiveLocale, "profiles.tileNone"));
            }
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BulkOperationFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>打开受控 CDP 多窗口同步配置弹窗并初始化可选运行中会话。</summary>
    private void OpenWindowSyncDialog()
    {
        var status = _controller.GetWindowSyncStatus();
        var cdpIds = _runningSessions.Peek().Values
            .Where(s => s.CdpPort.HasValue)
            .Select(s => s.ProfileId)
            .ToList();

        var masterId = status.Active && status.MasterProfileId.HasValue
            ? status.MasterProfileId.Value
            : (cdpIds.Count > 0 ? cdpIds[0] : Guid.Empty);
        var followers = status.Active
            ? new HashSet<Guid>(status.FollowerProfileIds)
            : new HashSet<Guid>(cdpIds.Where(id => id != masterId));

        Reactive.Batch(() =>
        {
            _windowSyncStatus.Value = status;
            _syncMasterId.Value = masterId == Guid.Empty ? string.Empty : masterId.ToString("D");
            _syncFollowerIds.Value = followers;
            _syncJitterMin.Value = status.JitterMinMs.ToString(CultureInfo.InvariantCulture);
            _syncJitterMax.Value = status.JitterMaxMs.ToString(CultureInfo.InvariantCulture);
            _syncDialogError.Value = null;
            _syncDialogBusy.Value = false;
            _showWindowSyncDialog.Value = true;
        });
    }

    /// <summary>切换受控 CDP 同步弹窗中单个从属环境的勾选状态。</summary>
    /// <param name="followerId">从属环境标识。</param>
    private void ToggleSyncFollower(Guid followerId)
    {
        var next = new HashSet<Guid>(_syncFollowerIds.Peek());
        if (!next.Add(followerId))
        {
            next.Remove(followerId);
        }

        _syncFollowerIds.Value = next;
    }

    /// <summary>启动受控 CDP 多窗口同步。</summary>
    /// <returns>启动完成后的异步任务。</returns>
    private async Task StartWindowSyncAsync()
    {
        if (_syncDialogBusy.Peek())
        {
            return;
        }

        if (!Guid.TryParse(_syncMasterId.Peek(), out var masterId))
        {
            return;
        }

        if (!int.TryParse(_syncJitterMin.Peek().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jMin) ||
            !int.TryParse(_syncJitterMax.Peek().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jMax) ||
            jMin < 0 || jMax > 5000 || jMax < jMin)
        {
            _syncDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.sync.errInvalidJitter");
            return;
        }

        var followers = _syncFollowerIds.Peek().Where(id => id != masterId).ToList();
        var ct = GetLifecycleToken();
        _syncDialogBusy.Value = true;
        _syncDialogError.Value = null;
        try
        {
            var status = await _controller.StartWindowSyncAsync(masterId, followers, jMin, jMax, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _windowSyncStatus.Value = status;
                    _syncDialogBusy.Value = false;
                    _showWindowSyncDialog.Value = false;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "dialog.sync.started", status.FollowerProfileIds.Count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.WindowSyncFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    Reactive.Batch(() =>
                    {
                        _syncDialogBusy.Value = false;
                        _syncDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>停止受控 CDP 多窗口同步。</summary>
    /// <returns>停止完成后的异步任务。</returns>
    private async Task StopWindowSyncAsync()
    {
        if (_syncDialogBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _syncDialogBusy.Value = true;
        try
        {
            var status = await _controller.StopWindowSyncAsync().ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _windowSyncStatus.Value = status;
                    _syncDialogBusy.Value = false;
                    _showWindowSyncDialog.Value = false;
                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = ShellLocalization.T(ActiveLocale, "dialog.sync.stopped");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.WindowSyncFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _syncDialogBusy.Value = false;
                }
            });
        }
    }

    /// <summary>
    /// 保存前确认设置已经读取成功；否则输入框里还是默认值，此时不保存，而是重新读取并请用户核对。
    /// </summary>
    /// <returns>可以保存时返回 <see langword="true"/>。</returns>
    private async Task<bool> EnsureSettingsLoadedAsync()
    {
        if (_settingsLoaded)
        {
            return true;
        }

        Notify(AlertTone.Warning, ShellLocalization.T(ActiveLocale, "settings.notLoadedYet"));
        await LoadInitialDataAsync(GetLifecycleToken()).ConfigureAwait(false);
        return false;
    }

    /// <summary>原子保存内核路径与出口 IP 查询接口并重新探测可用内核。</summary>
    /// <returns>保存与检测完成后的异步任务。</returns>
    private async Task SaveSettingsAsync()
    {
        if (_savingKernelSettings.Peek() || !await EnsureSettingsLoadedAsync().ConfigureAwait(false))
        {
            return;
        }

        var ct = GetLifecycleToken();
        _savingKernelSettings.Value = true;
        try
        {
            var detected = await _controller.SaveKernelAndLookupSettingsAsync(
                _kernelPathInput.Peek(),
                _ipLookupInput.Peek(),
                ct).ConfigureAwait(false);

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
                        ? ShellLocalization.Tf(locale, "settings.kernel.savedFound", detected.Version, ShellLocalization.LocalizeKernelSource(locale, detected.Source))
                        : ShellLocalization.T(locale, "settings.kernel.savedMissing");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.SaveSettingsFailed(_logger, ex);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "error.saveSettingsFailed", ex.Message));
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _savingKernelSettings.Value = false;
                }
            });
        }
    }

    /// <summary>原子保存本地 CDP 与自动化控制 HTTP API 设置并动态启停本机回环服务端。</summary>
    /// <returns>保存与应用完成后的异步任务。</returns>
    private async Task SaveAutomationSettingsAsync()
    {
        if (_savingAutomationSettings.Peek() || !await EnsureSettingsLoadedAsync().ConfigureAwait(false))
        {
            return;
        }

        var ct = GetLifecycleToken();
        var rawPort = _automationApiPortInput.Peek().Trim();
        var parsedPort = 0;
        if (!string.IsNullOrEmpty(rawPort) &&
            (!int.TryParse(rawPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedPort) ||
             parsedPort is < 0 or > 65535))
        {
            Notify(AlertTone.Danger, ShellLocalization.T(ActiveLocale, "settings.automation.errInvalidPort"));
            return;
        }

        _savingAutomationSettings.Value = true;
        try
        {
            var enableCdp = _enableRemoteDebugging.Peek();
            var enableApi = _enableAutomationApi.Peek();
            var baseUrl = await _controller.SaveAutomationSettingsAsync(enableCdp, enableApi, parsedPort, ct)
                .ConfigureAwait(false);

            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                var locale = ActiveLocale;
                Reactive.Batch(() =>
                {
                    _automationApiPortInput.Value = parsedPort.ToString(CultureInfo.InvariantCulture);
                    _automationApiBaseUrl.Value = baseUrl;
                    _savedRemoteDebugging.Value = enableCdp;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = !string.IsNullOrWhiteSpace(baseUrl)
                        ? ShellLocalization.Tf(locale, "settings.automation.savedApiOn", baseUrl)
                        : ShellLocalization.T(locale, "settings.automation.saved");
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationApiFailed(_logger, ex);
            var actualBaseUrl = _controller.AutomationApiBaseUrl;
            RunOnUi(() =>
            {
                if (!IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationApiBaseUrl.Value = actualBaseUrl;
                    _statusTone.Value = AlertTone.Danger;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "error.saveSettingsFailed", ex.Message);
                });
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _savingAutomationSettings.Value = false;
                }
            });
        }
    }

    /// <summary>响应浅/深色主题切换并异步落盘。</summary>
    /// <param name="isDark">切换后的深色主题标记。</param>
    private void OnThemeToggled(bool isDark)
    {
        if (_darkTheme.Peek() == isDark)
        {
            return;
        }

        _appearanceChangedByUser = true;
        _darkTheme.Value = isDark;
        ArcTheme.Apply(t => AppTheme.Configure(t, isDark));
        Root?.Host?.Window?.SetTheme(isDark ? AwAUI.Platform.WindowTheme.Dark : AwAUI.Platform.WindowTheme.Light);
        _ = _controller.PersistThemeAsync(isDark, GetLifecycleToken());
    }

    /// <summary>响应界面语言切换并异步落盘。</summary>
    /// <param name="preference">目标语言偏好值。</param>
    private void OnLanguageChanged(string preference)
    {
        var normalized = AppLocalizer.NormalizePreference(preference);
        if (_languagePreference.Peek().Equals(normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _appearanceChangedByUser = true;
        _languagePreference.Value = normalized;
        var resolved = AppLocalizer.ResolveEffectiveCode(normalized);
        _trayManager.UpdateLabels(
            ShellLocalization.T(resolved, "tray.showWindow"),
            ShellLocalization.T(resolved, "tray.exitApp"));
        _ = _controller.PersistLanguageAsync(normalized, GetLifecycleToken());
    }

    /// <summary>响应“关闭窗口时最小化至系统托盘”开关变更并异步落盘。</summary>
    /// <param name="minimizeToTray">是否启用托盘最小化。</param>
    private void OnMinimizeToTrayToggled(bool minimizeToTray)
    {
        if (_minimizeToTrayOnClose.Peek() == minimizeToTray)
        {
            return;
        }

        _appearanceChangedByUser = true;
        _minimizeToTrayOnClose.Value = minimizeToTray;
        _ = _controller.PersistMinimizeToTrayAsync(minimizeToTray, GetLifecycleToken());
    }
}

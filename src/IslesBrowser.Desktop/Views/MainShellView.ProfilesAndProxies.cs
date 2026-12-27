using System.Globalization;
using System.Security.Cryptography;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Kernel;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Core.Runtime;
using IslesBrowser.Core.Settings;
using IslesBrowser.Core.Transfer;
using IslesBrowser.Desktop.Localization;
using IslesBrowser.Desktop.Services;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// <see cref="MainShellView"/> 的环境/代理/模板/备份/弹窗装配与基础 CRUD 分部实现。
/// </summary>
public sealed partial class MainShellView
{
    /// <summary>
    /// 向主视图节点列表挂载全部模态对话框（创建环境、添加/批量导入代理、加密备份、细粒度指纹微调、多窗口同步、删除二次确认）。
    /// </summary>
    /// <param name="mainChildren">主容器子节点列表。</param>
    /// <param name="locale">当前界面语言代码。</param>
    /// <param name="profilesSnapshot">当前环境快照。</param>
    /// <param name="proxiesSnapshot">当前代理快照。</param>
    /// <param name="kernel">已定位内核元数据。</param>
    private void AppendShellDialogs(
        List<Node> mainChildren,
        string locale,
        IReadOnlyList<BrowserProfile> profilesSnapshot,
        IReadOnlyList<ProxyServer> proxiesSnapshot,
        KernelInfo? kernel)
    {
        mainChildren.Add(CreateProfileDialogView.Build(
            locale,
            _showCreateProfileDialog.Value,
            proxiesSnapshot,
            _templateItems.Value,
            _newProfileName.Value,
            _newProfileGroup.Value,
            _newProfileProxyId.Value,
            _newProfileTemplateId.Value,
            _newProfileNotes.Value,
            _profileDialogError.Value,
            _createProfileBusy.Value,
            open =>
            {
                if (!open)
                {
                    Interlocked.Increment(ref _createProfileOpSeq);
                    Reactive.Batch(() =>
                    {
                        _showCreateProfileDialog.Value = false;
                        _createProfileBusy.Value = false;
                        _newProfileName.Value = string.Empty;
                        _newProfileGroup.Value = string.Empty;
                        _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
                        _newProfileTemplateId.Value = CreateProfileDialogView.NoTemplateOptionValue;
                        _newProfileNotes.Value = string.Empty;
                        _profileDialogError.Value = null;
                    });
                }
                else
                {
                    _showCreateProfileDialog.Value = true;
                }
            },
            v => Reactive.Batch(() =>
            {
                _newProfileName.Value = v;
                _profileDialogError.Value = null;
            }),
            v => Reactive.Batch(() =>
            {
                _newProfileGroup.Value = v;
                _profileDialogError.Value = null;
            }),
            v => Reactive.Batch(() =>
            {
                _newProfileProxyId.Value = v;
                _profileDialogError.Value = null;
            }),
            v => Reactive.Batch(() =>
            {
                _newProfileTemplateId.Value = v;
                _profileDialogError.Value = null;
            }),
            OpenQuickCreateProxyFromProfile,
            v => Reactive.Batch(() =>
            {
                _newProfileNotes.Value = v;
                _profileDialogError.Value = null;
            }),
            () => { _ = CreateProfileAsync(); },
            RequestDeleteSelectedTemplate));

        mainChildren.Add(CreateProxyDialogView.Build(
            locale,
            _showCreateProxyDialog.Value,
            _newProxyRaw.Value,
            _newProxyName.Value,
            _proxyDialogError.Value,
            _createProxyBusy.Value,
            open =>
            {
                if (!open)
                {
                    Interlocked.Increment(ref _createProxyOpSeq);
                    var shouldReturn = _returnToCreateProfileAfterProxy;
                    _returnToCreateProfileAfterProxy = false;
                    Reactive.Batch(() =>
                    {
                        _showCreateProxyDialog.Value = false;
                        _createProxyBusy.Value = false;
                        _newProxyRaw.Value = string.Empty;
                        _newProxyName.Value = string.Empty;
                        _proxyDialogError.Value = null;
                        if (shouldReturn)
                        {
                            _showCreateProfileDialog.Value = true;
                        }
                    });
                }
                else
                {
                    _showCreateProxyDialog.Value = true;
                }
            },
            v => Reactive.Batch(() =>
            {
                _newProxyRaw.Value = v;
                _proxyDialogError.Value = null;
            }),
            v => Reactive.Batch(() =>
            {
                _newProxyName.Value = v;
                _proxyDialogError.Value = null;
            }),
            () => { _ = CreateProxyAsync(); }));

        mainChildren.Add(BatchProxyImportDialogView.Build(
            locale,
            _showBatchProxyDialog.Value,
            _batchProxyRaw.Value,
            _batchProxyError.Value,
            _batchProxyBusy.Value,
            open =>
            {
                if (!open)
                {
                    CloseBatchProxyDialog();
                }
                else
                {
                    _showBatchProxyDialog.Value = true;
                }
            },
            v => Reactive.Batch(() =>
            {
                _batchProxyRaw.Value = v;
                _batchProxyError.Value = null;
            }),
            () => { _ = ImportBatchProxiesAsync(); }));

        mainChildren.Add(WorkspaceBackupDialogView.Build(
            locale,
            _showBackupDialog.Value,
            _backupImportMode.Value,
            _backupFilePath.Value,
            _backupPassphrase.Value,
            _backupIncludePasswords.Value,
            _backupDialogError.Value,
            _backupConfirmOverwrite.Value,
            _backupBusy.Value,
            open =>
            {
                if (!open)
                {
                    CloseBackupDialog();
                }
                else
                {
                    _showBackupDialog.Value = true;
                }
            },
            importMode => Reactive.Batch(() =>
            {
                _backupImportMode.Value = importMode;
                _backupConfirmOverwrite.Value = false;
                _backupDialogError.Value = null;
            }),
            v => Reactive.Batch(() =>
            {
                _backupFilePath.Value = v;
                _backupConfirmOverwrite.Value = false;
                _backupDialogError.Value = null;
            }),
            v => Reactive.Batch(() =>
            {
                _backupPassphrase.Value = v;
                _backupDialogError.Value = null;
            }),
            v => _backupIncludePasswords.Value = v,
            () => { _ = ExecuteBackupActionAsync(); }));

        var editingProfile = _editingFingerprintProfile.Value;
        mainChildren.Add(FingerprintEditorDialogView.Build(
            locale,
            editingProfile,
            _fingerprintForm.Value,
            proxiesSnapshot,
            kernel?.Version,
            editingProfile is not null && _runningSessions.Value.ContainsKey(editingProfile.Id),
            _fingerprintDialogError.Value,
            _fingerprintDialogBusy.Value,
            _fingerprintConflict.Value ? ReloadFingerprintEditor : null,
            open =>
            {
                if (!open)
                {
                    CloseFingerprintEditor();
                }
            },
            updatedForm => Reactive.Batch(() =>
            {
                _fingerprintForm.Value = updatedForm;
                _fingerprintDialogError.Value = null;
            }),
            () => { _ = SaveCurrentFingerprintAsTemplateAsync(); },
            () => { _ = SaveFingerprintEditorAsync(); }));

        mainChildren.Add(WindowSyncDialogView.Build(
            locale,
            _showWindowSyncDialog.Value,
            profilesSnapshot,
            _runningSessions.Value,
            _windowSyncStatus.Value,
            _syncMasterId.Value,
            _syncFollowerIds.Value,
            _syncJitterMin.Value,
            _syncJitterMax.Value,
            _syncDialogError.Value,
            _syncDialogBusy.Value,
            open =>
            {
                if (!open)
                {
                    Reactive.Batch(() =>
                    {
                        _showWindowSyncDialog.Value = false;
                        _syncDialogError.Value = null;
                    });
                }
                else
                {
                    _showWindowSyncDialog.Value = true;
                }
            },
            masterId => Reactive.Batch(() =>
            {
                _syncMasterId.Value = masterId;
                if (Guid.TryParse(masterId, out var parsedMaster))
                {
                    var nextFollowers = new HashSet<Guid>(_syncFollowerIds.Peek());
                    nextFollowers.Remove(parsedMaster);
                    _syncFollowerIds.Value = nextFollowers;
                }

                _syncDialogError.Value = null;
            }),
            ToggleSyncFollower,
            v => _syncJitterMin.Value = v,
            v => _syncJitterMax.Value = v,
            () => { _ = StartWindowSyncAsync(); },
            () => { _ = StopWindowSyncAsync(); }));

        var pendingDelete = _pendingDeleteProfile.Value;
        mainChildren.Add(DeleteProfileDialogView.Build(
            locale,
            pendingDelete.HasValue,
            pendingDelete?.Name ?? string.Empty,
            pendingDelete is { } deleteTarget ? ListScheduleNamesTargeting([deleteTarget.Id]) : [],
            _deleteProfileBusy.Value,
            open =>
            {
                if (!open)
                {
                    _pendingDeleteProfile.Value = null;
                }
            },
            () =>
            {
                if (_pendingDeleteProfile.Peek() is { } target)
                {
                    _ = DeleteProfileAsync(target.Id, target.Name);
                }
            }));

        var pendingBulkDelete = _pendingBulkDeleteProfiles.Value;
        mainChildren.Add(DeleteProfileDialogView.BuildBulk(
            locale,
            pendingBulkDelete is not null,
            pendingBulkDelete?.Select(t => t.Name).ToList() ?? [],
            pendingBulkDelete is not null ? ListScheduleNamesTargeting([.. pendingBulkDelete.Select(t => t.Id)]) : [],
            pendingBulkDelete is not null && _bulkBusy.Value,
            open =>
            {
                if (!open)
                {
                    _pendingBulkDeleteProfiles.Value = null;
                }
            },
            () =>
            {
                if (_pendingBulkDeleteProfiles.Peek() is { } targets)
                {
                    _ = ExecuteBulkDeleteAsync(targets);
                }
            }));

        var pendingProxyDelete = _pendingDeleteProxy.Value;
        var renderedProxyDelete = pendingProxyDelete;
        mainChildren.Add(DeleteProxyDialogView.Build(
            locale,
            renderedProxyDelete.HasValue,
            renderedProxyDelete?.Name ?? string.Empty,
            renderedProxyDelete?.BoundProfileIds.Count ?? 0,
            renderedProxyDelete?.Notice,
            _deleteProxyBusy.Value,
            renderedProxyDelete?.Generation ?? 0,
            _deleteProxyCancelRef,
            open =>
            {
                if (!open)
                {
                    Interlocked.Increment(ref _deleteProxyOpSeq);
                    Interlocked.Increment(ref _deleteProxyConfirmGen);
                    Reactive.Batch(() =>
                    {
                        _pendingDeleteProxy.Value = null;
                        _deleteProxyBusy.Value = false;
                    });
                }
            },
            () =>
            {
                if (renderedProxyDelete is { } snapshot)
                {
                    _ = ConfirmDeleteProxyAsync(snapshot.Id, snapshot.Name, snapshot.BoundProfileIds, snapshot.Generation);
                }
            }));

        mainChildren.Add(ConfirmDialogView.Build(
            locale,
            _confirmRequest.Value,
            open =>
            {
                if (!open)
                {
                    CloseConfirmRequest();
                }
            },
            () =>
            {
                if (_confirmRequest.Peek() is { } request)
                {
                    CloseConfirmRequest();
                    request.OnConfirm();
                }
            }));

        var pendingAgentApproval = _pendingAgentApprovals.Value is [var firstApproval, ..] ? firstApproval : null;
        var approvalProfileName = pendingAgentApproval is not null
            ? profilesSnapshot.FirstOrDefault(p => p.Id == pendingAgentApproval.ProfileId)?.Name ?? pendingAgentApproval.ProfileId.ToString("N")[..8]
            : string.Empty;
        mainChildren.Add(AgentApprovalDialogView.Build(
            locale,
            pendingAgentApproval,
            approvalProfileName,
            _agentRejectButtonRef,
            RejectPendingAgentApproval,
            ApprovePendingAgentApproval));
    }

    /// <summary>重置创建环境表单并打开模态对话框。</summary>
    private void OpenCreateProfileDialog()
    {
        Interlocked.Increment(ref _createProfileOpSeq);
        _returnToCreateProfileAfterProxy = false;
        Reactive.Batch(() =>
        {
            _newProfileName.Value = string.Empty;
            _newProfileGroup.Value = string.Empty;
            _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
            _newProfileTemplateId.Value = CreateProfileDialogView.NoTemplateOptionValue;
            _newProfileNotes.Value = string.Empty;
            _profileDialogError.Value = null;
            _createProfileBusy.Value = false;
            _showCreateProfileDialog.Value = true;
        });
    }

    /// <summary>重置添加代理表单并打开模态对话框。</summary>
    private void OpenCreateProxyDialog()
    {
        Interlocked.Increment(ref _createProxyOpSeq);
        _returnToCreateProfileAfterProxy = false;
        Reactive.Batch(() =>
        {
            _newProxyRaw.Value = string.Empty;
            _newProxyName.Value = string.Empty;
            _proxyDialogError.Value = null;
            _createProxyBusy.Value = false;
            _showCreateProxyDialog.Value = true;
        });
    }

    /// <summary>从“创建浏览器环境”弹窗内快捷唤起“添加上游代理”弹窗。</summary>
    private void OpenQuickCreateProxyFromProfile()
    {
        Interlocked.Increment(ref _createProxyOpSeq);
        _returnToCreateProfileAfterProxy = true;
        Reactive.Batch(() =>
        {
            _showCreateProfileDialog.Value = false;
            _newProxyRaw.Value = string.Empty;
            _newProxyName.Value = string.Empty;
            _proxyDialogError.Value = null;
            _createProxyBusy.Value = false;
            _showCreateProxyDialog.Value = true;
        });
    }

    /// <summary>关闭共用确认框，并执行它登记的关闭后操作。</summary>
    private void CloseConfirmRequest()
    {
        var request = _confirmRequest.Peek();
        _confirmRequest.Value = null;
        request?.OnClosed?.Invoke();
    }

    /// <summary>列出指向指定环境、且仍在启用的定时任务名称。</summary>
    /// <param name="profileIds">环境标识集合。</param>
    /// <returns>定时任务名称列表。</returns>
    private List<string> ListScheduleNamesTargeting(HashSet<Guid> profileIds) =>
        _automationSchedules.Value
            .Where(s => s.Enabled && s.TargetProfileId is { } targetId && profileIds.Contains(targetId))
            .Select(s => s.Name)
            .ToList();

    /// <summary>打开批量代理导入弹窗；上一次导入仍在进行时只重新显示弹窗。</summary>
    private void OpenBatchProxyDialog()
    {
        Reactive.Batch(() =>
        {
            _batchProxyRaw.Value = string.Empty;
            _batchProxyError.Value = null;
            _showBatchProxyDialog.Value = true;
        });
    }

    /// <summary>关闭批量代理导入弹窗；进行中的导入会继续，结果在页面顶部提示。</summary>
    private void CloseBatchProxyDialog()
    {
        Reactive.Batch(() =>
        {
            _showBatchProxyDialog.Value = false;
            _batchProxyRaw.Value = string.Empty;
            _batchProxyError.Value = null;
        });
    }

    /// <summary>打开加密备份/恢复弹窗并填入默认备份路径；上一次操作仍在进行时只重新显示弹窗。</summary>
    private void OpenBackupDialog()
    {
        Reactive.Batch(() =>
        {
            if (!_backupBusy.Peek())
            {
                _backupImportMode.Value = false;
                _backupFilePath.Value = _controller.GetDefaultBackupFilePath();
                _backupIncludePasswords.Value = true;
            }

            _backupPassphrase.Value = string.Empty;
            _backupConfirmOverwrite.Value = false;
            _backupDialogError.Value = null;
            _showBackupDialog.Value = true;
        });
    }

    /// <summary>关闭加密备份/恢复弹窗并清除口令；进行中的操作会继续，结果在页面顶部提示。</summary>
    private void CloseBackupDialog()
    {
        Reactive.Batch(() =>
        {
            _showBackupDialog.Value = false;
            _backupPassphrase.Value = string.Empty;
            _backupConfirmOverwrite.Value = false;
            _backupDialogError.Value = null;
        });
    }

    /// <summary>关闭指纹编辑弹窗，并让尚未返回的保存结果不再影响弹窗状态。</summary>
    private void CloseFingerprintEditor()
    {
        Interlocked.Increment(ref _fingerprintOpSeq);
        Reactive.Batch(() =>
        {
            _editingFingerprintProfile.Value = null;
            _fingerprintDialogError.Value = null;
            _fingerprintDialogBusy.Value = false;
            _fingerprintConflict.Value = false;
        });
    }

    /// <summary>异步加载初始设置、环境、代理、模板、定时任务与运行回执并刷新界面状态。</summary>
    /// <param name="cancellationToken">组件生命周期取消令牌。</param>
    /// <returns>加载完成后的异步任务。</returns>
    private async Task LoadInitialDataAsync(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await Task.Run(
                () => _controller.LoadInitialSnapshotAsync(cancellationToken),
                cancellationToken).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (cancellationToken.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    if (snapshot.Settings is { } settings)
                    {
                        ApplyLoadedSettings(settings);
                        _kernelInfo.Value = snapshot.Kernel;
                    }

                    if (snapshot.Profiles is { } profiles)
                    {
                        _profileItems.Value = profiles;
                        SyncDefaultAgentProfileSelection(profiles);
                    }

                    _proxyItems.Value = snapshot.Proxies ?? _proxyItems.Peek();
                    _templateItems.Value = snapshot.Templates ?? _templateItems.Peek();
                    _automationSchedules.Value = snapshot.Schedules ?? _automationSchedules.Peek();
                    _automationRuns.Value = snapshot.Runs ?? _automationRuns.Peek();
                    _windowSyncStatus.Value = _controller.GetWindowSyncStatus();
                    if (snapshot.Errors.Count > 0)
                    {
                        _statusTone.Value = AlertTone.Danger;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "error.loadFailed", string.Join("; ", snapshot.Errors.Distinct()));
                    }
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.LoadInitialFailed(_logger, ex);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "error.loadFailed", ex.Message));
        }
    }

    /// <summary>把读取到的设置填入设置页表单，并允许之后的保存。</summary>
    /// <param name="settings">已读取的设置。</param>
    private void ApplyLoadedSettings(AppSettings settings)
    {
        _kernelPathInput.Value = settings.KernelPath ?? string.Empty;
        _ipLookupInput.Value = settings.IpLookupUrl;
        _enableRemoteDebugging.Value = settings.EnableRemoteDebugging;
        _savedRemoteDebugging.Value = settings.EnableRemoteDebugging;
        _enableAutomationApi.Value = settings.EnableAutomationApi;
        _automationApiPortInput.Value = settings.AutomationApiPort.ToString(CultureInfo.InvariantCulture);
        _automationApiBaseUrl.Value = _controller.AutomationApiBaseUrl;
        if (!_appearanceChangedByUser)
        {
            _minimizeToTrayOnClose.Value = settings.MinimizeToTrayOnClose;
            _darkTheme.Value = settings.PreferDarkTheme;
            _languagePreference.Value = AppLocalizer.NormalizePreference(settings.Language);
        }

        _settingsLoaded = true;
    }

    /// <summary>刷新环境与代理列表。</summary>
    /// <returns>刷新完成后的异步任务。</returns>
    private async Task RefreshListsAsync()
    {
        var ct = GetLifecycleToken();
        try
        {
            var (profiles, proxies) = await _controller.RefreshListsAsync(ct).ConfigureAwait(false);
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
                    SyncDefaultAgentProfileSelection(profiles);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.RefreshListsFailed(_logger, ex);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "error.refreshFailed", ex.Message));
        }
    }

    /// <summary>打开指定环境的“自定义指纹细粒度微调”弹窗并载入当前配置。</summary>
    /// <param name="profile">目标浏览器环境。</param>
    private void OpenFingerprintEditor(BrowserProfile profile)
    {
        Interlocked.Increment(ref _fingerprintOpSeq);
        Reactive.Batch(() =>
        {
            _editingFingerprintProfile.Value = profile;
            _fingerprintForm.Value = FingerprintFormState.FromProfile(profile);
            _fingerprintDialogError.Value = null;
            _fingerprintDialogBusy.Value = false;
            _fingerprintConflict.Value = false;
        });
    }

    /// <summary>放弃当前输入，改用刚读取到的最新配置重新填写指纹表单。</summary>
    private void ReloadFingerprintEditor()
    {
        if (_editingFingerprintProfile.Peek() is { } latest)
        {
            OpenFingerprintEditor(latest);
        }
    }

    /// <summary>校验并持久化自定义指纹细粒度微调结果，刷新环境列表并通知用户。</summary>
    /// <returns>保存完成后的异步任务。</returns>
    private async Task SaveFingerprintEditorAsync()
    {
        var target = _editingFingerprintProfile.Peek();
        if (target is null || _fingerprintDialogBusy.Peek())
        {
            return;
        }

        ProfileDraft draft;
        try
        {
            draft = _fingerprintForm.Peek().BuildDraft();
        }
        catch (ArgumentException ex)
        {
            _fingerprintDialogError.Value = ex.Message;
            return;
        }

        var opSeq = Interlocked.Increment(ref _fingerprintOpSeq);
        _fingerprintDialogBusy.Value = true;
        _fingerprintDialogError.Value = null;
        var ct = GetLifecycleToken();
        try
        {
            var kernelVersion = _kernelInfo.Peek()?.Version;
            var (saved, updatedList) = await _controller.UpdateProfileAsync(
                target.Id,
                draft,
                kernelVersion,
                expectedUpdatedAt: target.UpdatedAt,
                cancellationToken: ct).ConfigureAwait(false);
            var isRunning = _runningSessions.Peek().ContainsKey(saved.Id);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _fingerprintOpSeq) != opSeq)
                {
                    _profileItems.Value = updatedList;
                    return;
                }

                Reactive.Batch(() =>
                {
                    _editingFingerprintProfile.Value = null;
                    _fingerprintDialogBusy.Value = false;
                    _fingerprintDialogError.Value = null;
                    _fingerprintConflict.Value = false;
                    _profileItems.Value = updatedList;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = isRunning
                        ? ShellLocalization.Tf(ActiveLocale, "profiles.fingerprintSavedRunning", saved.Name)
                        : ShellLocalization.Tf(ActiveLocale, "profiles.fingerprintSaved", saved.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is ProfileConcurrencyException or KeyNotFoundException)
        {
            try
            {
                var (latestProfiles, latestProxies) = await _controller.RefreshListsAsync(ct).ConfigureAwait(false);
                var reloaded = latestProfiles.FirstOrDefault(p => p.Id == target.Id);
                RunOnUi(() =>
                {
                    if (!IsMounted || Volatile.Read(ref _fingerprintOpSeq) != opSeq)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _profileItems.Value = latestProfiles;
                        _proxyItems.Value = latestProxies;
                        _fingerprintDialogBusy.Value = false;
                        if (reloaded is not null)
                        {
                            // 只更新基准版本并保留用户的输入，由用户决定覆盖保存还是重新载入。
                            _editingFingerprintProfile.Value = reloaded;
                            _fingerprintConflict.Value = true;
                            _fingerprintDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.fp.concurrencyConflict");
                        }
                        else
                        {
                            _editingFingerprintProfile.Value = null;
                            _fingerprintDialogError.Value = null;
                            _fingerprintConflict.Value = false;
                            _statusTone.Value = AlertTone.Warning;
                            _statusMessage.Value = ShellLocalization.T(ActiveLocale, "dialog.fp.deletedConcurrently");
                        }
                    });
                });
            }
            catch (Exception reloadEx) when (IsRecoverableUiException(reloadEx))
            {
                DesktopLog.UpdateProfileUiFailed(_logger, reloadEx, target.Id);
                RunOnUi(() =>
                {
                    if (IsMounted && Volatile.Read(ref _fingerprintOpSeq) == opSeq)
                    {
                        Reactive.Batch(() =>
                        {
                            _fingerprintDialogBusy.Value = false;
                            _fingerprintDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.fp.concurrencyReloadFailed");
                        });
                    }
                });
            }
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.UpdateProfileUiFailed(_logger, ex, target.Id);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _fingerprintOpSeq) == opSeq)
                {
                    Reactive.Batch(() =>
                    {
                        _fingerprintDialogBusy.Value = false;
                        _fingerprintDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>创建新浏览器环境并更新界面。</summary>
    /// <returns>创建完成后的异步任务。</returns>
    private async Task CreateProfileAsync()
    {
        if (_createProfileBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        var rawName = _newProfileName.Peek();
        if (string.IsNullOrWhiteSpace(rawName))
        {
            _profileDialogError.Value = ShellLocalization.T(ActiveLocale, "dialog.profile.errNameRequired");
            return;
        }

        var opSeq = Interlocked.Increment(ref _createProfileOpSeq);
        _createProfileBusy.Value = true;
        _profileDialogError.Value = null;
        try
        {
            var selectedProxy = _newProfileProxyId.Peek();
            Guid? proxyId = Guid.TryParse(selectedProxy, out var parsedId) ? parsedId : null;
            var groupInput = _newProfileGroup.Peek();
            var templateSelection = _newProfileTemplateId.Peek();
            FingerprintOverrides? overrides = null;
            IReadOnlyList<string>? startupUrls = null;
            IReadOnlyList<ProfileBookmark>? bookmarks = null;
            IReadOnlyList<string>? extensionPaths = null;

            if (string.Equals(templateSelection, CreateProfileDialogView.RandomHardwareOptionValue, StringComparison.Ordinal))
            {
                overrides = HardwareProfileCorpus.ToOverrides(
                    HardwareProfileCorpus.SampleWeightedRandom(),
                    rerollNoiseSeeds: true);
            }
            else if (Guid.TryParse(templateSelection, out var tplId))
            {
                var matchedTemplate = _templateItems.Peek().FirstOrDefault(t => t.Id == tplId);
                if (matchedTemplate is not null)
                {
                    if (string.IsNullOrWhiteSpace(groupInput) && !string.IsNullOrWhiteSpace(matchedTemplate.DefaultGroupName))
                    {
                        groupInput = matchedTemplate.DefaultGroupName;
                    }

                    overrides = matchedTemplate.FingerprintOverrides;
                    startupUrls = matchedTemplate.StartupUrls;
                    bookmarks = matchedTemplate.Bookmarks;
                    extensionPaths = matchedTemplate.ExtensionPaths;
                }
            }

            var draft = new ProfileDraft(
                rawName,
                groupInput,
                proxyId,
                _newProfileNotes.Peek(),
                overrides,
                startupUrls,
                bookmarks,
                extensionPaths);
            var (created, updated) = await _controller.CreateProfileAsync(draft, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _createProfileOpSeq) != opSeq)
                {
                    _profileItems.Value = updated;
                    return;
                }

                Reactive.Batch(() =>
                {
                    _createProfileBusy.Value = false;
                    _showCreateProfileDialog.Value = false;
                    _newProfileName.Value = string.Empty;
                    _newProfileGroup.Value = string.Empty;
                    _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
                    _newProfileTemplateId.Value = CreateProfileDialogView.NoTemplateOptionValue;
                    _newProfileNotes.Value = string.Empty;
                    _profileDialogError.Value = null;
                    _profileItems.Value = updated;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.created", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.CreateProfileUiFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _createProfileOpSeq) == opSeq)
                {
                    Reactive.Batch(() =>
                    {
                        _createProfileBusy.Value = false;
                        _profileDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>打开“永久删除浏览器环境”二次确认对话框。</summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    private void RequestDeleteProfile(Guid id, string name)
    {
        if (_runningSessions.Peek().ContainsKey(id))
        {
            Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileRunning", name));
            return;
        }

        if (_launchingIds.Peek().Contains(id))
        {
            Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileLaunching", name));
            return;
        }

        _pendingDeleteProfile.Value = (id, name);
    }

    /// <summary>删除指定浏览器环境并同步清理磁盘隔离目录。</summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    /// <returns>删除完成后的异步任务。</returns>
    private async Task DeleteProfileAsync(Guid id, string name)
    {
        if (_deleteProfileBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _deleteProfileBusy.Value = true;
        try
        {
            // 资料目录可能很大，放到后台线程删除，避免界面卡住。
            var result = await Task.Run(() => _controller.DeleteProfileAsync(id, ct), ct).ConfigureAwait(false);
            if (result.Status == ProfileDeleteStatus.Running)
            {
                Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileRunning", name));
                return;
            }

            if (result.Status == ProfileDeleteStatus.Launching)
            {
                Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.deleteWhileLaunching", name));
                return;
            }

            if (result.Status == ProfileDeleteStatus.NotFound)
            {
                Notify(AlertTone.Warning, ShellLocalization.Tf(ActiveLocale, "profiles.alreadyDeleted", name));
                await RefreshListsAsync().ConfigureAwait(false);
                return;
            }

            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = result.UpdatedProfiles ?? _profileItems.Peek().Where(p => p.Id != id).ToList();
                    if (string.IsNullOrWhiteSpace(result.DiskCleanupError))
                    {
                        _statusTone.Value = AlertTone.Info;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.deleted", name);
                    }
                    else
                    {
                        AddPendingDiskCleanups([(id, name)]);
                        _statusTone.Value = AlertTone.Warning;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.deletedDiskWarning", name, result.DiskCleanupError);
                    }
                });
            });

            // 指向该环境的定时任务会被停用，同步刷新任务页。
            await RefreshAutomationDataAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProfileUiFailed(_logger, ex, id);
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
                    _deleteProfileBusy.Value = false;
                    if (_pendingDeleteProfile.Peek()?.Id == id)
                    {
                        _pendingDeleteProfile.Value = null;
                    }
                });
            });
        }
    }

    /// <summary>把清理失败的环境加入待重试列表（同一环境只保留一条）。</summary>
    /// <param name="targets">清理失败的环境。</param>
    private void AddPendingDiskCleanups(List<(Guid Id, string Name)> targets) =>
        _pendingDiskCleanups.Value = _pendingDiskCleanups.Peek().Concat(targets).DistinctBy(t => t.Id).ToList();

    /// <summary>触发异步重试清理残留环境磁盘目录。</summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    private void StartRetryDiskCleanup(Guid id, string name) => _ = RetryDiskCleanupAsync(id, name);

    /// <summary>针对数据库已删但磁盘目录占用失败的环境单独重试清理本地隔离目录。</summary>
    /// <param name="id">环境唯一标识。</param>
    /// <param name="name">环境名称。</param>
    /// <returns>重试完成后的异步任务。</returns>
    private async Task RetryDiskCleanupAsync(Guid id, string name)
    {
        if (_diskCleanupBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _diskCleanupBusy.Value = true;
        try
        {
            var error = await Task.Run(() => _controller.RetryProfileDiskCleanup(id), ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    if (string.IsNullOrWhiteSpace(error))
                    {
                        _pendingDiskCleanups.Value = _pendingDiskCleanups.Peek().Where(t => t.Id != id).ToList();
                        _statusTone.Value = AlertTone.Success;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.diskCleanupRetried", name);
                    }
                    else
                    {
                        _statusTone.Value = AlertTone.Warning;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.diskCleanupRetryFailed", name, error);
                    }
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProfileUiFailed(_logger, ex, id);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _diskCleanupBusy.Value = false;
                }
            });
        }
    }

    /// <summary>解析并新增单条上游代理。</summary>
    /// <returns>添加完成后的异步任务。</returns>
    private async Task CreateProxyAsync()
    {
        if (_createProxyBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        if (!ProxyParser.TryParse(_newProxyRaw.Peek(), out var draft, out var error) || draft is null)
        {
            var locale = ActiveLocale;
            _proxyDialogError.Value = locale.Equals(AppLocalizer.EnUsCode, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(error)
                ? error
                : ShellLocalization.T(locale, "dialog.proxy.errInvalid");
            return;
        }

        var customName = _newProxyName.Peek().Trim();
        if (!string.IsNullOrEmpty(customName))
        {
            draft = draft with { Name = customName };
        }

        var opSeq = Interlocked.Increment(ref _createProxyOpSeq);
        _createProxyBusy.Value = true;
        _proxyDialogError.Value = null;
        try
        {
            var (created, updated) = await _controller.CreateProxyAsync(draft, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _createProxyOpSeq) != opSeq)
                {
                    _proxyItems.Value = updated;
                    return;
                }

                var shouldReturn = _returnToCreateProfileAfterProxy;
                _returnToCreateProfileAfterProxy = false;

                Reactive.Batch(() =>
                {
                    _createProxyBusy.Value = false;
                    _showCreateProxyDialog.Value = false;
                    _newProxyRaw.Value = string.Empty;
                    _newProxyName.Value = string.Empty;
                    _proxyDialogError.Value = null;
                    _proxyItems.Value = updated;
                    if (shouldReturn)
                    {
                        _newProfileProxyId.Value = created.Id.ToString("D");
                        _showCreateProfileDialog.Value = true;
                    }

                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "proxies.created", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.CreateProxyUiFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _createProxyOpSeq) == opSeq)
                {
                    Reactive.Batch(() =>
                    {
                        _createProxyBusy.Value = false;
                        _proxyDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>触发“删除上游代理”前的最新绑定查询并打开二次确认对话框。</summary>
    /// <param name="id">代理唯一标识。</param>
    /// <param name="name">代理显示名称。</param>
    /// <param name="cachedBoundCount">列表缓存中的绑定计数。</param>
    private void RequestDeleteProxy(Guid id, string name, int cachedBoundCount)
    {
        _ = cachedBoundCount;
        _ = OpenDeleteProxyDialogAsync(id, name);
    }

    /// <summary>从本地 SQLite 读取该代理的最新绑定环境集合后打开删除确认弹窗。</summary>
    /// <param name="id">代理唯一标识。</param>
    /// <param name="name">代理显示名称。</param>
    /// <returns>弹窗准备完成后的异步任务。</returns>
    private async Task OpenDeleteProxyDialogAsync(Guid id, string name)
    {
        var ct = GetLifecycleToken();
        var opSeq = Interlocked.Increment(ref _deleteProxyOpSeq);
        try
        {
            var boundIds = await _controller.GetBoundProfileIdsAsync(id, ct).ConfigureAwait(false);
            var (profiles, proxies) = await _controller.RefreshListsAsync(ct).ConfigureAwait(false);
            var existing = proxies.FirstOrDefault(p => p.Id == id);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted || Volatile.Read(ref _deleteProxyOpSeq) != opSeq)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _profileItems.Value = profiles;
                    _proxyItems.Value = proxies;
                    _deleteProxyBusy.Value = false;
                    if (existing is null)
                    {
                        _pendingDeleteProxy.Value = null;
                        _statusTone.Value = AlertTone.Info;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "proxies.alreadyDeleted", name);
                    }
                    else
                    {
                        var confirmGen = Interlocked.Increment(ref _deleteProxyConfirmGen);
                        _pendingDeleteProxy.Value = (id, existing.Name, boundIds, null, confirmGen);
                    }
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProxyUiFailed(_logger, ex, id);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>在单个写事务内校验代理绑定集合与确认快照完全一致后再执行删除。</summary>
    /// <param name="id">代理唯一标识。</param>
    /// <param name="name">代理显示名称。</param>
    /// <param name="expectedBoundProfileIds">用户确认时看到的绑定环境标识快照。</param>
    /// <param name="expectedGeneration">触发按钮所属的已渲染确认快照代次。</param>
    /// <returns>删除校验或提交完成后的异步任务。</returns>
    private async Task ConfirmDeleteProxyAsync(
        Guid id,
        string name,
        IReadOnlyList<Guid> expectedBoundProfileIds,
        long expectedGeneration)
    {
        if (_deleteProxyBusy.Peek())
        {
            return;
        }

        if (_pendingDeleteProxy.Peek() is not { } activeTarget ||
            activeTarget.Id != id ||
            activeTarget.Generation != expectedGeneration)
        {
            return;
        }

        var ct = GetLifecycleToken();
        var opSeq = Interlocked.Increment(ref _deleteProxyOpSeq);
        _deleteProxyBusy.Value = true;
        try
        {
            var result = await _controller.DeleteProxyIfBindingsMatchAsync(id, expectedBoundProfileIds, ct).ConfigureAwait(false);
            var deletedIdText = id.ToString("D");
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                if (Volatile.Read(ref _deleteProxyOpSeq) != opSeq)
                {
                    if (result.UpdatedProxies is not null)
                    {
                        _proxyItems.Value = result.UpdatedProxies;
                    }

                    if (result.UpdatedProfiles is not null)
                    {
                        _profileItems.Value = result.UpdatedProfiles;
                    }

                    return;
                }

                long? conflictNextGen = null;
                Reactive.Batch(() =>
                {
                    _deleteProxyBusy.Value = false;
                    if (result.UpdatedProxies is not null)
                    {
                        _proxyItems.Value = result.UpdatedProxies;
                    }

                    if (result.UpdatedProfiles is not null)
                    {
                        _profileItems.Value = result.UpdatedProfiles;
                    }

                    if (result.Status == ProxyDeleteStatus.BindingsChanged)
                    {
                        var nextGen = Interlocked.Increment(ref _deleteProxyConfirmGen);
                        conflictNextGen = nextGen;
                        var notice = ShellLocalization.Tf(ActiveLocale, "dialog.deleteProxy.bindingsChanged", result.CurrentBoundProfileIds.Count);
                        _pendingDeleteProxy.Value = (id, name, result.CurrentBoundProfileIds, notice, nextGen);
                        return;
                    }

                    _pendingDeleteProxy.Value = null;
                    if (string.Equals(_newProfileProxyId.Peek(), deletedIdText, StringComparison.OrdinalIgnoreCase))
                    {
                        _newProfileProxyId.Value = CreateProfileDialogView.DirectProxyOptionValue;
                    }

                    if (string.Equals(_bulkProxySelection.Peek(), deletedIdText, StringComparison.OrdinalIgnoreCase))
                    {
                        _bulkProxySelection.Value = CreateProfileDialogView.DirectProxyOptionValue;
                    }

                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = result.Status == ProxyDeleteStatus.Deleted
                        ? ShellLocalization.Tf(ActiveLocale, "proxies.deleted", name)
                        : ShellLocalization.Tf(ActiveLocale, "proxies.alreadyDeleted", name);
                });

                if (conflictNextGen is { } expectedConflictGen)
                {
                    _deleteProxyCancelRef.Current?.Focus();
                    Root?.RequestAfterLayout(() =>
                    {
                        if (IsMounted && _pendingDeleteProxy.Peek() is { } current && current.Generation == expectedConflictGen)
                        {
                            _deleteProxyCancelRef.Current?.Focus();
                        }
                    });
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.DeleteProxyUiFailed(_logger, ex, id);
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _deleteProxyOpSeq) == opSeq)
                {
                    _deleteProxyBusy.Value = false;
                }
            });
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>执行多行代理批量导入并刷新代理池列表。</summary>
    /// <returns>批量导入完成后的异步任务。</returns>
    private async Task ImportBatchProxiesAsync()
    {
        if (_batchProxyBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        var raw = _batchProxyRaw.Peek();
        var preview = BatchProxyParser.ParseLines(raw);
        if (preview.ValidDrafts.Count == 0)
        {
            _batchProxyError.Value = ShellLocalization.T(ActiveLocale, "dialog.batchProxy.errEmpty");
            return;
        }

        _batchProxyBusy.Value = true;
        _batchProxyError.Value = null;
        try
        {
            var (outcome, updatedProxies) = await Task.Run(() => _controller.ImportBatchProxiesAsync(raw, ct), ct).ConfigureAwait(false);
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
                    CloseBatchProxyDialog();
                    _proxyItems.Value = updatedProxies;
                    _statusTone.Value = outcome.Errors.Count == 0 ? AlertTone.Success : AlertTone.Warning;
                    _statusMessage.Value = outcome.Errors.Count == 0
                        ? ShellLocalization.Tf(locale, "proxies.batchImported", outcome.ImportedCount)
                        : ShellLocalization.Tf(locale, "proxies.batchImportedPartial", outcome.ImportedCount, outcome.Errors.Count);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BatchProxyUiFailed(_logger, ex);
            FinishDialogActionWithError(_showBatchProxyDialog, _batchProxyBusy, _batchProxyError, ex.Message);
        }
    }

    /// <summary>结束一次弹窗操作并显示失败原因；用户已关闭弹窗时改为在页面顶部提示，避免失败被悄悄吞掉。</summary>
    /// <param name="dialogOpen">弹窗是否仍打开。</param>
    /// <param name="busy">该操作的忙碌状态。</param>
    /// <param name="dialogError">弹窗内的错误文本。</param>
    /// <param name="message">失败原因。</param>
    private void FinishDialogActionWithError(State<bool> dialogOpen, State<bool> busy, State<string?> dialogError, string message)
    {
        RunOnUi(() =>
        {
            if (!IsMounted)
            {
                return;
            }

            Reactive.Batch(() =>
            {
                busy.Value = false;
                if (dialogOpen.Peek())
                {
                    dialogError.Value = message;
                }
                else
                {
                    _statusTone.Value = AlertTone.Danger;
                    _statusMessage.Value = message;
                }
            });
        });
    }

    /// <summary>执行工作区加密导出或从加密备份文件原子恢复。</summary>
    /// <returns>导出或恢复完成后的异步任务。</returns>
    private async Task ExecuteBackupActionAsync()
    {
        if (_backupBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        var locale = ActiveLocale;
        var importMode = _backupImportMode.Peek();
        var filePath = _backupFilePath.Peek().Trim();
        var passphrase = _backupPassphrase.Peek();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _backupDialogError.Value = ShellLocalization.T(locale, "dialog.backup.errPathRequired");
            return;
        }

        if (string.IsNullOrEmpty(passphrase) || (!importMode && passphrase.Length < BackupArchiveCrypto.MinimumPassphraseLength))
        {
            _backupDialogError.Value = ShellLocalization.T(locale, "dialog.backup.errPassphraseShort");
            return;
        }

        var overwriteExisting = _backupConfirmOverwrite.Peek();
        _backupBusy.Value = true;
        _backupDialogError.Value = null;
        try
        {
            if (!importMode)
            {
                var includePasswords = _backupIncludePasswords.Peek();
                var counts = await Task.Run(
                    () => _controller.ExportBackupToFileAsync(filePath, passphrase, includePasswords, overwriteExisting, ct),
                    ct).ConfigureAwait(false);
                if (counts is not { } exported)
                {
                    FinishDialogActionWithError(
                        _showBackupDialog,
                        _backupBusy,
                        _backupDialogError,
                        ShellLocalization.Tf(ActiveLocale, "dialog.backup.confirmOverwrite", filePath));
                    RunOnUi(() => _backupConfirmOverwrite.Value = _showBackupDialog.Peek());
                    return;
                }

                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested || !IsMounted)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _backupBusy.Value = false;
                        CloseBackupDialog();
                        _statusTone.Value = AlertTone.Success;
                        _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "backup.exported", exported.ProfileCount, exported.ProxyCount, filePath);
                    });
                });
            }
            else
            {
                if (!File.Exists(filePath))
                {
                    FinishDialogActionWithError(
                        _showBackupDialog,
                        _backupBusy,
                        _backupDialogError,
                        ShellLocalization.T(ActiveLocale, "dialog.backup.errFileNotFound"));
                    return;
                }

                var outcome = await Task.Run(() => _controller.ImportBackupFromFileAsync(filePath, passphrase, ct), ct).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested || !IsMounted)
                    {
                        return;
                    }

                    Reactive.Batch(() =>
                    {
                        _backupBusy.Value = false;
                        CloseBackupDialog();
                        if (outcome.UpdatedProfiles is not null)
                        {
                            _profileItems.Value = outcome.UpdatedProfiles;
                        }

                        if (outcome.UpdatedProxies is not null)
                        {
                            _proxyItems.Value = outcome.UpdatedProxies;
                        }

                        (_statusTone.Value, _statusMessage.Value) = DescribeImportOutcome(ActiveLocale, outcome);
                    });
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            DesktopLog.BackupDecryptFailed(_logger, ex);
            FinishDialogActionWithError(
                _showBackupDialog,
                _backupBusy,
                _backupDialogError,
                ShellLocalization.T(ActiveLocale, "dialog.backup.errDecryptFailed"));
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.BackupActionFailed(_logger, ex);
            FinishDialogActionWithError(_showBackupDialog, _backupBusy, _backupDialogError, ex.Message);
        }
    }

    /// <summary>生成备份导入成功后的提示：列表刷新失败，或有环境换了新编号时改用警告样式并说明原因。</summary>
    /// <param name="locale">当前语言代码。</param>
    /// <param name="outcome">导入结果。</param>
    /// <returns>提示样式与正文。</returns>
    internal static (AlertTone Tone, string Message) DescribeImportOutcome(string locale, WorkspaceImportOutcome outcome)
    {
        var refreshed = string.IsNullOrWhiteSpace(outcome.RefreshWarning);
        var message = ShellLocalization.Tf(
            locale,
            refreshed ? "backup.imported" : "backup.importedRefreshWarning",
            outcome.Result.ImportedProfiles,
            outcome.Result.ImportedProxies);
        if (outcome.Result.ReidentifiedProfiles is not { Count: > 0 } renewed)
        {
            return (refreshed ? AlertTone.Success : AlertTone.Warning, message);
        }

        const int MaxNames = 5;
        var names = string.Join(", ", renewed.Take(MaxNames)) + (renewed.Count > MaxNames ? " …" : string.Empty);
        return (AlertTone.Warning, ShellLocalization.Tf(locale, "backup.reidentified", message, renewed.Count, names));
    }

    /// <summary>启动指定环境并打开离线指纹自检页。</summary>
    /// <param name="profile">目标浏览器环境。</param>
    /// <returns>启动流程完成后的异步任务。</returns>
    private async Task LaunchProfileCheckupAsync(BrowserProfile profile)
    {
        var locale = ActiveLocale;
        string checkupUrl;
        try
        {
            checkupUrl = _controller.GetCheckupUrl(locale, profile.Name, _darkTheme.Peek());
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            // 自检页要在本机开一个端口，可能因端口被占用或被拦截而失败。
            DesktopLog.LaunchUiFailed(_logger, ex, profile.Id);
            Notify(AlertTone.Danger, ShellLocalization.Tf(locale, "profiles.launch.failed", profile.Name, ex.Message));
            return;
        }

        if (_controller.IsProfileRunning(profile.Id))
        {
            Notify(AlertTone.Info, ShellLocalization.Tf(locale, "profiles.checkupAlreadyRunning", profile.Name, checkupUrl));
            return;
        }

        await LaunchProfileAsync(profile, checkupUrl).ConfigureAwait(false);
    }

    /// <summary>启动指定浏览器环境并展示状态反馈。</summary>
    /// <param name="profile">目标浏览器环境。</param>
    /// <param name="initialUrl">可选初始打开 URL。</param>
    /// <returns>启动完成后的异步任务。</returns>
    private async Task LaunchProfileAsync(BrowserProfile profile, string? initialUrl = null)
    {
        var kernel = _kernelInfo.Peek();
        if (kernel is null)
        {
            Notify(AlertTone.Warning, ShellLocalization.T(ActiveLocale, "profiles.launch.noKernel"));
            return;
        }

        var ct = GetLifecycleToken();
        SetLaunchingState(profile.Id, true);
        try
        {
            var result = await _controller.LaunchProfileAsync(profile, kernel, initialUrl, ct).ConfigureAwait(false);
            var locale = ActiveLocale;
            if (result.Succeeded && result.Session is not null)
            {
                string successMsg;
                if (!string.IsNullOrWhiteSpace(initialUrl))
                {
                    successMsg = ShellLocalization.Tf(locale, "profiles.checkupLaunched", profile.Name, result.Session.ProcessId);
                }
                else if (!string.IsNullOrWhiteSpace(result.Session.CdpHttpUrl))
                {
                    successMsg = ShellLocalization.Tf(
                        locale,
                        "profiles.launchedWithCdp",
                        profile.Name,
                        result.Session.ProcessId,
                        result.Session.Timezone,
                        result.Session.CdpHttpUrl);
                }
                else
                {
                    successMsg = ShellLocalization.Tf(locale, "profiles.launched", profile.Name, result.Session.ProcessId, result.Session.Timezone);
                }

                if (result.Session.StartupWarning is null)
                {
                    Notify(AlertTone.Success, successMsg);
                }
                else
                {
                    Notify(AlertTone.Warning, ShellLocalization.Tf(locale, "profiles.launch.egressGap", successMsg));
                }
            }
            else if (result.ExitCode == KernelSwitches.ConfigRejectedExitCode)
            {
                Notify(AlertTone.Danger, ShellLocalization.T(locale, "profiles.launch.configRejected"));
            }
            else
            {
                Notify(AlertTone.Danger, ShellLocalization.Tf(locale, "profiles.launch.failed", profile.Name, result.ErrorMessage ?? ShellLocalization.T(locale, "common.unknownError")));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.LaunchUiFailed(_logger, ex, profile.Id);
            Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "profiles.launch.failed", profile.Name, ex.Message));
        }
        finally
        {
            SetLaunchingState(profile.Id, false);
        }
    }

    /// <summary>停止运行中的指定浏览器环境并给出明确界面反馈。</summary>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="profileName">环境显示名称。</param>
    /// <returns>停止完成后的异步任务。</returns>
    private async Task StopProfileAsync(Guid profileId, string profileName)
    {
        var ct = GetLifecycleToken();
        try
        {
            var outcome = await _controller.StopProfileWithOutcomeAsync(profileId, ct).ConfigureAwait(false);
            switch (outcome)
            {
                case ProfileStopOutcome.Stopped:
                    Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "profiles.stopped", profileName));
                    break;
                case ProfileStopOutcome.NotRunning:
                    OnLauncherSessionsChanged(this, EventArgs.Empty);
                    Notify(AlertTone.Info, ShellLocalization.Tf(ActiveLocale, "profiles.alreadyStopped", profileName));
                    break;
                default:
                    OnLauncherSessionsChanged(this, EventArgs.Empty);
                    Notify(AlertTone.Danger, ShellLocalization.Tf(ActiveLocale, "profiles.stopFailed", profileName));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.StopUiFailed(_logger, ex, profileId);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>一键克隆指定浏览器环境（生成独立新 ID 并重摇噪声种子）。</summary>
    /// <param name="profile">源环境对象。</param>
    /// <returns>克隆完成后的异步任务。</returns>
    private async Task CloneProfileAsync(BrowserProfile profile)
    {
        var ct = GetLifecycleToken();
        try
        {
            var (cloned, updated) = await _controller.CloneProfileAsync(profile.Id, cancellationToken: ct).ConfigureAwait(false);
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
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "profiles.cloned", cloned.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.CreateProfileUiFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>将当前指纹编辑器表单中的指纹覆写、启动页、书签与扩展目录另存为可复用环境模板。</summary>
    /// <returns>保存完成后的异步任务。</returns>
    private async Task SaveCurrentFingerprintAsTemplateAsync()
    {
        if (_fingerprintDialogBusy.Peek())
        {
            return;
        }

        var form = _fingerprintForm.Peek();
        ProfileDraft draft;
        try
        {
            draft = form.BuildDraft();
        }
        catch (ArgumentException ex)
        {
            _fingerprintDialogError.Value = ex.Message;
            return;
        }

        var ct = GetLifecycleToken();
        var opSeq = Interlocked.Increment(ref _fingerprintOpSeq);
        _fingerprintDialogBusy.Value = true;
        _fingerprintDialogError.Value = null;
        try
        {
            var templateName = ShellLocalization.Tf(ActiveLocale, "dialog.fp.templateName", draft.Name);
            var tplDraft = new ProfileTemplateDraft(
                templateName,
                draft.Notes,
                draft.GroupName,
                draft.FingerprintOverrides,
                draft.StartupUrls,
                draft.Bookmarks,
                draft.ExtensionPaths);
            var (created, updatedTemplates) = await _controller.CreateTemplateAsync(tplDraft, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    if (Volatile.Read(ref _fingerprintOpSeq) == opSeq)
                    {
                        _fingerprintDialogBusy.Value = false;
                    }

                    _templateItems.Value = updatedTemplates;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "dialog.fp.templateSaved", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            RunOnUi(() =>
            {
                if (IsMounted && Volatile.Read(ref _fingerprintOpSeq) == opSeq)
                {
                    Reactive.Batch(() =>
                    {
                        _fingerprintDialogBusy.Value = false;
                        _fingerprintDialogError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>请用户确认删除创建弹窗中选中的模板。</summary>
    private void RequestDeleteSelectedTemplate()
    {
        if (!Guid.TryParse(_newProfileTemplateId.Peek(), out var templateId) ||
            _templateItems.Peek().FirstOrDefault(t => t.Id == templateId) is not { } template)
        {
            return;
        }

        var locale = ActiveLocale;
        Reactive.Batch(() =>
        {
            // 不叠加两层弹窗：先收起创建弹窗，确认框关闭后再回来，已填写的内容不变。
            _showCreateProfileDialog.Value = false;
            _confirmRequest.Value = new ConfirmRequest(
                ShellLocalization.T(locale, "confirm.deleteTemplate.title"),
                ShellLocalization.Tf(locale, "confirm.deleteTemplate.body", template.Name),
                ShellLocalization.T(locale, "common.delete"),
                () => { _ = DeleteTemplateAsync(templateId); },
                () => _showCreateProfileDialog.Value = true);
        });
    }

    /// <summary>删除指定的环境模板，并把创建弹窗的模板选择恢复为默认。</summary>
    /// <param name="templateId">模板标识。</param>
    /// <returns>删除完成后的异步任务。</returns>
    private async Task DeleteTemplateAsync(Guid templateId)
    {
        var ct = GetLifecycleToken();
        try
        {
            var updated = await _controller.DeleteTemplateAsync(templateId, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _templateItems.Value = updated;
                    _newProfileTemplateId.Value = CreateProfileDialogView.NoTemplateOptionValue;
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.CreateProfileUiFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _profileDialogError.Value = ex.Message;
                }
            });
        }
    }

    /// <summary>更新“正在启动中”防重入按钮状态集合。</summary>
    /// <param name="profileId">环境唯一标识。</param>
    /// <param name="isLaunching">是否正在启动。</param>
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
}

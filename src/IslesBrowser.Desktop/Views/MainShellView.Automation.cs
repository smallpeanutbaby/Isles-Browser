using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Automation;
using IslesBrowser.Desktop.Services;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// <see cref="MainShellView"/> 的自动化任务中心（运行回执历史刷新、一键重跑与轻量级本地定时任务 CRUD）分部实现。
/// </summary>
public sealed partial class MainShellView
{
    /// <summary>响应后台定时任务执行完成事件并刷新任务中心数据。</summary>
    /// <param name="sender">事件源。</param>
    /// <param name="e">事件参数。</param>
    private void OnAutomationScheduleExecuted(object? sender, EventArgs e)
    {
        _ = RefreshAutomationDataAsync();
    }

    /// <summary>异步刷新定时任务列表与运行回执历史。</summary>
    /// <returns>刷新完成后的异步任务。</returns>
    private async Task RefreshAutomationDataAsync()
    {
        var ct = GetLifecycleToken();
        try
        {
            var schedules = await _controller.ListAutomationSchedulesAsync(ct).ConfigureAwait(false);
            var runs = await _controller.ListAutomationRunsAsync(50, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationSchedules.Value = schedules;
                    _automationRuns.Value = runs;
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationTaskCenterFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
    }

    /// <summary>校验并保存新建本地定时自动化任务。</summary>
    /// <returns>创建完成后的异步任务。</returns>
    private async Task CreateAutomationScheduleAsync()
    {
        if (_automationBusy.Peek())
        {
            return;
        }

        if (!int.TryParse(_newScheduleInterval.Peek().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var interval) ||
            interval is < AutomationScheduleDraft.MinIntervalMinutes or > AutomationScheduleDraft.MaxIntervalMinutes)
        {
            _scheduleFormError.Value = ShellLocalization.T(ActiveLocale, "automation.schedule.errInvalidInterval");
            return;
        }

        var profileSelection = _newScheduleProfileId.Peek();
        Guid? profileId = Guid.TryParse(profileSelection, out var parsedProfile) ? parsedProfile : null;
        var targetGroup = profileId.HasValue ? null : _newScheduleInitialUrl.Peek();
        AutomationScheduleDraft draft;
        try
        {
            draft = new AutomationScheduleDraft(
                _newScheduleName.Peek(),
                _newScheduleScript.Peek(),
                profileId,
                targetGroup,
                interval,
                _newScheduleHeadless.Peek(),
                Enabled: true).NormalizeAndValidate();
        }
        catch (ArgumentException ex)
        {
            _scheduleFormError.Value = ex.Message;
            return;
        }

        var ct = GetLifecycleToken();
        _automationBusy.Value = true;
        _scheduleFormError.Value = null;
        try
        {
            var (created, schedules) = await _controller.CreateAutomationScheduleAsync(draft, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationBusy.Value = false;
                    _showCreateScheduleForm.Value = false;
                    _newScheduleName.Value = string.Empty;
                    _newScheduleScript.Value = string.Empty;
                    _newScheduleProfileId.Value = AutomationPageView.NoTargetProfileOptionValue;
                    _newScheduleInitialUrl.Value = string.Empty;
                    _newScheduleInterval.Value = "60";
                    _newScheduleHeadless.Value = true;
                    _scheduleFormError.Value = null;
                    _automationSchedules.Value = schedules;
                    _statusTone.Value = AlertTone.Success;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "automation.schedule.created", created.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationTaskCenterFailed(_logger, ex);
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    Reactive.Batch(() =>
                    {
                        _automationBusy.Value = false;
                        _scheduleFormError.Value = ex.Message;
                    });
                }
            });
        }
    }

    /// <summary>启用或暂停指定定时任务并更新界面。</summary>
    /// <param name="schedule">目标定时任务。</param>
    /// <param name="enabled">目标启用状态。</param>
    /// <returns>更新完成后的异步任务。</returns>
    private async Task ToggleAutomationScheduleAsync(AutomationSchedule schedule, bool enabled)
    {
        if (_automationBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _automationBusy.Value = true;
        try
        {
            var updated = await _controller.ToggleAutomationScheduleAsync(schedule.Id, enabled, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationSchedules.Value = updated;
                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = ShellLocalization.Tf(
                        ActiveLocale,
                        enabled ? "automation.schedule.toggledOn" : "automation.schedule.toggledOff",
                        schedule.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationTaskCenterFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _automationBusy.Value = false;
                }
            });
        }
    }

    /// <summary>删除指定定时任务并刷新任务列表。</summary>
    /// <param name="schedule">待删除的定时任务。</param>
    /// <returns>删除完成后的异步任务。</returns>
    private async Task DeleteAutomationScheduleAsync(AutomationSchedule schedule)
    {
        if (_automationBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _automationBusy.Value = true;
        try
        {
            var updated = await _controller.DeleteAutomationScheduleAsync(schedule.Id, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationSchedules.Value = updated;
                    _statusTone.Value = AlertTone.Info;
                    _statusMessage.Value = ShellLocalization.Tf(ActiveLocale, "automation.schedule.deleted", schedule.Name);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationTaskCenterFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _automationBusy.Value = false;
                }
            });
        }
    }

    /// <summary>立即触发执行指定定时任务并刷新任务状态与回执。</summary>
    /// <param name="schedule">目标定时任务。</param>
    /// <returns>执行完成后的异步任务。</returns>
    private async Task RunAutomationScheduleNowAsync(AutomationSchedule schedule)
    {
        if (_automationBusy.Peek())
        {
            return;
        }

        var ct = GetLifecycleToken();
        _automationBusy.Value = true;
        try
        {
            var (succeeded, exitCode, summary, schedules, runs) = await _controller.RunAutomationScheduleNowAsync(schedule.Id, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationSchedules.Value = schedules;
                    _automationRuns.Value = runs;
                    _statusTone.Value = succeeded ? AlertTone.Success : AlertTone.Danger;
                    _statusMessage.Value = succeeded
                        ? ShellLocalization.Tf(ActiveLocale, "automation.run.succeeded", schedule.Name)
                        : ShellLocalization.Tf(ActiveLocale, "automation.run.failed", schedule.Name, exitCode, summary);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationTaskCenterFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _automationBusy.Value = false;
                }
            });
        }
    }

    /// <summary>从单任务运行回执一键重跑对应自动化脚本。</summary>
    /// <param name="receipt">目标历史回执记录。</param>
    /// <returns>重跑完成后的异步任务。</returns>
    private async Task RerunAutomationReceiptAsync(AutomationRunRecord receipt)
    {
        if (_automationBusy.Peek() || receipt.ProfileId is not Guid profileId || string.IsNullOrWhiteSpace(receipt.ScriptPath))
        {
            return;
        }

        var ct = GetLifecycleToken();
        var label = Path.GetFileName(receipt.ScriptPath);
        _automationBusy.Value = true;
        try
        {
            var (succeeded, exitCode, summary, runs) = await _controller
                .RunAutomationScriptAsync(receipt.ScriptPath, profileId, headless: false, ct)
                .ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (ct.IsCancellationRequested || !IsMounted)
                {
                    return;
                }

                Reactive.Batch(() =>
                {
                    _automationRuns.Value = runs;
                    _statusTone.Value = succeeded ? AlertTone.Success : AlertTone.Danger;
                    _statusMessage.Value = succeeded
                        ? ShellLocalization.Tf(ActiveLocale, "automation.run.succeeded", label)
                        : ShellLocalization.Tf(ActiveLocale, "automation.run.failed", label, exitCode, summary);
                });
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsRecoverableUiException(ex))
        {
            DesktopLog.AutomationTaskCenterFailed(_logger, ex);
            Notify(AlertTone.Danger, ex.Message);
        }
        finally
        {
            RunOnUi(() =>
            {
                if (IsMounted)
                {
                    _automationBusy.Value = false;
                }
            });
        }
    }
}

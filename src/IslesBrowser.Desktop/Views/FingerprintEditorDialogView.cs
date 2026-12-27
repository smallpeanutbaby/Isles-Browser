using System.Globalization;
using AwA.Arc;
using AwAUI.UI;
using IslesBrowser.Core.Environments;
using IslesBrowser.Core.Fingerprints;
using IslesBrowser.Core.Proxies;
using IslesBrowser.Desktop.Services;
using ArcButton = AwA.Arc.Button;
using ArcDialog = AwA.Arc.Dialog;
using ArcDialogContent = AwA.Arc.DialogContent;
using ArcDialogDescription = AwA.Arc.DialogDescription;
using ArcDialogTitle = AwA.Arc.DialogTitle;
using ArcInput = AwA.Arc.Input;
using ArcSelect = AwA.Arc.Select;
using ArcSelectOption = AwA.Arc.SelectOption;
using ArcTextarea = AwA.Arc.Textarea;

namespace IslesBrowser.Desktop.Views;

/// <summary>
/// 构建“自定义指纹细粒度微调”模态对话框，支持对单个环境的硬件（GPU/WebGPU/CPU/内存/分辨率/DPR）、
/// 地区/时区/语言/经纬度、WebRTC IPv4、网络类型、电池状态及确定性微扰种子进行实时预检与持久化编辑。
/// </summary>
internal static class FingerprintEditorDialogView
{
    /// <summary>
    /// 生成自定义指纹微调对话框节点。
    /// </summary>
    /// <param name="locale">当前生效语言代码。</param>
    /// <param name="profile">正在编辑的目标浏览器环境（为空表示关闭）。</param>
    /// <param name="form">当前表单状态。</param>
    /// <param name="proxies">可供绑定的上游代理列表。</param>
    /// <param name="kernelVersion">当前内核版本（用于实时预览）。</param>
    /// <param name="isProfileRunning">目标环境当前是否正在运行。</param>
    /// <param name="error">保存时的错误信息。</param>
    /// <param name="busy">是否正在保存中。</param>
    /// <param name="onReload">放弃当前输入并载入最新配置的回调；仅在配置已被别处修改时提供，否则为 <see langword="null"/>。</param>
    /// <param name="onOpenChanged">弹窗开关状态变更回调。</param>
    /// <param name="onFormChanged">表单状态变更回调。</param>
    /// <param name="onSaveAsTemplate">将当前表单配置另存为复用模板回调。</param>
    /// <param name="onSubmit">保存提交回调。</param>
    /// <returns>模态对话框节点。</returns>
    public static ArcDialog Build(
        string locale,
        BrowserProfile? profile,
        FingerprintFormState form,
        IReadOnlyList<ProxyServer> proxies,
        string? kernelVersion,
        bool isProfileRunning,
        string? error,
        bool busy,
        Action? onReload,
        Action<bool> onOpenChanged,
        Action<FingerprintFormState> onFormChanged,
        Action onSaveAsTemplate,
        Action onSubmit)
    {
        var open = profile is not null;
        var autoLabel = ShellLocalization.T(locale, "dialog.fp.auto");

        var proxyOptions = new List<ArcSelectOption>
        {
            new(
                CreateProfileDialogView.DirectProxyOptionValue,
                ShellLocalization.T(locale, "profiles.proxyDirect"),
                ShellLocalization.T(locale, "dialog.profile.proxyDirectDesc"),
                null,
                true),
        };
        foreach (var proxy in proxies)
        {
            proxyOptions.Add(new ArcSelectOption(
                proxy.Id.ToString("D"),
                $"{proxy.Name} ({proxy.Protocol.ToString().ToUpperInvariant()})",
                proxy.EndpointDisplay,
                null,
                true));
        }

        var gpuOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, autoLabel, ShellLocalization.T(locale, "dialog.fp.autoDeterministic"), null, true),
        };
        foreach (var gpu in FingerprintPersonaGenerator.GpuPresets)
        {
            gpuOptions.Add(new ArcSelectOption(gpu.Id, gpu.DisplayName, $"{gpu.WebGpuVendor} / {gpu.WebGpuArchitecture}", null, true));
        }

        var webGpuOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.WebGpuMatchValue, ShellLocalization.T(locale, "dialog.fp.webgpuMatch"), null, null, true),
            new(FingerprintFormState.WebGpuDisabledValue, ShellLocalization.T(locale, "dialog.fp.webgpuDisabled"), null, null, true),
        };

        var cpuOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, autoLabel, null, null, true),
        };
        foreach (var cores in new[] { "4", "6", "8", "12", "16", "24", "32" })
        {
            cpuOptions.Add(new ArcSelectOption(cores, ShellLocalization.Tf(locale, "dialog.fp.cpuCores", cores), null, null, true));
        }

        if (!string.IsNullOrWhiteSpace(form.CpuCores) &&
            !string.Equals(form.CpuCores, FingerprintFormState.AutoOptionValue, StringComparison.Ordinal) &&
            !cpuOptions.Any(o => string.Equals(o.Value, form.CpuCores, StringComparison.Ordinal)))
        {
            cpuOptions.Add(new ArcSelectOption(form.CpuCores, ShellLocalization.Tf(locale, "dialog.fp.cpuCores", form.CpuCores), null, null, true));
        }

        var memOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, autoLabel, null, null, true),
            new("2", "2 GB", null, null, true),
            new("4", "4 GB", null, null, true),
            new("8", "8 GB", null, null, true),
            new("16", "16 GB", null, null, true),
            new("32", "32 GB", null, null, true),
        };

        var resolutionOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, autoLabel, null, null, true),
            new("1920x1080", "1920 × 1080 (FHD)", null, null, true),
            new("2560x1440", "2560 × 1440 (QHD)", null, null, true),
            new("1680x1050", "1680 × 1050", null, null, true),
            new("1440x900", "1440 × 900", null, null, true),
            new("3840x2160", "3840 × 2160 (4K)", null, null, true),
            new(FingerprintFormState.CustomResolutionValue, ShellLocalization.T(locale, "dialog.fp.customRes"), null, null, true),
        };

        var dprOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, autoLabel, null, null, true),
            new("1", "1.0x", null, null, true),
            new("1.25", "1.25x", null, null, true),
            new("1.5", "1.5x", null, null, true),
            new("2", "2.0x", null, null, true),
        };
        if (!string.IsNullOrWhiteSpace(form.DevicePixelRatio) &&
            !string.Equals(form.DevicePixelRatio, FingerprintFormState.AutoOptionValue, StringComparison.Ordinal) &&
            !dprOptions.Any(o => string.Equals(o.Value, form.DevicePixelRatio, StringComparison.Ordinal)))
        {
            dprOptions.Add(new ArcSelectOption(form.DevicePixelRatio, $"{form.DevicePixelRatio}x", null, null, true));
        }

        var regionOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, ShellLocalization.T(locale, "dialog.fp.regionAuto"), null, null, true),
            new("US", "US (en-US · America/New_York)", null, null, true),
            new("GB", "GB (en-GB · Europe/London)", null, null, true),
            new("DE", "DE (de-DE · Europe/Berlin)", null, null, true),
            new("JP", "JP (ja-JP · Asia/Tokyo)", null, null, true),
            new("SG", "SG (en-SG · Asia/Singapore)", null, null, true),
            new("HK", "HK (zh-TW · Asia/Hong_Kong)", null, null, true),
            new("TW", "TW (zh-TW · Asia/Taipei)", null, null, true),
            new("CN", "CN (zh-CN · Asia/Shanghai)", null, null, true),
        };

        var netOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, $"{autoLabel} (4g)", null, null, true),
            new("4g", "4g", null, null, true),
            new("3g", "3g", null, null, true),
            new("2g", "2g", null, null, true),
            new("slow-2g", "slow-2g", null, null, true),
        };

        var batteryOptions = new List<ArcSelectOption>
        {
            new(FingerprintFormState.AutoOptionValue, autoLabel, null, null, true),
            new(FingerprintFormState.BatteryChargingValue, ShellLocalization.T(locale, "dialog.fp.batteryCharging"), null, null, true),
            new(FingerprintFormState.BatteryDischargingValue, ShellLocalization.T(locale, "dialog.fp.batteryDischarging"), null, null, true),
        };

        var bodyChildren = new List<Node>();

        if (!string.IsNullOrWhiteSpace(error))
        {
            bodyChildren.Add(new Text(error) { Class = "isles-dialog-error" });
        }

        if (onReload is not null)
        {
            bodyChildren.Add(new ArcButton
            {
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Disabled = busy,
                OnClick = _ => onReload(),
                Children = [new Text(ShellLocalization.T(locale, "dialog.fp.reloadLatest"))],
            });
        }

        if (isProfileRunning)
        {
            bodyChildren.Add(new Text(ShellLocalization.T(locale, "dialog.fp.runningNotice")) { Class = "isles-field-hint" });
        }

        // 实时生效预览条（带 C++ 镜像规则预检）
        if (profile is not null)
        {
            var (preview, previewErr) = WorkspaceController.PreviewEffectivePersona(profile, form, kernelVersion);
            if (preview is not null)
            {
                var webGpuSummary = preview.NoWebGpuAdapter
                    ? ShellLocalization.T(locale, "dialog.fp.previewNoWebGpu")
                    : $"{preview.WebGpuVendor}/{preview.WebGpuArchitecture}";
                var summary = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} ({1}) · {2}×{3} @{4:0.##}x · {5}C/{6}GB · {7} · {8}",
                    preview.WebGlVendor,
                    webGpuSummary,
                    preview.ScreenWidth,
                    preview.ScreenHeight,
                    preview.DevicePixelRatio,
                    preview.HardwareConcurrency,
                    preview.DeviceMemory,
                    preview.Timezone,
                    preview.Locale);

                bodyChildren.Add(new Div
                {
                    Class = "isles-fp-preview",
                    Children =
                    [
                        new Text(ShellLocalization.T(locale, "dialog.fp.previewTitle")) { Class = "isles-field-label" },
                        new Text(summary) { Class = "isles-field-hint" },
                    ],
                });
            }
            else if (!string.IsNullOrWhiteSpace(previewErr))
            {
                bodyChildren.Add(new Text(previewErr) { Class = "isles-dialog-error" });
            }
        }

        // 1. 基础信息
        bodyChildren.Add(new Text(ShellLocalization.T(locale, "dialog.fp.secBasic")) { Class = "isles-fp-section-title" });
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
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.profile.nameLabel"),
                            ShellLocalization.T(locale, "dialog.profile.namePlaceholder"),
                            form.Name,
                            v => onFormChanged(form with { Name = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.profile.groupLabel"),
                            ShellLocalization.T(locale, "dialog.profile.groupPlaceholder"),
                            form.GroupName,
                            v => onFormChanged(form with { GroupName = v })),
                    ],
                },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.profile.proxyLabel"),
                            form.ProxySelection,
                            proxyOptions,
                            v => onFormChanged(form with { ProxySelection = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.profile.notesLabel"),
                            ShellLocalization.T(locale, "dialog.profile.notesPlaceholder"),
                            form.Notes,
                            v => onFormChanged(form with { Notes = v })),
                    ],
                },
            ],
        });

        // 2. 硬件与屏幕
        bodyChildren.Add(new Text(ShellLocalization.T(locale, "dialog.fp.secHardware")) { Class = "isles-fp-section-title" });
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
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.gpuLabel"),
                            form.GpuPreset,
                            gpuOptions,
                            v => onFormChanged(form with { GpuPreset = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.webgpuLabel"),
                            form.WebGpuMode,
                            webGpuOptions,
                            v => onFormChanged(form with { WebGpuMode = v })),
                    ],
                },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.cpuLabel"),
                            form.CpuCores,
                            cpuOptions,
                            v => onFormChanged(form with { CpuCores = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.memoryLabel"),
                            form.DeviceMemory,
                            memOptions,
                            v => onFormChanged(form with { DeviceMemory = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.dprLabel"),
                            form.DevicePixelRatio,
                            dprOptions,
                            v => onFormChanged(form with { DevicePixelRatio = v })),
                    ],
                },
            ],
        });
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
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.resLabel"),
                            form.ResolutionPreset,
                            resolutionOptions,
                            v => onFormChanged(form with { ResolutionPreset = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.maxTouchLabel"),
                            "0",
                            form.MaxTouchPoints,
                            v => onFormChanged(form with { MaxTouchPoints = v })),
                    ],
                },
            ],
        });

        if (string.Equals(form.ResolutionPreset, FingerprintFormState.CustomResolutionValue, StringComparison.Ordinal))
        {
            bodyChildren.Add(new Div
            {
                Class = "isles-form-row",
                Children =
                [
                    new Div
                    {
                        Class = "isles-form-col",
                        Children =
                        [
                            BuildInputField(
                                ShellLocalization.T(locale, "dialog.fp.customWidthLabel"),
                                "1920",
                                form.CustomWidth,
                                v => onFormChanged(form with { CustomWidth = v })),
                        ],
                    },
                    new Div
                    {
                        Class = "isles-form-col",
                        Children =
                        [
                            BuildInputField(
                                ShellLocalization.T(locale, "dialog.fp.customHeightLabel"),
                                "1080",
                                form.CustomHeight,
                                v => onFormChanged(form with { CustomHeight = v })),
                        ],
                    },
                ],
            });
        }

        // 3. 地区、时区、语言与网络
        bodyChildren.Add(new Text(ShellLocalization.T(locale, "dialog.fp.secRegion")) { Class = "isles-fp-section-title" });
        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.regionLabel"),
                            form.RegionCode,
                            regionOptions,
                            v => onFormChanged(form with { RegionCode = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.netLabel"),
                            form.NetEffectiveType,
                            netOptions,
                            v => onFormChanged(form with { NetEffectiveType = v })),
                    ],
                },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.tzLabel"),
                            "America/Los_Angeles",
                            form.Timezone,
                            v => onFormChanged(form with { Timezone = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.localeLabel"),
                            "en-US / ja-JP",
                            form.Locale,
                            v => onFormChanged(form with { Locale = v })),
                    ],
                },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.latLabel"),
                            "34.0522",
                            form.Latitude,
                            v => onFormChanged(form with { Latitude = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.lonLabel"),
                            "-118.2437",
                            form.Longitude,
                            v => onFormChanged(form with { Longitude = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.webrtcIpLabel"),
                            "198.51.100.42",
                            form.WebRtcPublicIp,
                            v => onFormChanged(form with { WebRtcPublicIp = v })),
                    ],
                },
            ],
        });

        // 4. 微扰种子与电池
        bodyChildren.Add(new Text(ShellLocalization.T(locale, "dialog.fp.secNoise")) { Class = "isles-fp-section-title" });
        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.canvasSeedLabel"),
                            autoLabel,
                            form.CanvasSeed,
                            v => onFormChanged(form with { CanvasSeed = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.rectsSeedLabel"),
                            autoLabel,
                            form.ClientRectsSeed,
                            v => onFormChanged(form with { ClientRectsSeed = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.audioSeedLabel"),
                            autoLabel,
                            form.AudioSeed,
                            v => onFormChanged(form with { AudioSeed = v })),
                    ],
                },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-form-row",
            Children =
            [
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildSelectField(
                            ShellLocalization.T(locale, "dialog.fp.batteryModeLabel"),
                            form.BatteryMode,
                            batteryOptions,
                            v => onFormChanged(form with { BatteryMode = v })),
                    ],
                },
                new Div
                {
                    Class = "isles-form-col",
                    Children =
                    [
                        BuildInputField(
                            ShellLocalization.T(locale, "dialog.fp.batteryLevelLabel"),
                            "0.0 - 1.0",
                            form.BatteryLevel,
                            v => onFormChanged(form with { BatteryLevel = v })),
                    ],
                },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-fp-seed-actions",
            Children =
            [
                new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    Disabled = busy,
                    OnClick = _ => onFormChanged(form.WithHardwareArchetype(HardwareProfileCorpus.SampleWeightedRandom())),
                    Children = [new Text(ShellLocalization.T(locale, "dialog.fp.sampleHardware"))],
                },
                new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    Disabled = busy,
                    OnClick = _ => onFormChanged(form.WithRerolledSeeds()),
                    Children = [new Text(ShellLocalization.T(locale, "dialog.fp.rerollSeeds"))],
                },
                new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    Disabled = busy,
                    OnClick = _ => onFormChanged(form.WithResetFingerprint()),
                    Children = [new Text(ShellLocalization.T(locale, "dialog.fp.resetAuto"))],
                },
                new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    Disabled = busy,
                    OnClick = _ => onSaveAsTemplate(),
                    Children = [new Text(ShellLocalization.T(locale, "dialog.fp.saveAsTemplate"))],
                },
            ],
        });

        // 5. 启动页与预置书签
        bodyChildren.Add(new Text(ShellLocalization.T(locale, "dialog.fp.secStartup")) { Class = "isles-fp-section-title" });
        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "dialog.fp.startupUrlsLabel")) { Class = "isles-field-label" },
                new ArcTextarea
                {
                    Rows = 3,
                    Placeholder = ShellLocalization.T(locale, "dialog.fp.startupUrlsPlaceholder"),
                    Value = form.StartupUrlsText,
                    ValueChanged = v => onFormChanged(form with { StartupUrlsText = v }),
                },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "dialog.fp.bookmarksLabel")) { Class = "isles-field-label" },
                new ArcTextarea
                {
                    Rows = 3,
                    Placeholder = ShellLocalization.T(locale, "dialog.fp.bookmarksPlaceholder"),
                    Value = form.BookmarksText,
                    ValueChanged = v => onFormChanged(form with { BookmarksText = v }),
                },
                new Text(ShellLocalization.T(locale, "dialog.fp.bookmarksHint")) { Class = "isles-field-hint" },
            ],
        });
        bodyChildren.Add(new Div
        {
            Class = "isles-field",
            Children =
            [
                new Text(ShellLocalization.T(locale, "dialog.fp.extensionsLabel")) { Class = "isles-field-label" },
                new ArcTextarea
                {
                    Rows = 3,
                    Placeholder = ShellLocalization.T(locale, "dialog.fp.extensionsPlaceholder"),
                    Value = form.ExtensionPathsText,
                    ValueChanged = v => onFormChanged(form with { ExtensionPathsText = v }),
                },
                new Text(ShellLocalization.T(locale, "dialog.fp.extensionsHint")) { Class = "isles-field-hint" },
            ],
        });

        return new ArcDialog
        {
            Open = open,
            OpenChanged = onOpenChanged,
            Modal = true,
            Children =
            [
                new ArcDialogContent
                {
                    ShowCloseButton = false,
                    Class = "isles-dialog-card p-0 gap-0 max-w-[660px] overflow-hidden",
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
                                        new ArcDialogTitle { Children = [new Text(ShellLocalization.T(locale, "dialog.fp.title"))] },
                                        new ArcDialogDescription { Children = [new Text(ShellLocalization.T(locale, "dialog.fp.desc"))] },
                                    ],
                                },
                                DialogCloseButton.Build(locale, () => onOpenChanged(false)),
                            ],
                        },
                        new Div { Class = "isles-dialog-body isles-dialog-body-scroll isles-form", Children = [.. bodyChildren] },
                        new Div
                        {
                            Class = "isles-dialog-foot",
                            Children =
                            [
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Secondary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = _ => onOpenChanged(false),
                                    Children = [new Text(ShellLocalization.T(locale, "common.cancel"))],
                                },
                                new ArcButton
                                {
                                    Variant = ButtonVariant.Primary,
                                    Size = ControlSize.Small,
                                    Disabled = busy,
                                    OnClick = _ => onSubmit(),
                                    Children = [new Text(ShellLocalization.T(locale, "dialog.fp.submit"))],
                                },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    /// <summary>构建带标签的单行输入框字段。</summary>
    /// <param name="label">字段标题。</param>
    /// <param name="placeholder">占位提示文本。</param>
    /// <param name="value">当前值。</param>
    /// <param name="onChanged">变更回调。</param>
    /// <returns>字段容器节点。</returns>
    private static Div BuildInputField(string label, string placeholder, string value, Action<string> onChanged) =>
        new()
        {
            Class = "isles-field",
            Children =
            [
                new Text(label) { Class = "isles-field-label" },
                new ArcInput
                {
                    Size = ControlSize.Medium,
                    Placeholder = placeholder,
                    Value = value,
                    ValueChanged = onChanged,
                },
            ],
        };

    /// <summary>构建带标签的下拉选择框字段。</summary>
    /// <param name="label">字段标题。</param>
    /// <param name="value">当前选中值。</param>
    /// <param name="options">候选选项列表。</param>
    /// <param name="onChanged">选中值变更回调。</param>
    /// <returns>字段容器节点。</returns>
    private static Div BuildSelectField(string label, string value, List<ArcSelectOption> options, Action<string> onChanged) =>
        new()
        {
            Class = "isles-field",
            Children =
            [
                new Text(label) { Class = "isles-field-label" },
                new ArcSelect
                {
                    Size = ControlSize.Medium,
                    Value = value,
                    Options = options,
                    ValueChanged = onChanged,
                },
            ],
        };
}

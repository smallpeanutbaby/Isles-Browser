<div align="center">

# Isles Browser

**开源、本地优先、壳核分离的防检测指纹浏览器**

基于 **.NET 10**、**AwAUI + AwA.Arc**、**SQLite** 与深度加固的 **Chromium 159** 补丁体系构建  
MIT 开源 · 零云端上报 · 零 AGPL 依赖 · 支持 4 国语言实时切换

[![License: MIT](https://img.shields.io/badge/License-MIT-black.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Chromium](https://img.shields.io/badge/Chromium-159.0.8154.59-4285F4.svg)](kernel/patches/CHROMIUM_VERSION)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6.svg)](#快速开始)

**简体中文** · [English](README.en.md)

</div>

---

> **声明**：Isles Browser 是完全独立的个人开源项目，与 Google LLC 或 The Fury Authors 没有任何从属、背书或赞助关系。详细许可、商标与第三方声明见 [NOTICE](NOTICE) 与 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 核心特性

- **壳核分离与独立品牌内核**：基于 Chromium `159.0.8154.59`，集成 56 个有序补丁（[series](kernel/patches/series)），包含独立品牌（`isles-0020-branding.patch`）、原创多分辨率图标（`isles-0023-app-icon.patch`）以及严格的防指纹泄漏加固。
- **失败关闭（Fail-Closed）安全边界**：内核默认拒绝无指纹配置或非法配置启动（退出码 `78`，绝不悄悄退回宿主机真实指纹）；WebRTC 在渲染进程与网络服务层设置双重闸门，彻底阻断绕过代理的 UDP 通信。
- **零落盘、零命令行泄露的匿名管道注入**：指纹人格 JSON 与每环境独立的 32 字节 `os_crypt` Cookie 加密密钥全部通过 Windows 匿名管道配合 `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` 精确句柄白名单注入内核进程，不写临时文件、不出现在进程 `argv` 中。
- **确定性指纹人格引擎**：同一环境跨重启保持 Canvas / 字形推进量（`isles-0018`）/ WebAudio 种子、WebGL & WebGPU 一致性硬件参数（`isles-0017`）与屏幕参数稳定，并可根据出口 IP 自动对齐时区、语言、经纬度、语音列表（`isles-0016`）与字体隐藏规则。
- **内置防 DNS 泄露本地 SOCKS5 中继**：每个代理环境自动在 `127.0.0.1` 随机端口拉起独立 RFC 1928 SOCKS5 中继，向下承接 Chromium 并配合 `--host-resolver-rules` 杜绝本机 DNS 解析，向上支持 SOCKS5 / HTTP / HTTPS 代理与认证，代理密码使用 Windows DPAPI（`CurrentUser`）加密保存。
- **极简无边框桌面端 & 4 语种实时切换**：基于 [AwAUI](https://github.com/AwAUI/AwAUI) 与 [AwA.Arc](https://github.com/AwAUI/AwA.Arc) 打造的无边框一体化现代界面，支持浅/深色主题与 **简体中文 / 繁體中文 / English / 日本語**（含跟随系统）无重启即时切换。
- **严格工程化质量门禁**：全方案启用 `TreatWarningsAsErrors=true`、`AnalysisLevel=latest-recommended`、`StyleCop.Analyzers` 全量 XML 注释与单文件单类型约束，附带 69 项单元测试、合规守卫测试与 CI 工作流。

## 架构总览

```mermaid
flowchart LR
    UI["IslesBrowser.Desktop<br/>AwAUI + AwA.Arc 无边框客户端<br/>多语言 / 主题 / 环境与代理管理"]
    CORE["IslesBrowser.Core<br/>领域模型 / 确定性人格引擎<br/>代理串解析 / 严格预检"]
    INFRA["IslesBrowser.Infrastructure<br/>SQLite / DPAPI 密钥库<br/>本地 SOCKS5 中继 / 匿名管道启动器"]
    KERNEL["Isles Chromium 159 内核<br/>56 个防检测补丁 + 动态 ffmpeg.dll<br/>Fail-Closed 退出码 78"]

    UI --> CORE
    UI --> INFRA
    INFRA --> CORE
    INFRA -->|"匿名管道: 指纹 JSON + 32B os_crypt 密钥<br/>127.0.0.1 SOCKS5 中继 + 隔离 user-data"| KERNEL
```

## 快速开始

### 环境要求

- Windows 10 / 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（由 [global.json](global.json) 锁定）
- Git 与 PowerShell 5.1+

### 构建与运行桌面端

```powershell
# 1. 克隆仓库
git clone https://github.com/smallpeanutbaby/Isles-Browser.git
cd Isles-Browser

# 2. Release 构建（含全量分析器与 StyleCop 文档检查）
dotnet build IslesBrowser.sln --configuration Release

# 3. 运行全部单元测试与开源合规守卫测试
dotnet test IslesBrowser.sln --configuration Release --no-build

# 4. 校验内核补丁配置键覆盖一致性
powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 5. 启动桌面客户端
dotnet run --project src/IslesBrowser.Desktop --configuration Release
```

> **便携模式**：支持传入 `--data-dir <自定义目录>` 指定隔离数据目录（默认保存在 `%LOCALAPPDATA%\IslesBrowser`），便于多目录隔离或绿色便携运行。

## 编译并同步浏览器内核

仓库不提交数百 MB 的编译产物二进制文件。请在短纯 ASCII 路径（例如 `D:\chromium`）下拉取与编译 Chromium：

```powershell
# 1. 拉取锁定的 Chromium 源码（159.0.8154.59）
powershell -ExecutionPolicy Bypass -File kernel\scripts\fetch-chromium.ps1 -Root D:\chromium

# 2. 按顺序打上全部 56 个补丁并校验配置键
powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Src D:\chromium\src
powershell -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 3. 编译内核（二选一，建议根据内存通过 -Jobs 控制并发数，如 64GB 内存可用 -Jobs 14）
#    - windows-x64-oss : 纯开源编解码（无 H.264/AAC，适合无专利顾虑的公开发行）
#    - windows-x64-full: 含 H.264/AAC 完整编解码（适合个人本地自编译使用）
powershell -ExecutionPolicy Bypass -File kernel\scripts\build.ps1 -Config windows-x64-oss -Src D:\chromium\src -Jobs 14

# 4. 校验并同步运行时文件（含独立 ffmpeg.dll 与 kernel.json）到 kernel\current\
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -From D:\chromium\src\out\windows-x64-oss
```

同步完成后直接启动桌面客户端即可自动探测 `kernel\current\chrome.exe`（也可在客户端「设置」页手动指向任意已编译内核目录，或通过环境变量 `ISLES_KERNEL_PATH` 指定）。

更多内核构建细节请参阅 [kernel/README.md](kernel/README.md)。

## 多语言（i18n）与翻译贡献

桌面端内置 4 套嵌入式 JSON 语言词条，位于 `src/IslesBrowser.Desktop/Localization/Locales/`：

| 语言代码 | 显示名称 | 词条文件 |
|---|---|---|
| `zh-CN` | 简体中文 | [zh-CN.json](src/IslesBrowser.Desktop/Localization/Locales/zh-CN.json) |
| `zh-TW` | 繁體中文 | [zh-TW.json](src/IslesBrowser.Desktop/Localization/Locales/zh-TW.json) |
| `en-US` | English | [en-US.json](src/IslesBrowser.Desktop/Localization/Locales/en-US.json) |
| `ja-JP` | 日本語 | [ja-JP.json](src/IslesBrowser.Desktop/Localization/Locales/ja-JP.json) |

新增一门语言只需两步：
1. 在 `src/IslesBrowser.Desktop/Localization/Locales/` 新增对应的 `<bcp47>.json` 文件；
2. 在 [AppLocalizer.cs](src/IslesBrowser.Desktop/Localization/AppLocalizer.cs) 中注册语言元数据与区域映射，运行 `dotnet test` 即可由 [AppLocalizerTests.cs](tests/IslesBrowser.Tests/Localization/AppLocalizerTests.cs) 自动校验词条键与 `{0}`/`{1}` 占位符 100% 一致。

## 项目结构

```text
Isles-Browser/
├── LICENSE                             # MIT 主许可证
├── NOTICE                              # Chromium / LGPL FFmpeg / Fury BSD-3 / 商标与编解码声明
├── THIRD-PARTY-NOTICES.md              # 桌面端全部直接与传递依赖第三方许可全文
├── CONTRIBUTING.md                     # 贡献指南、编码规范与补丁准则
├── SECURITY.md                         # 本地安全模型与漏洞披露说明
├── .github/workflows/                  # CI 自动构建测试与内核编译模板
├── src/
│   ├── IslesBrowser.Core/              # 纯领域模型、指纹人格生成与校验、代理串解析、运行时接口
│   ├── IslesBrowser.Infrastructure/    # SQLite、DPAPI 密钥保护、SOCKS5 中继、出口探测、Win32 管道启动器
│   └── IslesBrowser.Desktop/           # AwAUI + AwA.Arc 无边框桌面端与嵌入式多语言资源
├── kernel/
│   ├── patches/fury/                   # 未修改的 Fury core/patches/ v0.10.3（仅 BSD-3-Clause）
│   ├── patches/isles/                  # Isles 独立品牌、原创图标与防泄漏加固补丁
│   ├── args/                           # windows-x64-oss.gn & windows-x64-full.gn
│   └── scripts/                        # 拉取源码、打补丁、键校验、编译与原子同步脚本
└── tests/
    └── IslesBrowser.Tests/             # xUnit v3 单元测试、本地中继测试、多语言校验与合规守卫
```

## 开源许可与合规说明

| 组件 | 许可证 | 说明 |
|---|---|---|
| 桌面客户端自研代码（`src/`、`tests/`） | **MIT** | 完整协议见 [LICENSE](LICENSE) |
| 桌面端依赖（AwAUI、AwA.Arc、SQLite 等） | MIT / Apache-2.0 / ISC / Public Domain / Unicode V3 | 零 GPL/LGPL/AGPL 依赖；构建输出自动附带 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) |
| Chromium 上游内核 | BSD-3-Clause + 上游第三方许可 | 编译后见浏览器内 `chrome://credits` |
| FFmpeg（内核内置） | LGPL-2.1-or-later | 两套 GN 均开启 `is_component_ffmpeg = true`，动态链接为独立 `ffmpeg.dll` |
| Fury 补丁集（`kernel/patches/fury/`） | **BSD-3-Clause**（仅 `core/patches/` v0.10.3） | 完整保留 [fury/LICENSE](kernel/patches/fury/LICENSE)，不包含任何 AGPL 模块，已排除 `0900-branding.patch` |
| Widevine CDM | Google 专有软件（**永不包含**） | 始终保持 `bundle_widevine_cdm = false`，永不打包或再分发 |

## 开发路线图

- [x] **第 1 步**：完整工程化骨架、MIT/NOTICE/LGPL-FFmpeg 合规门禁、独立品牌与原创图标内核补丁、SQLite 与 DPAPI 持久化、无边框 AwAUI + AwA.Arc 桌面端与 4 语种多语言。
- [x] **第 2 步**：确定性指纹人格引擎与预检、每环境独立 32 字节 `os_crypt` 密钥库、本地防 DNS 泄露 SOCKS5 中继、出口 IP 自动探测、Win32 匿名管道内核启动器与实时会话管理。
- [ ] **第 3 步**：内置离线指纹自检页（Main Frame / Worker / iframe / WebGL / WebGPU / 字体 / WebRTC / Canvas）与环境/代理批量导入导出。
- [ ] **第 4 步**：可选本地 CDP 自动化接口与安装包/发行工作流自动化。

## 参与贡献

欢迎提交 Issue、翻译与 Pull Request！提交前请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 并确保本地构建 0 警告、全部测试通过。

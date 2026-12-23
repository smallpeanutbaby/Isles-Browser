<div align="center">

# Isles Browser

**完全开源、本地优先、壳核分离的现代防检测指纹浏览器**

基于 **.NET 10**、**AwAUI + AwA.Arc**、**SQLite** 与深度加固的 **Chromium 159** 补丁体系构建  
MIT 开源 · 零云端上报 · 零 AGPL 依赖 · 失败关闭安全边界 · 中英双语实时切换

[![License: MIT](https://img.shields.io/badge/License-MIT-black.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![UI](https://img.shields.io/badge/UI-AwAUI%20%2B%20AwA.Arc-18181B.svg)](https://github.com/AwAUI/AwAUI)
[![Chromium](https://img.shields.io/badge/Chromium-159.0.8154.59-4285F4.svg)](kernel/patches/CHROMIUM_VERSION)
[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D6.svg)](#快速开始)
[![Tests](https://img.shields.io/badge/Tests-76%20Passing-16A34A.svg)](#工程规范与测试覆盖)

**简体中文** · [English](README.en.md)

[界面预览](#界面预览) · [为什么选择 Isles Browser](#为什么选择-isles-browser) · [核心原理与特性](#核心原理与特性) · [架构与启动时序](#架构与启动时序) · [快速开始](#快速开始) · [内核编译与管理](#内核编译与管理) · [56 个补丁全景](#56-个补丁全景) · [指纹配置 Schema v1](#指纹配置-schema-v1) · [开源许可与合规](#开源许可与合规) · [常见问题 FAQ](#常见问题-faq)

</div>

---

> **独立开源声明**：Isles Browser 是完全独立的个人开源项目，完整许可证、商标声明与第三方开源归属文本见 [LICENSE](LICENSE)、[NOTICE](NOTICE) 与 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 界面预览

<table>
  <tr>
    <td width="50%" align="center">
      <b>浅色模式（简体中文 · 内核已就绪）</b><br/><br/>
      <img src="docs/screenshots/profiles-light.png" alt="Isles Browser Light Mode (zh-CN)" />
    </td>
    <td width="50%" align="center">
      <b>深色模式（English · 无边框一体化窗口）</b><br/><br/>
      <img src="docs/screenshots/profiles-dark.png" alt="Isles Browser Dark Mode (en-US)" />
    </td>
  </tr>
</table>

---

## 为什么选择 Isles Browser

很多团队和独立开发者在多环境隔离、跨区域合规测试、自动化采集与矩阵运营场景中，通常会面临两个痛点：

| 对比维度 | 闭源商业指纹浏览器 | 直接衍生 AGPL 开源项目 | **Isles Browser** |
|---|---|---|---|
| **源码透明度** | 黑盒客户端与闭源内核，无法审计 | 源码开放，但传染性协议受限 | **桌面端 + 全部 56 个补丁 + 构建脚本 100% 开源可审计** |
| **开源许可证** | 商业闭源订阅制 | AGPL-3.0（强传染性） | **客户端 MIT，内核仅引入 BSD-3 补丁，零 AGPL 代码** |
| **数据隐私** | 常见云端同步账号 / Cookie / 代理 | 依赖后台服务端架构 | **纯本地优先：SQLite + Windows DPAPI，零遥测、零外传** |
| **防错安全边界** | 误点裸内核或配置缺失可能静默降级 | 默认配置缺项易回退宿主机指纹 | **Fail-Closed：缺配置或非法配置直接拒绝启动（退出码 78）** |
| **凭据与参数传递** | 部分方案将指纹或代理明文塞进命令行 | 视实现而定 | **Win32 匿名管道 + 精确句柄白名单，零落盘、零 `argv` 泄露** |
| **桌面端体积与体验** | Electron 内存占用高 | 跨端通用壳 | **原生 .NET 10 + AwAUI / AwA.Arc 无边框客户端，轻快响应** |

---

## 核心原理与特性

### 1. 失败关闭（Fail-Closed）内核安全边界
- 内核补丁 `isles-0010` / `isles-0011` / `isles-0019` 对收到的指纹配置执行严格白名单与值域校验，覆盖全部 **75 条规则 / 67 个配置键 / 4 个动态前缀**（通过 [check-config-keys.ps1](kernel/scripts/check-config-keys.ps1) 在 CI 中强约束）。
- 若直接双击 `chrome.exe`、通过固定任务栏快捷方式启动、或传入非法/缺项/跨平台开关，内核会**直接拒绝启动并返回退出码 `78`**，绝不静默降级成普通 Chromium 暴露宿主机真实 IP、时区、语言、字体或 GPU。
- 本地开发调试仅在显式附加 `--isles-allow-unconfigured` 时才允许放行。

### 2. Win32 匿名管道无盘注入（零磁盘、零 `argv` 泄露）
- 在 [Win32PipeProcessLauncher.cs](src/IslesBrowser.Infrastructure/Kernel/Win32PipeProcessLauncher.cs) 中，每次启动环境都会创建两条单向匿名管道，分别传输：
  1. **指纹人格 JSON**（`--fury-fp-file-handle=<handle>`）
  2. **每环境专属 32 字节 `os_crypt` Cookie 加密密钥**（`--fury-oscrypt-file-handle=<handle>`）
- 进程创建使用 `InitializeProcThreadAttributeList` + `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` 仅向子进程继承这两个读端句柄（写端清除继承位并在写入完成后立即关闭以送达 `ERROR_BROKEN_PIPE` EOF，配合 `isles-0013` 无缝读取）。
- 完整指纹与密钥**既不落地临时文件，也不出现在进程命令行参数中**，任务管理器、Process Explorer 或第三方风控辅助进程均无法从命令行窃取人格信息。
- 内核主进程读入配置后将其写入只读共享内存（`ReadOnlySharedMemoryRegion`）映射给所有渲染进程、Worker 与 Worklet，保证主线程与 Worker 读到的指纹完全一致且运行期不可篡改。

### 3. 防 DNS 泄露的本地回环 SOCKS5 中继
- 在 [LocalSocks5Relay.cs](src/IslesBrowser.Infrastructure/Networking/LocalSocks5Relay.cs) 中，为每个绑定代理的环境在 `127.0.0.1` 随机空闲端口启动独立 RFC 1928 SOCKS5 中继：
  - **向下承接 Chromium**：配合 `--proxy-server=socks5://127.0.0.1:<port>` 与 `--host-resolver-rules="MAP * ~NOTFOUND , EXCLUDE 127.0.0.1"`，强迫所有域名解析经 SOCKS5 远端完成，杜绝本机 DNS 泄露（`isles-0021` 同步消除地址栏下方黄色警告条）。
  - **向上透明转发**：支持上游 **SOCKS5**（无认证 / RFC 1929 用户名密码）、**HTTP CONNECT** 与 **HTTPS CONNECT**（`SslStream` TLS 加密隧道 + Basic 认证）。
  - **显式拒绝 UDP ASSOCIATE / BIND**：仅允许 TCP `CONNECT`（返回 `0x07` 拒绝非 TCP 命令），避免任何通道绕过代理。
  - **凭据隔离**：上游代理密码通过 Windows DPAPI（`DataProtectionScope.CurrentUser`）加密保存在 SQLite 中，仅在启动中继瞬间于桌面进程内存中解密，绝不进入 Chromium 进程或命令行。

### 4. WebRTC 双重闸门与深度防检测加固
- **WebRTC 双重闸门（`fury/0070` + `fury/0071` + `isles-0014`）**：
  - 强校验要求 `webrtc.ipHandlingPolicy == "disable_non_proxied_udp"` 且 `webrtc.publicIp` 为合法点分 IPv4。
  - 渲染层强制对普通页面、扩展进程与无视图帧统一收紧端口分配策略；网络服务层直接拒绝所有 `P2P_SOCKET_UDP` 创建（同时保留走代理的 TURN over TCP 能力）。
- **字形推进量微扰替代 DOM Rect 抖动（`isles-0018`）**：
  - 放弃传统修改 `getBoundingClientRect()` 返回值的方案（容易被 `canvas.measureText()` 与 DOM 宽度比对识破），改为在 HarfBuzz / Skia 字形推进量（`advance`）层施加基于种子的 `±1 font unit` 稳定微扰，使 DOM Rect、Range、`ch` 单位、`measureText()` 与像素渲染 100% 自洽。
- **WebGPU 与 WebGL 硬件强一致（`isles-0017`）**：强校验 `gpu.webgpu.vendor` 必须与 `gpu.webglParams.UNMASKED_VENDOR_WEBGL` 中的厂商一致，杜绝 WebGL 报 NVIDIA 而 `navigator.gpu` 泄露宿主机 Intel 核显的穿帮问题。
- **完整语音列表与 Typeface 字体过滤（`isles-0015` / `isles-0016`）**：在渲染器直接按 `speech.voiceList` 构造目标区域完整语音列表，按 DirectWrite Typeface 过滤宿主机中文字体，避免中文 Windows 宿主机暴露 `Huihui`/`Yaoyao` 或 `Microsoft YaHei`。

### 5. 确定性指纹人格引擎与独立 Cookie 加密
- [FingerprintPersonaGenerator.cs](src/IslesBrowser.Core/Fingerprints/FingerprintPersonaGenerator.cs) 基于 `SHA-256("isles-persona-v1:" + ProfileId)` 为每个环境生成确定性 Canvas / ClientRects / Audio 种子、桌面 GPU、屏幕分辨率与硬件档位，确保**同一环境跨重启指纹完全稳定，不同环境彼此隔离**。
- 启动前由 [EgressIpLookupService.cs](src/IslesBrowser.Infrastructure/Networking/EgressIpLookupService.cs) 通过本地 SOCKS5 中继自动探测出口 IP、国家码、IANA 时区与经纬度（超时 5 秒，离线自动优雅回退不阻断启动），自动对齐时区、语言、经纬度、语音列表与字体隐藏规则。
- [ProfileKeyStore.cs](src/IslesBrowser.Infrastructure/Security/ProfileKeyStore.cs) 为每个环境生成并持久化独立 32 字节加密密钥，使 Chromium 的 `f10` 加密 Cookie 随环境独立保存、跨重启无损读取。

### 6. 内置离线指纹自检页、批量代理导入与口令加密备份
- **离线指纹自检页（[LocalCheckupServer.cs](src/IslesBrowser.Infrastructure/Networking/LocalCheckupServer.cs)）**：点击环境行上的盾牌图标即可通过本机回环 `http://127.0.0.1:<随机端口>/checkup` 启动隔离环境并自动打开安全上下文（Secure Context）离线自检页（`--proxy-bypass-list=127.0.0.1;localhost` 保证代理模式下也能零外网秒开），一次性核验：
  - **Main Frame / Dedicated Worker / Same-Origin Iframe 一致性矩阵**（UA、Platform、Languages、CPU/Memory、Timezone、Locale、WebGL Vendor/Renderer）
  - **WebGL 与 WebGPU 适配器厂商对齐**（验证 `isles-0017`）
  - **Canvas 2D 读回确定性**（`getImageData` 与 `toDataURL` 双轮哈希对比）
  - **ClientRects 与 `canvas.measureText()` 字形宽度对齐**（验证 `isles-0018`）
  - **WebRTC 本地候选与私网 IPv4 泄露扫描**、自动化痕迹（`webdriver` / `cdc_`）、Client Hints、语音与字体状态，支持一键复制 JSON 诊断报告。
- **批量代理导入（[BatchProxyParser.cs](src/IslesBrowser.Core/Transfer/BatchProxyParser.cs)）**：在「代理池 → 批量导入」中一次粘贴多行代理（自动跳过空行与 `#` 注释，实时显示有效数与脱敏错误行），一键批量经 DPAPI 加密入库。
- **跨机口令加密备份与恢复（[BackupArchiveCrypto.cs](src/IslesBrowser.Core/Transfer/BackupArchiveCrypto.cs)）**：在「环境管理 → 备份 / 恢复」中将全部环境与代理配置使用 **PBKDF2-SHA256（310,000 次迭代）+ AES-256-GCM** 口令加密导出为 `.islesbackup` 归档（可选是否包含代理密码），在目标设备解密导入时自动重建代理绑定外键并交由目标机 Windows DPAPI 重新加密。

### 7. 极简无边框桌面端 & 中英双语实时切换
- 基于 [AwAUI 0.3.8](https://github.com/AwAUI/AwAUI) 与 [AwA.Arc 0.3.4](https://github.com/AwAUI/AwA.Arc) 打造，`WindowDecorations.ExtendClientArea` 彻底去除厚重原生白边标题栏，支持 Windows 11 原生圆角、边缘缩放、拖拽贴靠与最大化分屏布局。
- 支持浅色 / 深色主题实时切换，并内置 **简体中文 (`zh-CN`) / English (`en-US`)** 双语词条与「跟随系统」模式，修改后零重启即时生效并原子落盘。

---

## 架构与启动时序

### 分层架构

```mermaid
flowchart LR
    subgraph Desktop["IslesBrowser.Desktop (AwAUI + AwA.Arc)"]
        UI["无边框主壳子 MainShellView<br/>环境管理 / 代理池 / 设置 / 中英双语"]
    end

    subgraph Core["IslesBrowser.Core (零外部 I/O)"]
        MODEL["领域模型与校验<br/>Profile / ProxyParser / AppSettings"]
        PERSONA["确定性人格引擎<br/>FingerprintPersonaGenerator<br/>Schema v1 镜像预检"]
    end

    subgraph Infra["IslesBrowser.Infrastructure"]
        STORE["SQLite 仓储 + JsonSettingsStore<br/>并发信号量串行原子读写"]
        CRYPTO["DpapiSecretProtector<br/>ProfileKeyStore (32B os_crypt 密钥)"]
        NET["LocalSocks5Relay (127.0.0.1)<br/>EgressIpLookupService"]
        LAUNCH["Win32PipeProcessLauncher<br/>ProfileSessionManager"]
    end

    subgraph Kernel["Isles Chromium 159 内核"]
        CHROME["chrome.exe + chrome.dll + ffmpeg.dll<br/>56 个补丁 · Fail-Closed · 共享只读内存"]
    end

    UI --> MODEL
    UI --> STORE
    UI --> LAUNCH
    LAUNCH --> PERSONA
    LAUNCH --> CRYPTO
    LAUNCH --> NET
    STORE --> MODEL
    LAUNCH -->|"Win32 匿名管道 (JSON + 32B Key)<br/>--proxy-server + --host-resolver-rules"| CHROME
```

### 点击「打开环境」后的完整启动时序

```mermaid
sequenceDiagram
    actor User as 用户
    participant UI as MainShellView
    participant Mgr as ProfileSessionManager
    participant Relay as LocalSocks5Relay
    participant Geo as EgressIpLookupService
    participant Pipe as Win32PipeProcessLauncher
    participant Kernel as Isles chrome.exe (159)

    User->>UI: 点击「打开 / Launch」
    UI->>Mgr: LaunchAsync(profile, kernel, settings)
    opt 已绑定上游代理
        Mgr->>Mgr: DPAPI 解密上游代理凭据
        Mgr->>Relay: 启动 127.0.0.1:随机端口 RFC 1928 中继
    end
    Mgr->>Geo: 经中继查询出口 IP / 时区 / 经纬度 (5s 超时回退)
    Geo-->>Mgr: EgressNetworkInfo (或离线回退)
    Mgr->>Mgr: 读取/生成 32B os_crypt 密钥 + 生成并预检 Schema v1 JSON
    Mgr->>Pipe: CreatePipe × 2 + 写入负载 + CreateProcessW(HANDLE_LIST)
    Pipe->>Kernel: 仅继承两个读端句柄启动 (不落盘、不进 argv)
    Pipe-->>Pipe: 父进程关闭写端 (送达 EOF)
    Kernel->>Kernel: isles-0010/0016/0017 严格校验并映射到共享内存
    Mgr->>Mgr: 早期健康检查 (捕获退出码 78 或异常退出)
    Mgr-->>UI: 返回 ProfileSessionInfo (PID / 时区 / 出口 IP)
    UI-->>User: 行状态切换为「运行中」并展示「关闭」按钮
```

---

## 快速开始

### 环境要求

- **操作系统**：Windows 10 / 11 x64（用于 AwAUI 桌面渲染、Win32 匿名管道与 DPAPI 凭据加密）
- **SDK**：[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（版本由 [global.json](global.json) 锁定）
- **工具**：Git、PowerShell 5.1+

### 构建、测试与启动客户端

```powershell
# 1. 克隆仓库
git clone https://github.com/smallpeanutbaby/Isles-Browser.git
cd Isles-Browser

# 2. Release 全量编译（强制 0 警告、开启 StyleCop 文档与代码分析器）
dotnet build IslesBrowser.sln --configuration Release

# 3. 运行全部 76 项单元、集成与开源合规守卫测试
dotnet test IslesBrowser.sln --configuration Release --no-build

# 4. 校验内核补丁配置键规则一致性（预期输出: OK: consistent）
powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 5. 运行桌面客户端
dotnet run --project src/IslesBrowser.Desktop --configuration Release
```

### 启动参数与环境变量

| 参数 / 环境变量 | 说明 | 示例 |
|---|---|---|
| `--data-dir <path>` | 便携模式：覆盖默认数据目录（默认 `%LOCALAPPDATA%\IslesBrowser`） | `IslesBrowser.Desktop.exe --data-dir D:\IslesPortable` |
| `--software` | 强制 AwAUI 使用 CPU 软件光栅化渲染（兼容无 GPU / 远程桌面环境） | `IslesBrowser.Desktop.exe --software` |
| `ISLES_KERNEL_PATH` | 环境变量指定内核目录或 `chrome.exe` 路径 | `$env:ISLES_KERNEL_PATH = "D:\kernels\isles-oss"` |

### 内核自动探测优先级

[LocalKernelLocator.cs](src/IslesBrowser.Infrastructure/Kernel/LocalKernelLocator.cs) 会对候选 `chrome.exe` 执行 **PE 可执行头完整性校验（`PEReader`）+ 同级 Chromium 核心组件校验（`chrome.dll` / `resources.pak` / `icudtl.dat`）**，并按以下顺序自动定位：

1. **设置页自定义路径**（`settings.json` 中的 `KernelPath`）
2. **程序同级 `kernel/` 目录**（适用于独立绿色包或安装版）
3. **源码仓库 `kernel/current/` 目录**（由 `sync-kernel.ps1` 自动同步）
4. **环境变量 `ISLES_KERNEL_PATH`**

### 支持的代理字符串自动解析格式

在「代理池 → 添加代理」弹窗中直接粘贴即可实时识别并预览解析结果（详见 [ProxyParser.cs](src/IslesBrowser.Core/Proxies/ProxyParser.cs)）：

| 格式类型 | 示例 |
|---|---|
| 带认证 URI | `socks5://user:pass@us-west.example.com:1080`、`http://user:pass@1.2.3.4:8080`、`https://user:pass@gw.example.com:8443` |
| 无认证 URI | `socks5://127.0.0.1:1080`、`http://proxy.example.com:3128` |
| IPv6 代理 | `socks5://user:pass@[2001:db8::1]:1080`、`[2001:db8::1]:1080` |
| 四段冒号串（默认 SOCKS5） | `198.51.100.10:1080:username:password` |
| 两段冒号串（默认 SOCKS5） | `198.51.100.10:1080` |

---

## 内核编译与管理

仓库严格遵循开源最佳实践，不提交 400+ MB 的编译产物二进制文件。所有补丁、GN 配置与构建脚本均位于 [kernel/](kernel/README.md) 中，可在本地完全复现编译。

### 硬件与构建建议

- **路径要求**：Chromium 源码务必放在短纯 ASCII 路径（如 `D:\chromium`），避免 Windows 路径超长或中文路径导致 `gn` / `ninja` 报错。
- **磁盘空间**：源码 + `depot_tools` + 单套 Release 构建输出建议预留 **≥ 120 GB** 可用空间。
- **内存与并发参数 `-Jobs`**：Chromium 使用 `clang-cl` 编译单个 C++ 翻译单元峰值可占 1.5–2.5 GB 内存，满核并发在 32–64 GB 内存机器上容易触发 `clang-cl` OOM 崩溃；建议显式指定 `-Jobs`：
  - 32 GB 内存：建议 `-Jobs 8`
  - 64 GB 内存：建议 `-Jobs 14`
  - 128 GB+ 内存：可不限（`-Jobs 0`）

### 双 GN 编译配置对比

| 配置项 | `windows-x64-oss.gn`（默认） | `windows-x64-full.gn` |
|---|---|---|
| **适用场景** | 无专利顾虑的开源公开发行版 | 个人本机自编译（完整视频播放兼容） |
| `proprietary_codecs` | `false`（仅 VP8/VP9/AV1/Opus/Vorbis） | `true`（额外启用 H.264 / AAC） |
| `ffmpeg_branding` | `"Chromium"` | `"Chrome"` |
| `is_component_ffmpeg` | `true`（独立动态链接 `ffmpeg.dll`） | `true`（独立动态链接 `ffmpeg.dll`） |
| `bundle_widevine_cdm` | `false`（永不打包 Widevine） | `false`（永不打包 Widevine） |
| `alternate_cdm_storage_id_key` | 编译期由 `build.ps1` 动态生成注入（不入 Git） | 编译期由 `build.ps1` 动态生成注入（不入 Git） |

### 完整编译与同步命令

```powershell
# 1. 拉取锁定的 Chromium 159.0.8154.59 源码（默认保护已有本地修改，重置需显式加 -ForceReset）
powershell -ExecutionPolicy Bypass -File kernel\scripts\fetch-chromium.ps1 -Root D:\chromium

# 2. 按 kernel/patches/series 顺序打上全部 56 个补丁并验证键覆盖
powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Src D:\chromium\src
powershell -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 3. 编译内核（若安装了自定义路径 Visual Studio，可通过 -VsInstall 指定）
powershell -ExecutionPolicy Bypass -File kernel\scripts\build.ps1 -Config windows-x64-oss -Src D:\chromium\src -Jobs 14

# 4. 严格校验必需运行时文件（含 chrome.exe / chrome.dll / ffmpeg.dll / kernel.json）并原子同步到 kernel\current\
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -From D:\chromium\src\out\windows-x64-oss
```

### 版本切换与一键回滚

- 每次执行 `sync-kernel.ps1` 会在独立暂存目录 `kernel\current.new\` 中完成全套完整性与版本号匹配校验后才原子切换，旧版本自动保留在 `kernel\previous\`。
- 若需回退到上一版内核，直接运行：

```powershell
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -Rollback
```

---

## 56 个补丁全景

完整应用顺序见 [kernel/patches/series](kernel/patches/series)，由 **41 个上游 BSD-3 基础指纹补丁**（`kernel/patches/fury/`）+ **15 个 Isles Browser 独立品牌与安全加固补丁**（`kernel/patches/isles/`）组成：

### 1. 基础指纹能力补丁（`kernel/patches/fury/`，BSD-3-Clause）
- **配置与跨进程通道**：`0001` 配置解析与只读共享内存通道、`0110` 独立 `os_crypt` 密钥提供者
- **身份与硬件**：`0010` Navigator 基础信息、`0011` Client Hints（低熵/高熵一致）、`0012` CPU 核心与设备内存、`0020` 屏幕几何、`0021` 滚动条宽度、`0120` 内存上限、`0121` 电池状态、`0122` 网络信息、`0123` 内置 AI 开关
- **图形与音频**：`0030` Canvas 像素微扰、`0031` WebGL 参数、`0032` WebGPU 适配器、`0040` WebAudio 噪声、`0041`/`0042` 语音合成、`0060` 媒体设备计数
- **字体、地区与网络**：`0050`/`0051`/`0052` 字体回退/平台/Font Access 过滤、`0070`/`0071` WebRTC 策略与合成候选、`0080`/`0081`/`0082`/`0083` ICU 时区 / Intl 语言 / 地理位置 / `lastModified` 时区
- **纯净度与体验**：`0063`/`0064`/`0065` CDM 无 RLZ 与无签名、`0300` 移除 `cdc_` 自动化痕迹、`0302`/`0303` DevTools 与数据导出锁、`0901`–`0908` 禁用 Google 服务与 API Key 横幅、任务栏防固定与窗口环境名/徽章（已排除 `0900-branding.patch` 与 `0033-client-rects.patch`）

### 2. Isles Browser 独立品牌、图标与加固补丁（`kernel/patches/isles/`）

| 补丁文件 | 作用说明 |
|---|---|
| `isles-0001-netinfo-fury-config-include.patch` | 补齐 Chromium 159 `network_information` 头文件依赖 |
| `isles-0010-strict-config-fail-closed.patch` | 全量配置键白名单、类型/值域强校验，缺失或非法配置拒绝启动（退出码 78） |
| `isles-0011-fail-closed-timezone-locale-key.patch` | 非法时区、非法 Locale 或错误长度 `os_crypt` 密钥直接致命退出，禁止回退宿主机 |
| `isles-0012-no-host-external-extensions.patch` | 屏蔽宿主机注册表 / 外部注入的第三方 Chrome 扩展 |
| `isles-0013-config-through-pipe.patch` | Windows 匿名管道读取兼容 `ERROR_BROKEN_PIPE` 作为正常 EOF |
| `isles-0014-webrtc-second-gate.patch` | 渲染器 + 网络服务层 WebRTC UDP 双重拦截闸门 |
| `isles-0015-font-filter-by-typeface.patch` | 基于 DirectWrite Typeface 的宿主机字体过滤加固 |
| `isles-0016-persona-voice-list.patch` | 渲染端按 `speech.voiceList` 完整构建目标区域语音列表，防止宿主机语音泄露 |
| `isles-0017-webgpu-matches-webgl.patch` | 强制校验 WebGPU 与 WebGL 厂商一致，避免多 API 硬件信息矛盾 |
| `isles-0018-glyph-advance-noise.patch` | 在 HarfBuzz/Skia 字形推进量层施加稳定微扰（替代 `fury/0033`，消除 `measureText()` 穿帮） |
| `isles-0019-config-rejected-exit-78.patch` | 配置加载失败统一返回退出码 78（而非产生 Crash Dump），便于启动器精准提示 |
| `isles-0020-branding.patch` | 独立 `Isles Browser` 产品名、版权与 Bundle ID 品牌定义 |
| `isles-0021-no-host-resolver-rules-warning.patch` | 静默正常防 DNS 泄露所需的 `--host-resolver-rules` 顶部警告横幅 |
| `isles-0022-profile-badge-z-order.patch` | 修复 Chromium 159 标签栏环境徽章 Z-Order 绘制层级 |
| `isles-0023-app-icon.patch` | 替换为 Isles Browser 原创 9 尺寸（16px–256px）几何群岛 Windows `.ico` 图标 |

---

## 指纹配置 Schema v1

内核通过匿名管道接收严格 RFC 8259 JSON（不允许注释和尾随逗号），由 [FingerprintPersonaGenerator.cs](src/IslesBrowser.Core/Fingerprints/FingerprintPersonaGenerator.cs) 自动生成并在发送前完成镜像预检：

```json
{
  "schema_version": 1,
  "noise": { "canvasSeed": 104829173, "clientRectsSeed": -88412055, "audioSeed": 49102837 },
  "navigator": {
    "userAgent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/159.0.0.0 Safari/537.36",
    "platform": "Win32",
    "languages": ["en-US", "en"],
    "hardwareConcurrency": 8,
    "deviceMemory": 16,
    "maxTouchPoints": 0
  },
  "clientHints": {
    "platform": "Windows",
    "platformVersion": "15.0.0",
    "architecture": "x86",
    "bitness": "64",
    "fullVersion": "159.0.8154.59",
    "brands": ["Chromium/159", "Not;A=Brand/99", "Google Chrome/159"],
    "fullVersionList": ["Chromium/159.0.8154.59", "Not;A=Brand/99.0.0.0", "Google Chrome/159.0.8154.59"],
    "model": "",
    "mobile": false,
    "wow64": false,
    "formFactors": ["Desktop"]
  },
  "screen": { "width": 1920, "height": 1080, "availWidth": 1920, "availHeight": 1040, "colorDepth": 24, "devicePixelRatio": 1.0, "availLeft": 0, "availTop": 0, "scrollbarWidth": 17 },
  "gpu": {
    "webglParams": {
      "UNMASKED_VENDOR_WEBGL": "Google Inc. (NVIDIA)",
      "UNMASKED_RENDERER_WEBGL": "ANGLE (NVIDIA, NVIDIA GeForce RTX 4060 (0x00002882) Direct3D11 vs_5_0 ps_5_0, D3D11)"
    },
    "webgpu": { "vendor": "nvidia", "architecture": "ada-lovelace", "description": "NVIDIA GeForce RTX 4060" }
  },
  "speech": { "voiceList": ["Microsoft David - English (United States)|en-US|local", "Google US English|en-US|remote"] },
  "fontsHidden": ["Microsoft YaHei", "SimSun", "SimHei"],
  "webrtc": { "ipHandlingPolicy": "disable_non_proxied_udp", "publicIp": "198.51.100.42" },
  "locale": { "timezone": "America/New_York", "locale": "en-US" },
  "geolocation": { "latitude": 40.7128, "longitude": -74.0060, "accuracy": 35.0 },
  "battery": { "charging": true, "level": 1.0, "chargingTime": 0, "dischargingTime": 0 },
  "netinfo": { "effectiveType": "4g", "rtt": 50, "downlink": 10.0, "saveData": false },
  "automation": { "hideTraces": true },
  "window": { "profileName": "北美主力调研环境" }
}
```

---

## 本地数据存储与隐私

所有数据默认存储在 `%LOCALAPPDATA%\IslesBrowser\`（可通过 `--data-dir` 覆盖），**没有任何远程上报、账户体系或后台遥测**：

```text
%LOCALAPPDATA%\IslesBrowser\
├── isles.db                              # 本地 SQLite 数据库（WAL 模式；代理密码以 DPAPI 密文 BLOB 存储）
├── settings.json                         # 界面主题、语言、内核路径与出口查询地址（临时文件原子替换；损坏自动备份 .bad-*）
└── profiles\
    └── <profile-guid>\
        ├── .isles-oscrypt.dpapi          # 该环境专属 32 字节 os_crypt 密钥（Windows DPAPI CurrentUser 保护）
        └── user-data\                    # 该环境完全隔离的 Chromium 用户资料、缓存、扩展与加密 Cookie
```

---

## 多语言（中英双语）与扩展

桌面端内置 **简体中文 (`zh-CN`)** 与 **English (`en-US`)** 两套嵌入式 JSON 词条（外加「跟随系统」自动匹配），通过侧边栏左下角按钮或「设置 → 外观与语言」一键切换、即时生效：

- [zh-CN.json](src/IslesBrowser.Desktop/Localization/Locales/zh-CN.json)
- [en-US.json](src/IslesBrowser.Desktop/Localization/Locales/en-US.json)
- 本地化引擎：[AppLocalizer.cs](src/IslesBrowser.Desktop/Localization/AppLocalizer.cs)

如需扩展新语言，只需在 `Localization/Locales/` 放入新的 `<bcp47>.json` 并在 `AppLocalizer` 注册，[AppLocalizerTests.cs](tests/IslesBrowser.Tests/Localization/AppLocalizerTests.cs) 会自动校验所有词条键和 `{0}`/`{1}` 占位符 100% 一致。

---

## 工程规范与测试覆盖

项目在 [Directory.Build.props](Directory.Build.props)、[.editorconfig](.editorconfig) 与 [stylecop.json](stylecop.json) 中启用了严格编译期质量门禁：

- `TreatWarningsAsErrors = true` + `AnalysisLevel = latest-recommended` + `EnforceCodeStyleInBuild = true`
- `StyleCop.Analyzers` 全量中文 XML 文档注释检查与单文件单类型约束（`SA1402` / `SA1649`）
- **76 项自动化测试**（`tests/IslesBrowser.Tests/`）覆盖全部关键路径：
  - **指纹人格与校验**（`FingerprintPersonaGeneratorTests`）：确定性种子、出口地理对齐、非法策略/IPv6/WebGPU 冲突拦截
  - **离线自检服务与批量迁移**（`LocalCheckupServerTests`、`BatchProxyParserTests`、`BackupArchiveCryptoTests`、`WorkspaceTransferServiceTests`）：回环 CSP 路由、多行解析与凭据脱敏、PBKDF2+AES-GCM 防篡改加解密、跨机恢复外键重映射与新机 DPAPI 重加密
  - **本地 SOCKS5 中继**（`LocalSocks5RelayTests`）：域名 CONNECT 经带 Basic 认证上游 HTTP 代理端到端回环转发、UDP ASSOCIATE 拒绝校验
  - **出口地理探测**（`EgressIpLookupTests`）：多格式 JSON 解析与失败/IPv6 回退
  - **匿名管道命令行**（`Win32PipeProcessLauncherTests`）：句柄开关、防 DNS 泄露规则与零敏感信息验证
  - **密钥与存储**（`ProfileKeyStoreTests`、`SqliteRepositoryTests`、`JsonSettingsStoreTests`）：32B 密钥持久化、SQLite 外键级联解绑、配置并发原子更新防覆盖、损坏文件备份
  - **代理串解析**（`ProxyParserTests`）：多协议 URI / 冒号串 / IPv6 / 显式端口 / 重复凭据边界校验
  - **内核定位与同步脚本**（`LocalKernelLocatorTests`、`KernelScriptsTests`）：PE 头与同级文件校验、`sync-kernel.ps1` 与 `-Rollback` 真实执行测试
  - **多语言与桌面冒烟**（`AppLocalizerTests`、`DesktopShellSmokeTests`）：词条键与占位符一致性、AwAUI + AwA.Arc 装配
  - **开源合规守卫**（`RepositoryComplianceTests`）：许可证与第三方声明正文检查、GN 去除注释后的有效值验证、禁止旧品牌与硬编码 CDM 密钥

---

## 开源许可与合规

| 组件 | 许可证 | 合规说明 |
|---|---|---|
| 桌面客户端自研代码（`src/`、`tests/`） | **MIT** | 完整协议见 [LICENSE](LICENSE) |
| 桌面端依赖（AwAUI、AwA.Arc、SQLite 等） | MIT / Apache-2.0 / ISC / Public Domain / Unicode V3 | 零 GPL / LGPL / AGPL 依赖；每次构建自动随产物复制 `LICENSE`、`NOTICE` 与 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) |
| Chromium 上游源码 | BSD-3-Clause + 上游第三方许可 | 编译后见浏览器内 `chrome://credits` |
| FFmpeg（内核内置） | LGPL-2.1-or-later | 两套 GN 均开启 `is_component_ffmpeg = true`，动态链接为独立 `ffmpeg.dll`；对外分发内核二进制时请履行适用 LGPL-2.1 义务 |
| Fury 补丁集（`kernel/patches/fury/`） | **BSD-3-Clause**（仅 `core/patches/` v0.10.3） | 完整保留 [fury/LICENSE](kernel/patches/fury/LICENSE)，不包含任何 AGPL 模块，已排除 `0900-branding.patch` |
| Widevine CDM | Google 专有软件（**永不包含**） | 始终保持 `bundle_widevine_cdm = false`，永不打包或再分发 |

---

## 常见问题 FAQ

<details>
<summary><b>1. 为什么直接双击 <code>kernel\current\chrome.exe</code> 会闪退并返回退出码 78？</b></summary>

这是刻意设计的 **Fail-Closed 安全保护**（`isles-0010` / `isles-0019`）。脱离启动器裸运行 Chromium 时没有任何指纹配置，所有反检测补丁都会退回宿主机真实硬件与网络信息。因此只能通过 Isles Browser 客户端打开环境（纯本地内核开发测试时可附加 `--isles-allow-unconfigured`）。
</details>

<details>
<summary><b>2. <code>windows-x64-oss</code> 和 <code>windows-x64-full</code> 该怎么选？</b></summary>

- 如果你要公开打包分发开源二进制，请使用 `windows-x64-oss`（仅开源编解码，无 H.264/AAC 专利许可问题）。
- 如果仅在本机个人自用且需要播放 H.264/AAC 视频或让 `canPlayType` 与官方 Chrome 一致，可在本地用 `build.ps1 -Config windows-x64-full` 自编译。
</details>

<details>
<summary><b>3. 为什么不随项目内置 Widevine CDM？</b></summary>

Widevine CDM（`widevinecdm.dll`）属于 Google 专有闭源二进制，未经授权不得再分发。本项目所有 GN 配置均强制 `bundle_widevine_cdm = false`，仓库与发行产物永不包含任何 Widevine 二进制。
</details>

<details>
<summary><b>4. 迁移到另一台电脑时，加密后的代理密码和环境配置怎么办？</b></summary>

由于本地代理密码与每环境 32 字节 `os_crypt` 密钥均通过 Windows DPAPI（`CurrentUser` 作用域）绑定当前系统用户加密，直接复制数据库文件到新机器或新 Windows 账户后无法解密旧密文，这是防止数据被盗读的安全设计。跨机迁移请使用「环境管理 → 备份 / 恢复」导出基于 PBKDF2-SHA256 + AES-256-GCM 口令加密的 `.islesbackup` 归档，在目标电脑解密恢复后会自动重映射代理绑定并使用目标机 DPAPI 重新加密。
</details>

---

## 开发路线图

- [x] **第 1 步**：完整工程化骨架、MIT / NOTICE / LGPL-FFmpeg 合规门禁、独立品牌与原创图标内核补丁、SQLite 与 DPAPI 持久化、无边框 AwAUI + AwA.Arc 桌面端与中英双语实时切换。
- [x] **第 2 步**：确定性指纹人格引擎与镜像预检、每环境独立 32 字节 `os_crypt` 密钥库、本地防 DNS 泄露 SOCKS5 中继、出口 IP 自动探测、Win32 匿名管道内核启动器与实时会话管理。
- [x] **第 3 步**：内置离线指纹自检页（Main Frame / Worker / iframe / WebGL / WebGPU / 字体 / WebRTC / Canvas）与环境/代理批量导入导出（含 PBKDF2-SHA256 + AES-256-GCM 口令加密备份包）。
- [ ] **第 4 步**：可选本地 CDP 自动化接口、自定义指纹微调面板与自动化 Release 打包流程。

---

## 参与贡献与致谢

- 本仓库 `main` 分支已启用分支保护，**所有贡献均通过 Fork → 功能分支 → Pull Request → CI 校验与 Code Owner 审查后合并**。提交前请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 与 [SECURITY.md](SECURITY.md)。
- 致谢 [Chromium](https://www.chromium.org/)、[AwAUI & AwA.Arc](https://github.com/AwAUI/AwAUI)、[Fury `core/patches/` (BSD-3-Clause)](https://github.com/furyteamtop/fury-antidetect-browser) 与 [Lucide Icons](https://lucide.dev/) 等优秀开源项目。

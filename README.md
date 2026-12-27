<a id="top"></a>
<a id="isles-browser"></a>

<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/hero-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/hero-light.svg" />
  <img src="docs/assets/hero-light.svg" alt="Isles Browser — Independent, Local-First Anti-Detect Browser" width="100%" />
</picture>

<br />

**完全开源、本地优先、壳核分离的现代防检测指纹浏览器**

基于 **.NET 10**、**AwAUI + AwA.Arc**、**SQLite** 与深度加固的 **Chromium 159** 补丁体系构建  
MIT 开源 · 零云端上报 · 零 AGPL 依赖 · 失败关闭安全边界 · 中英双语实时切换

<p>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-18181B?style=flat-square" alt="License: MIT" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10.0" /></a>
  <a href="https://github.com/AwAUI/AwAUI"><img src="https://img.shields.io/badge/UI-AwAUI%20%2B%20AwA.Arc-27272A?style=flat-square" alt="AwAUI + AwA.Arc" /></a>
  <a href="kernel/patches/CHROMIUM_VERSION"><img src="https://img.shields.io/badge/Chromium-159.0.8154.59-4285F4?style=flat-square&logo=googlechrome&logoColor=white" alt="Chromium 159.0.8154.59" /></a>
  <a href="#57-个补丁全景"><img src="https://img.shields.io/badge/Patches-57%20Hardened-0F766E?style=flat-square&logo=git&logoColor=white" alt="57 Hardened Patches" /></a>
  <a href="#快速开始"><img src="https://img.shields.io/badge/Platform-Win%20x64%20%7C%20CLI%20Cross--Platform-0078D6?style=flat-square" alt="Windows x64 Desktop / Cross-Platform CLI" /></a>
  <a href="#工程规范与测试覆盖"><img src="https://img.shields.io/badge/Tests-689%20Tests-16A34A?style=flat-square&logo=checkmarx&logoColor=white" alt="689 Tests" /></a>
  <a href="docs/AUTOMATION.md"><img src="https://img.shields.io/badge/MCP-20%20Tools-181717?style=flat-square&logo=modelcontextprotocol&logoColor=white" alt="MCP 20 Tools" /></a>
</p>

**简体中文** · [English](README.en.md)

[界面预览](#界面预览) · [为什么选择](#为什么选择-isles-browser) · [核心特性](#核心原理与特性) · [架构时序](#架构与启动时序) · [快速开始](#快速开始) · [自动化手册](#本地-cdpclihttp-api-与-mcp-自动化) · [内核编译](#内核编译与管理) · [57 个补丁](#57-个补丁全景) · [Schema v1](#指纹配置-schema-v1) · [合规许可](#开源许可与合规) · [FAQ](#常见问题-faq) · [路线图](docs/ROADMAP.md)

</div>

---

> [!NOTE]
> **独立开源声明**：Isles Browser 是完全独立的个人开源项目，完整许可证、商标声明与第三方开源归属文本见 [LICENSE](LICENSE)、[NOTICE](NOTICE) 与 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

## 文档导航

| 文档 | 内容概览 | 语言 |
|---|---|---|
| **[README.md](README.md)** / **[README.en.md](README.en.md)** | 产品全景、架构与启动时序、快速开始、补丁全景、Schema v1 与开源合规 | 中文 · EN |
| **[docs/AUTOMATION.md](docs/AUTOMATION.md)** / **[docs/AUTOMATION.en.md](docs/AUTOMATION.en.md)** | 本地 CDP、HTTP API（[OpenAPI 3.1](docs/openapi.yaml)）、CLI 命令（含并发 `batch run`）、AI Agent 任务、TS/Python SDK 与 MCP 工具 | 中文 · EN |
| **[docs/ROADMAP.md](docs/ROADMAP.md)** / **[docs/ROADMAP.en.md](docs/ROADMAP.en.md)** | 完整开发路线图、第 1~8 步已交付里程碑与后续演进规划 | 中文 · EN |
| **[kernel/README.md](kernel/README.md)** | Chromium 159 内核目录结构、双 GN 编译配置、补丁账本校验与一键回滚 | EN |
| **[CONTRIBUTING.md](CONTRIBUTING.md)** | Fork & PR 流程、编译期质量门禁、NativeAOT 规范与内核补丁红线 | EN |
| **[SECURITY.md](SECURITY.md)** | 纵深防御安全边界、运行期敏感文件语义与漏洞披露指引 | EN |

---

## 界面预览

<table>
  <tr>
    <td width="50%" align="center">
      <b>浅色模式（简体中文 · 内核已就绪）</b><br /><br />
      <img src="docs/screenshots/profiles-light.png" alt="Isles Browser Light Mode (zh-CN)" />
    </td>
    <td width="50%" align="center">
      <b>深色模式（English · 无边框一体化窗口）</b><br /><br />
      <img src="docs/screenshots/profiles-dark.png" alt="Isles Browser Dark Mode (en-US)" />
    </td>
  </tr>
</table>

---

## 为什么选择 Isles Browser

很多团队和独立开发者在多环境隔离、跨区域合规测试、自动化采集与矩阵运营场景中，通常会面临**黑盒不可审计**与**传染性协议受限**两个痛点：

| 对比维度 | 闭源商业指纹浏览器 | 直接衍生 AGPL 开源项目 | **Isles Browser** |
|---|---|---|---|
| **源码透明度** | 黑盒客户端与闭源内核，无法审计 | 源码开放，但传染性协议受限 | **桌面端 + 全部 57 个补丁 + 构建脚本 100% 开源可审计** |
| **开源许可证** | 商业闭源订阅制 | AGPL-3.0（强传染性） | **客户端 MIT，内核仅引入 BSD-3 补丁，零 AGPL 代码** |
| **数据隐私** | 常见云端同步账号 / Cookie / 代理 | 依赖后台服务端架构 | **纯本地优先：SQLite + Windows DPAPI，无产品遥测、无云端同步（出口查询可置空关闭）** |
| **防错安全边界** | 误点裸内核或配置缺失可能静默降级 | 默认配置缺项易回退宿主机指纹 | **Fail-Closed：缺配置或非法配置直接拒绝启动（退出码 78）** |
| **凭据与参数传递** | 部分方案将指纹或代理明文塞进命令行 | 视实现而定 | **Win32 匿名管道 + 精确句柄白名单，零落盘、零 `argv` 泄露** |
| **桌面端体积与体验** | Electron 内存占用高 | 跨端通用壳 | **原生 .NET 10 + AwAUI / AwA.Arc 无边框客户端，轻快响应** |

---

## 核心原理与特性

<table>
  <tr>
    <td width="33%" valign="top">
      <h4>🛡️ Fail-Closed 内核边界</h4>
      <p>强校验 <b>75 条规则 / 67 个键 / 4 个动态前缀</b>；缺配置或非法配置拒绝启动（退出码 <code>78</code>），非法时区/Locale/密钥直接 <code>LOG(FATAL)</code>，绝不静默回退宿主机。</p>
    </td>
    <td width="33%" valign="top">
      <h4>🔒 Win32 无盘匿名管道</h4>
      <p>启动时仅经 <code>HANDLE_LIST</code> 继承两条管道读端，指纹 JSON 与 32B <code>os_crypt</code> 密钥<b>不写明文临时文件、不进 <code>argv</code></b>（密钥本体由 DPAPI 加密持久化）。</p>
    </td>
    <td width="33%" valign="top">
      <h4>🌐 防 DNS 泄露本地中继</h4>
      <p>为每个绑定代理的环境启动独立 <code>127.0.0.1</code> RFC 1928 SOCKS5 中继，支持 SOCKS5 / HTTP / HTTPS 上游并显式拒绝 UDP 绕过。</p>
    </td>
  </tr>
  <tr>
    <td width="33%" valign="top">
      <h4>🧬 全链路指纹自洽</h4>
      <p>WebRTC 双重闸门、字形推进量微扰（<code>measureText()</code> 100% 一致）、WebGPU/WebGL 厂商对齐与 Typeface 字体过滤。</p>
    </td>
    <td width="33%" valign="top">
      <h4>🧪 离线自检与加密备份</h4>
      <p>内置零外网 <code>127.0.0.1</code> 指纹自检页、多行批量代理导入，以及 PBKDF2-SHA256 + AES-256-GCM 跨机加密备份。</p>
    </td>
    <td width="33%" valign="top">
      <h4>🤖 完备本地自动化生态</h4>
      <p>默认关闭、仅绑回环的受控 CDP、认证 HTTP API（OpenAPI 3.1 + TS/Python SDK）、CLI（含并发 <code>batch run</code>）、多窗口同步与 MCP Server。</p>
    </td>
  </tr>
</table>

### 1. 失败关闭（Fail-Closed）内核安全边界
- 内核补丁 `isles-0010` / `isles-0011` / `isles-0019` 对收到的指纹配置执行严格白名单与值域校验，覆盖全部 **75 条规则 / 67 个配置键 / 4 个动态前缀**（通过 [check-config-keys.ps1](kernel/scripts/check-config-keys.ps1) 在 CI 中强约束）。
- 若直接双击 `chrome.exe`、通过固定任务栏快捷方式启动、或传入非法/缺项/跨平台开关，内核会**直接拒绝启动并返回退出码 `78`**（`isles-0010`/`0019`）；若传入非法 ICU 时区、非法 Locale 或错误长度 `os_crypt` 密钥则直接触发 `LOG(FATAL)` 致命退出（`isles-0011`），绝不静默降级成普通 Chromium 暴露宿主机真实 IP、时区、语言、字体或 GPU。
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

### 5. 确定性指纹人格引擎、细粒度自定义微调与独立 Cookie 加密
- [FingerprintPersonaGenerator.cs](src/IslesBrowser.Core/Fingerprints/FingerprintPersonaGenerator.cs) 基于 `SHA-256("isles-persona-v1:" + ProfileId)` 为每个环境生成确定性 Canvas / ClientRects / Audio 种子、桌面 GPU、屏幕分辨率与硬件档位，确保**同一环境跨重启指纹完全稳定，不同环境彼此隔离**。
- **细粒度自定义指纹微调面板、真实硬件语料库与预设模板（[FingerprintEditorDialogView.cs](src/IslesBrowser.Desktop/Views/FingerprintEditorDialogView.cs) / [HardwareProfileCorpus.cs](src/IslesBrowser.Core/Fingerprints/HardwareProfileCorpus.cs)）**：
  - 点击环境行右侧齿轮按钮即可逐项覆写 CPU 核心数、内存档位、触控点数、屏幕分辨率与 DPR、**18 款通过 `isles-0017` 校验的桌面 GPU 预设**（或显式禁用 WebGPU 适配器 `noWebgpuAdapter`）、固定区域 / IANA 时区 / BCP-47 语言 / 经纬度、WebRTC 公网 IP、网络有效类型（`slow-2g`..`4g`）、电池状态、微扰种子，以及**默认启动页 URL、非破坏性预置书签**（启动时无损写入 `Default/Bookmarks` 的 `Isles Presets` 文件夹，不触碰用户个人书签）与**按环境/模板隔离的本地未打包扩展目录**（启动前执行 Fail-Closed `manifest.json` 校验，并通过 `--disable-extensions-except` + `--load-extension` 严格按白名单挂载）。
  - 支持一键按市场占比从 **14 套真实桌面硬件档案**抽选成套配置、一键将当前配置**另存为可复用模板**（`ProfileTemplate`），并在新建环境时直接套用模板或随机真实硬件档案；配合**分组快捷筛选胶囊**、**全局快捷键**（`Ctrl+K` 搜索 / `Ctrl+N` 新建 / `Ctrl+T` 平铺 / `Ctrl+R`/`F5` 刷新 / `Escape` 关窗）、**可选最小化至系统托盘**、**一键克隆**（独立新 ID + 重摇噪声种子）与**多选批量操作栏**（批量错峰启动、批量停止、原子批量换绑代理/改分组、批量安全删除），大幅提升多环境矩阵管理效率。
  - 弹窗顶部实时展示经 `FingerprintPersonaGenerator.ValidateKernelJson` 校验的**离线基线 + 自定义覆写生效人格摘要**（实时预览不发公网出口请求，未锁定的地区/时区/语言仍在实际启动时按出口 IP 自动对齐）；所有覆写、启动页、书签、独立扩展、代理健康快照、模板与本地自动化定时任务均持久化于 SQLite（保存带乐观并发 `updated_at` 校验），并在 `.islesbackup` 口令加密备份与 HTTP API 中完整保留。
- **代理测速健康检查、一键平铺窗口、多窗口受控 CDP 同步与自动化任务中心**：
  - **代理池测速与健康徽章（[ProxyHealthCheckService.cs](src/IslesBrowser.Infrastructure/Networking/ProxyHealthCheckService.cs)）**：支持单条与并发批量测速（复用本地 SOCKS5 中继与出口接口，离线模式自动回退纯 TCP 连通性探测，错误全程脱敏并持久化延迟/国家/IP 快照），在代理池与环境行实时展示绿色延迟或红色离线告警。
  - **一键窗口平铺与受控 CDP 多窗口同步（[Win32WindowLayoutService.cs](src/IslesBrowser.Infrastructure/Kernel/Win32WindowLayoutService.cs) / [CdpWindowSynchronizer.cs](src/IslesBrowser.Infrastructure/Automation/CdpWindowSynchronizer.cs)）**：支持 `Grid` / `Horizontal` / `Vertical` / `Cascade` 四种模式 NativeAOT 安全排布运行中浏览器窗口；并提供**零 Win32 全局钩子**的受控 CDP 多窗口同步器（选定 1 个主控窗口 + 多个从属窗口，附带 CSPRNG 拟人随机延迟抖动与单字段/64 KB UTF-8 载荷上限防护，实时镜像或显式广播导航/点击/输入/滚动）。
  - **桌面端自动化任务中心（[AutomationPageView.cs](src/IslesBrowser.Desktop/Views/AutomationPageView.cs) / [AutomationScheduleBackgroundRunner.cs](src/IslesBrowser.Infrastructure/Automation/AutomationScheduleBackgroundRunner.cs)）**：自动扫描 `<dataDir>/artifacts/` 下的单任务 `receipt.json` 与批量 `batch-report.json` 回执、展示成功率/耗时/错误摘要与产物数并支持一键重跑；内置轻量级本机定时任务 CRUD 与防并发重叠后台调度器。
- 启动前由 [EgressIpLookupService.cs](src/IslesBrowser.Infrastructure/Networking/EgressIpLookupService.cs) 通过本地 SOCKS5 中继按配置的出口 IP 接口（默认 `https://ipwho.is/`）探测出口 IP、国家码、IANA 时区与经纬度（超时 5 秒，离线自动回退；在「设置」中将出口查询接口**留空保存**即可持久化关闭公网出口探测，进入纯离线模式）。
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
        UI["无边框主壳子 MainShellView (分部解耦) + 14 个子视图/弹窗<br/>WorkspaceController（仅依赖 Core）· 快捷键/托盘/任务中心"]
        DI["AppServices（组合根 DI 装配）"]
    end

    subgraph Cli["IslesBrowser.Cli (IsAotCompatible) + automation/"]
        CLI["isles CLI / 无头 HTTP API (serve)<br/>stdio MCP Server (mcp) / Node.js 运行器 (runner.mjs)"]
    end

    subgraph Core["IslesBrowser.Core (零外部 I/O · IsAotCompatible)"]
        MODEL["领域模型与校验<br/>Profile / Extension / ProxyParser / AppSettings / 自动化契约"]
        PERSONA["确定性人格引擎<br/>FingerprintPersonaGenerator<br/>Schema v1 镜像预检 · JSON 源生成"]
    end

    subgraph Infra["IslesBrowser.Infrastructure (IsAotCompatible)"]
        STORE["SQLite 仓储 + JsonSettingsStore<br/>模板/扩展/定时任务/单事务快照备份"]
        CRYPTO["DPAPI / POSIX AES-256-GCM (严格 0600) · ProfileKeyStore<br/>FileProfileLeaseManager (Win/Linux/macOS 租约锁)"]
        NET["LocalSocks5Relay · ProxyHealthCheckService<br/>EgressIpLookupService · LocalCheckupServer"]
        LAUNCH["Win32/POSIX 管道启动器 · ProfileSessionManager<br/>Win32WindowLayoutService · CdpWindowSynchronizer<br/>AutomationScheduleBackgroundRunner · ChromiumBookmarksSeeder"]
    end

    subgraph Kernel["Isles Chromium 159 内核"]
        CHROME["chrome.exe + chrome.dll + ffmpeg.dll<br/>57 个补丁 (含 CIG ffmpeg 放行) · Fail-Closed · 共享只读内存"]
    end

    UI --> MODEL
    DI --> UI
    DI --> Infra
    CLI --> MODEL
    CLI --> LAUNCH
    LAUNCH --> PERSONA
    LAUNCH --> CRYPTO
    LAUNCH --> NET
    LAUNCH --> STORE
    STORE --> MODEL
    LAUNCH -->|"Win32 匿名管道 (JSON + 32B Key)<br/>--proxy-server + --host-resolver-rules"| CHROME
```

### 点击「打开环境」后的完整启动时序

```mermaid
sequenceDiagram
    actor User as 用户
    participant UI as MainShellView
    participant Ctrl as WorkspaceController
    participant Mgr as ProfileSessionManager
    participant Relay as LocalSocks5Relay
    participant Geo as EgressIpLookupService
    participant Pipe as Win32PipeProcessLauncher
    participant Kernel as Isles chrome.exe (159)

    User->>UI: 点击「打开 / Launch」
    UI->>Ctrl: LaunchProfileAsync(profile, kernel)
    Ctrl->>Mgr: LaunchAsync(profile, kernel, settings)
    opt 已绑定上游代理
        Mgr->>Mgr: DPAPI 解密上游代理凭据
        Mgr->>Relay: 启动 127.0.0.1:随机端口 RFC 1928 中继
    end
    opt 已配置有效出口查询地址
        Mgr->>Geo: 查询出口 IP / 时区 / 经纬度 (有绑定代理时经中继，5s 超时回退)
        Geo-->>Mgr: EgressNetworkInfo (或离线回退)
    end
    Mgr->>Mgr: 读取/生成 32B os_crypt 密钥 + 生成并预检 Schema v1 JSON
    Mgr->>Pipe: CreatePipe × 2 + 写入负载 + CreateProcessW(HANDLE_LIST)
    Pipe->>Kernel: 仅继承两个读端句柄启动 (不落盘、不进 argv)
    Pipe-->>Pipe: 父进程关闭写端 (送达 EOF)
    Kernel->>Kernel: isles-0010/0016/0017 严格校验并映射到共享内存
    Mgr->>Mgr: 早期健康检查 (捕获退出码 78 或异常退出)
    Mgr-->>Ctrl: 返回 ProfileLaunchResult (含 Session: ProfileSessionInfo)
    Ctrl-->>UI: 返回 ProfileLaunchResult
    UI-->>User: 行状态切换为「运行中」并展示「关闭」按钮
```

---

## 快速开始

### 环境要求

| 依赖项 | 要求说明 |
|---|---|
| **操作系统** | Windows 10 / 11 x64（完整桌面端、Win32 匿名管道、DPAPI 与预编 Chromium 159 内核）；`Core` / `Infrastructure` / `Cli`（含 HTTP API、MCP、POSIX `--fury-fp-fd` 管道与 AES-256-GCM 本地密钥库）支持 Linux / macOS 构建运行与 CI 矩阵验证 |
| **.NET SDK** | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（版本由 [global.json](global.json) 锁定） |
| **运行时与工具** | Git、PowerShell 5.1+、**Node.js ≥ 22**（运行完整测试集与 `automation/` 零依赖 JS 运行器所需） |

### 构建、测试与启动客户端

以下为核心本地验证子集；完整 CI（[.github/workflows/ci.yml](.github/workflows/ci.yml)）还会额外执行 Desktop 与 CLI 的标准/NativeAOT 发布、PowerShell 脚本 AST 校验以及 `node --check` 语法检查：

```powershell
# 1. 克隆仓库
git clone https://github.com/smallpeanutbaby/Isles-Browser.git
cd Isles-Browser

# 2. 按提交的 packages.lock.json 锁定还原并校验代码格式
dotnet restore IslesBrowser.sln --locked-mode
dotnet format IslesBrowser.sln --verify-no-changes --no-restore

# 3. Release 全量编译（强制 0 警告、开启 StyleCop 文档、AOT 与代码分析器）
dotnet build IslesBrowser.sln --configuration Release --no-restore

# 4. 运行全部自动化测试（含可选 XPlat Code Coverage；若本机尚未同步 Chromium 内核，真实内核集成测试会自动跳过）
dotnet test IslesBrowser.sln --configuration Release --no-build --collect:"XPlat Code Coverage"

# 5. 校验内核补丁配置键规则一致性（预期输出: OK: consistent）
powershell -NoProfile -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 6. 运行桌面客户端，或执行独立 NativeAOT 发布 / 自动化发布脚本打包双变体 ZIP（便携 NativeAOT + 框架依赖）及 SHA256SUMS.txt
dotnet run --project src/IslesBrowser.Desktop --configuration Release
# dotnet publish src/IslesBrowser.Desktop/IslesBrowser.Desktop.csproj -c Release -r win-x64 -p:NativeAot=true -p:NuGetLockFilePath="obj\aot.lock.json" -o artifacts/publish-aot
# powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Version 0.2.2 -Flavor all -OutputDir artifacts\release
```

### 启动参数与环境变量

| 参数 / 环境变量 | 说明 | 示例 |
|---|---|---|
| `--data-dir <path>` | 便携模式：覆盖默认数据目录（默认 `%LOCALAPPDATA%\IslesBrowser`） | `IslesBrowser.Desktop.exe --data-dir D:\IslesPortable` |
| `--software` | 强制 AwAUI 使用 CPU 软件光栅化渲染（兼容无 GPU / 远程桌面环境） | `IslesBrowser.Desktop.exe --software` |
| `--enable-api` / `--api-port <port>` | 启动桌面端时直接开启本地回环自动化 HTTP API（默认随机空闲端口） | `IslesBrowser.Desktop.exe --enable-api --api-port 19422` |
| `ISLES_KERNEL_PATH` | 环境变量指定内核目录或 `chrome.exe` 路径 | `$env:ISLES_KERNEL_PATH = "D:\kernels\isles-oss"` |

---

## 本地 CDP、CLI、HTTP API 与 MCP 自动化

> [!TIP]
> **完整开发与接口手册请见专项文档：[docs/AUTOMATION.md](docs/AUTOMATION.md)（[English](docs/AUTOMATION.en.md)）与 [docs/openapi.yaml](docs/openapi.yaml)**，涵盖 HTTP API 端点、授权要求与状态码、CLI 命令（含并发 `isles batch run` 与 AI Agent 任务）、零依赖 TypeScript / Python SDK、Playwright 接管示例、3 种 Cookie 迁移格式以及 MCP 工具完整参数表。

Isles Browser 提供可选（默认关闭）、严格回环（`127.0.0.1`）的四大自动化接口，全程保持 `navigator.webdriver === false`（`fury/0300`）、独立 `os_crypt` 持久登录态、跨进程租约锁与防 DNS 泄露本地中继：

| 能力 | 入口 | 核心说明 |
|---|---|---|
| **受控本地 CDP** | 桌面端「设置」或 `isles launch --cdp` | 仅绑定 `127.0.0.1`，清理并校验 `DevToolsActivePort` + `/json/version`，可直接用 Playwright `chromium.connectOverCDP(...)` 接管 |
| **本地认证 HTTP API + SDK** | 桌面端开关 / `--enable-api` / `isles serve` | `/api/v1/*` 端点（含 [docs/openapi.yaml](docs/openapi.yaml) 与零依赖 [TypeScript](sdk/typescript/isles-client.mjs) / [Python](sdk/python/isles_browser/client.py) SDK）；校验 `Host` 防 DNS Rebinding、拒绝全部 `Origin` 请求、恒定时间 `Authorization: Bearer <token>` 鉴权；控制浏览器需短期能力令牌，脚本求值、Cookie 与原始 CDP 另需管理员令牌 |
| **原生 CLI 与并发批量运行器** | `src/IslesBrowser.Cli`（`isles.exe`）+ `automation/runner.mjs` | 覆盖 `diagnose`、`serve`、`profiles`（含 `clone`）、`proxies`（含 `check`）、`templates`、`sessions arrange`、`sync`、`cookies`、`isles run`、`isles batch run`（并发执行并输出 JSON/Markdown 汇总报告）与 AI Agent 任务（`isles agent`） |
| **原生 stdio MCP Server** | `isles mcp` | 零依赖 JSON-RPC 2.0 MCP `2024-11-05` 服务端；脚本求值、Cookie、删除环境与代理/扩展变更默认隐藏，需以 `--allow-admin-tools` 启动。可直接接入 Claude / Cursor / VS Code / Antigravity / Codex |

> [!NOTE]
> `isles serve` 为前台常驻守护进程（后续命令需另开终端），构建产出的 `isles.exe` 不会自动加入 `PATH`；关于登录态复用规则、Node.js ≥ 22 要求以及预编 Chromium 159 内核渲染进程 CIG 已知限制，详见 [docs/AUTOMATION.md](docs/AUTOMATION.md#9-安全边界已知限制与常见问题)。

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
| 带协议四段冒号串 | `socks5://198.51.100.10:1080:username:password`、`http://[2001:db8::1]:8080:username:password` |
| 无认证 URI | `socks5://127.0.0.1:1080`、`http://proxy.example.com:3128` |
| IPv6 代理 | `socks5://user:pass@[2001:db8::1]:1080`、`[2001:db8::1]:1080` |
| 四段冒号串（默认 SOCKS5） | `198.51.100.10:1080:username:password` |
| 两段冒号串（默认 SOCKS5） | `198.51.100.10:1080` |

---

## 内核编译与管理

仓库严格遵循开源最佳实践，不提交 400+ MB 的编译产物二进制文件。所有补丁、GN 配置与构建脚本均位于 [kernel/](kernel/README.md) 中，可在本地按固定版本与补丁独立自编译（注：`build.ps1` 对 `alternate_cdm_storage_id_key` 优先采用显式 `-CdmKey`，未指定时读取环境变量 `ISLES_CDM_STORAGE_ID_KEY`，仅当最终值为空或全空白时才临时随机生成）。

### 硬件与构建前提

- **构建工具链**：需预先准备 `<Root>\depot_tools`（提供 `gclient.bat`、`gn.bat`、`autoninja.bat`）以及 Visual Studio Windows C++ 桌面开发工具链与 Windows SDK（可用 `-VsInstall` 或 `$env:vs2026_install` 指定安装路径）。
- **路径要求**：Chromium 源码务必放在短纯 ASCII 路径（如 `D:\chromium`），避免 Windows 路径超长或中文路径导致 `gn` / `ninja` 报错。
- **磁盘空间**：源码 + `depot_tools` + 单套 Release 构建输出建议预留 **≥ 120 GB** 可用空间。
- **内存与并发参数 `-Jobs`**：Chromium 使用 `clang-cl` 编译单个 C++ 翻译单元峰值可占 1.5–2.5 GB 内存，满核并发在 32–64 GB 内存机器上容易触发 `clang-cl` OOM 崩溃；建议显式指定 `-Jobs`：
  - `32 GB` 内存：建议 `-Jobs 8`
  - `64 GB` 内存：建议 `-Jobs 14`
  - `128 GB+` 内存：可不限（`-Jobs 0`）

### 双 GN 编译配置对比

| 配置项 | `windows-x64-oss.gn`（默认） | `windows-x64-full.gn` |
|---|---|---|
| **适用场景** | 无专利顾虑的开源公开发行版 | 个人本机自编译（完整视频播放兼容） |
| `proprietary_codecs` | `false`（仅 VP8/VP9/AV1/Opus/Vorbis） | `true`（额外启用 H.264 / AAC） |
| `ffmpeg_branding` | `"Chromium"` | `"Chrome"` |
| `is_component_ffmpeg` | `true`（独立动态链接 `ffmpeg.dll`） | `true`（独立动态链接 `ffmpeg.dll`） |
| `generate_about_credits` | `true`（内嵌完整 `chrome://credits` 许可页） | `true`（内嵌完整 `chrome://credits` 许可页） |
| `bundle_widevine_cdm` | `false`（永不打包 Widevine） | `false`（永不打包 Widevine） |
| `alternate_cdm_storage_id_key` | 构建时注入（`-CdmKey` / `ISLES_CDM_STORAGE_ID_KEY`，未提供时随机生成，不入 Git） | 构建时注入（`-CdmKey` / `ISLES_CDM_STORAGE_ID_KEY`，未提供时随机生成，不入 Git） |

### 完整编译与同步命令（请在仓库根目录执行）

```powershell
# 1. 拉取锁定的 Chromium 159.0.8154.59 源码（切换 tag 遇到脏工作区时保护已有修改，需显式加 -ForceReset 才重置）
powershell -ExecutionPolicy Bypass -File kernel\scripts\fetch-chromium.ps1 -Root D:\chromium

# 2. 按 kernel/patches/series 顺序打上全部 57 个补丁并验证键覆盖
powershell -ExecutionPolicy Bypass -File kernel\scripts\apply-patches.ps1 -Src D:\chromium\src
powershell -ExecutionPolicy Bypass -File kernel\scripts\check-config-keys.ps1

# 3. 编译内核（若安装了自定义路径 Visual Studio，可通过 -VsInstall 指定）
powershell -ExecutionPolicy Bypass -File kernel\scripts\build.ps1 -Config windows-x64-oss -Src D:\chromium\src -Jobs 14

# 4. 严格校验必需运行时文件（含 chrome.exe / chrome.dll / ffmpeg.dll / kernel.json）并经预检暂存同步到 kernel\current\（失败自动还原 previous）
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -From D:\chromium\src\out\windows-x64-oss
```

### 版本切换、账本一致性校验与一键回滚

- `apply-patches.ps1` 与 `lib-patches.ps1` 会校验 `series` 清单非空/无重复、记录基线 `HEAD`（`base.txt`）与每份补丁副本 SHA256，并在隔离临时 Git 副本中按 `N-1..0` 逐层验证全部已应用补丁均可干净逆向还原，从而捕获大部分工作树内容漂移与残缺账本（注：无法检测未影响补丁上下文的额外无关改动）；写账本失败时自动反向补偿回退。
- 每次执行 `sync-kernel.ps1` 会在跨进程命名互斥锁保护下，先自动检测并修复上次异常中断留下的半轮转目录（同时支持首次升级无 `previous.old` 与多版本 `previous.old`/`swap` 断点，损坏布局则保留现场中止），再于独立暂存目录 `kernel\current.new\` 完成全套完整性与版本号匹配校验后执行带补偿的目录轮转。
- 若需回退到上一版内核，直接运行：

```powershell
powershell -ExecutionPolicy Bypass -File kernel\scripts\sync-kernel.ps1 -Rollback
```

---

## 57 个补丁全景

完整应用顺序见 [kernel/patches/series](kernel/patches/series)，由 **41 个上游 BSD-3 基础指纹补丁**（`kernel/patches/fury/`）+ **16 个 Isles Browser 独立品牌与安全加固补丁**（`kernel/patches/isles/`）组成：

### 1. 基础指纹能力补丁（`kernel/patches/fury/`，BSD-3-Clause）
- **配置与跨进程通道**：`0001` 配置解析与只读共享内存通道、`0110` 独立 `os_crypt` 密钥提供者
- **身份与硬件**：`0010` Navigator 基础信息、`0011` Client Hints（低熵/高熵一致）、`0012` CPU 核心与设备内存、`0020` 屏幕几何、`0021` 滚动条宽度、`0120` 内存上限、`0121` 电池状态、`0122` 网络信息、`0123` 内置 AI 开关
- **图形与音频**：`0030` Canvas 像素微扰、`0031` WebGL 参数、`0032` WebGPU 适配器、`0040` WebAudio 噪声、`0041`/`0042` 语音合成、`0060` 媒体设备计数
- **字体、地区与网络**：`0050`/`0051`/`0052` 字体回退/平台/Font Access 过滤、`0070`/`0071` WebRTC 策略与合成候选、`0080`/`0081`/`0082`/`0083` ICU 时区 / Intl 语言 / 地理位置 / `lastModified` 时区
- **纯净度与体验**：`0063`/`0064`/`0065` CDM 无 RLZ 与无签名、`0300` 移除 `cdc_` 自动化痕迹、`0302`/`0303` DevTools 与数据导出锁、`0901`–`0908` 禁用 Google 后台服务（含默认关闭 Google Safe Browsing 与扩展后台自动更新以消除非主动外联）、API Key 横幅、任务栏防固定与窗口环境名/徽章（已排除 `0900-branding.patch` 与 `0033-client-rects.patch`）

### 2. Isles Browser 独立品牌、图标与加固补丁（`kernel/patches/isles/`）

<details open>
<summary><b>展开 / 收起全部 16 个 Isles 独立补丁明细</b></summary>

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
| `isles-0024-allow-component-ffmpeg-cig.patch` | 在 Windows 渲染进程 `PreSpawnChild` 中按存在性为独立 `ffmpeg.dll` 调用 `AllowExtraDll`，消除组件化 FFmpeg 下渲染器 CIG `0x241` 冲突并保持完整沙箱 |

</details>

---

## 指纹配置 Schema v1

内核通过匿名管道接收严格 RFC 8259 JSON（不允许注释和尾随逗号），由 [FingerprintPersonaGenerator.cs](src/IslesBrowser.Core/Fingerprints/FingerprintPersonaGenerator.cs) 自动生成并在发送前完成镜像预检：

<details>
<summary><b>展开查看完整 Schema v1 JSON 负载示例</b></summary>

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

</details>

---

## 本地数据存储与隐私

所有数据默认存储在 `%LOCALAPPDATA%\IslesBrowser\`（macOS 默认 `~/Library/Application Support/IslesBrowser/`，Linux 默认 `$XDG_DATA_HOME/isles-browser/` 或 `~/.local/share/isles-browser/`；均可通过 `--data-dir` 覆盖），**没有任何远程上报、账户体系或后台遥测**：

```text
<dataDir>\  (Windows 默认 %LOCALAPPDATA%\IslesBrowser\)
├── isles.db                              # 本地 SQLite 数据库（user_version = 7，WAL 模式 + 迁移守卫；含 profiles/proxies/profile_templates/automation_schedules 与 agent_* 表；代理密码密文存储）
├── settings.json                         # 界面主题、语言、系统托盘行为、内核路径、自动化开关与出口查询地址（临时文件原子替换；损坏自动备份 .bad-*）
├── automation-api.json                   # 本地回环自动化 API 敏感运行期发现文件（含端口、Bearer Token 与管理员令牌；正常停机对本进程文件尽力清理，异常退出可能残留）
├── .isles-master.key / .isles-master.salt # 仅 Linux/macOS 生成：POSIX AES-256-GCM 密钥文件（0600 权限）或 ISLES_MASTER_PASSPHRASE 盐值
├── secrets\                              # AI 供应商 API 密钥（加密存储）
├── logs\
│   ├── agent-audit.jsonl                 # Agent 与 MCP 操作审计记录，包括被拒绝的操作（可用 isles agent audit 查看）
│   └── isles-yyyyMMdd.log                # 零依赖本地按日滚动诊断日志（保留近 7 天，替换 CR/LF 防注入，不记录代理密码、Bearer Token 或浏览目标域名；运维日志可能记录配置的代理端点与环境 ID）
├── artifacts\
│   └── <run-id>\receipt.json / batch-report.json # 自动化运行器与批量运行回执产物（供桌面端「自动化任务中心」扫描展示历史与一键重跑）
├── locks\
│   ├── workspace-host.lock               # 独占宿主锁：同一数据目录同一时刻只由一个进程管理
│   ├── master-secret.lock                # 仅 Linux/macOS 生成：POSIX 主密钥/盐值首次初始化跨进程独占锁
│   └── <profile-guid>.lock               # 跨进程独占环境租约锁（支持 Windows Toolhelp32、Linux /proc 与 macOS ps -ww 孤儿探测与安全恢复）
└── profiles\
    └── <profile-guid>\
        ├── .isles-oscrypt.dpapi          # 该环境专属 32 字节 os_crypt 密钥（Windows DPAPI CurrentUser / POSIX AES-256-GCM 保护，严格 0600 权限原子落盘）
        ├── .isles-oscrypt.lock           # 环境密钥首次初始化跨进程独占锁（防止多实例/跨进程 POSIX rename 并发覆盖）
        └── user-data\                    # 该环境完全隔离的 Chromium 用户资料、缓存、扩展、无损预置书签与加密 Cookie
```

> [!IMPORTANT]
> **永久删除与窗口关闭语义**：删除已停止环境前会弹出二次确认框，确认后同步删除 SQLite 记录与磁盘 `profiles\<profile-guid>\` 目录（启动中或运行中的环境会被按 ID 互斥锁拦截；若目录被外部占用导致清理失败，界面会保留警告并提供独立「重试清理」入口）。关闭桌面端主窗口时，若未开启「关闭时最小化至系统托盘」则自动取消并等待在途自动化任务、优雅停机全部受管浏览器窗口与本地 SOCKS5 中继；开启最小化到托盘后点击关闭仅隐藏主窗口，从系统托盘菜单选择「退出」时再统一执行完整停机。

---

## 多语言（中英双语）与扩展

桌面端内置 **简体中文 (`zh-CN`)** 与 **English (`en-US`)** 两套嵌入式 JSON 词条（外加「跟随系统」自动匹配），通过侧边栏左下角按钮或「设置 → 外观与语言」一键切换、即时生效：

- [zh-CN.json](src/IslesBrowser.Desktop/Localization/Locales/zh-CN.json)
- [en-US.json](src/IslesBrowser.Desktop/Localization/Locales/en-US.json)
- 本地化引擎：[AppLocalizer.cs](src/IslesBrowser.Desktop/Localization/AppLocalizer.cs)

如需扩展新语言，需在 `Localization/Locales/` 放入新的 `<bcp47>.json`、在 `AppLocalizer` 注册，并同步更新 [AppLocalizerTests.cs](tests/IslesBrowser.Tests/Localization/AppLocalizerTests.cs) 中的内置语言计数断言（测试同时校验所有词条键与 `{0}`/`{1}` 占位符 100% 一致）。

---

## 工程规范与测试覆盖

项目在 [Directory.Build.props](Directory.Build.props)、[.editorconfig](.editorconfig) 与 [stylecop.json](stylecop.json) 中启用了严格编译期质量门禁：

- `TreatWarningsAsErrors = true` + `AnalysisLevel = latest-recommended` + `EnforceCodeStyleInBuild = true` + `dotnet format --verify-no-changes`
- `StyleCop.Analyzers` 全量中文 XML 文档注释检查与单文件单类型约束（`SA1402` / `SA1649`），全量日志采用 `[LoggerMessage]` 源生成（`CA1848` / `CA1873`）
- **NativeAOT 兼容、供应链锁定与自动化发布资源流程**：全量 JSON 序列化采用 `JsonSerializerContext` 源生成、`Core`/`Infrastructure`/`Cli` 声明 `IsAotCompatible=true`、`global.json` 锁定 SDK、全部 5 个项目纳入 `packages.lock.json`（CI 强制 `--locked-mode` + Desktop/CLI 独立 `win-x64` NativeAOT 发布验收 + `node --check`（含 `sdk/typescript/isles-client.mjs`）+ Python `py_compile` + GitHub Actions 完整 40 位 SHA 固定与最小 `contents: read` 权限）。[scripts/package-release.ps1](scripts/package-release.ps1) 与 [.github/workflows/release.yml](.github/workflows/release.yml) 支持推送 `v*.*.*` 标签或手动触发自动打包便携 NativeAOT 版（`IslesBrowser-<ver>-win-x64-portable.zip`）与框架依赖版（`IslesBrowser-<ver>-win-x64-framework-dependent.zip`），自动附带 `docs/openapi.yaml` 与 `sdk/`（TypeScript / Python SDK）、剔除 `.pdb` 与程序集 `.xml` 注释文档、强拦 `widevinecdm*` 与缺失运行/合规文件、对实建归档执行解压后 `isles.exe --help` 冒烟、经同卷批次暂存原子落盘并生成归档内 `RELEASE-MANIFEST.json` 与 `SHA256SUMS.txt`，在独立 Linux 作业核对精确资产集合、`sha256sum -c` 校验和完整性与目标 tag 提交绑定后发布 GitHub Release。
- **自动化测试**（`tests/IslesBrowser.Tests/`，集成 Coverlet `XPlat Code Coverage`；Windows CI 无本地内核时自动跳过真实内核测试；同时在 `ubuntu-latest` 与 `macos-15-intel` CI 矩阵上验证全量跨平台 Core / Infrastructure / CLI / HTTP API / MCP / SDK、POSIX `0600` 密钥权限收紧与跨 OS 进程租约恢复测试）

<details>
<summary><b>展开查看自动化测试模块清单</b></summary>

- **隔离扩展管理与 SQLite 迁移**（`ProfileExtensionManagementTests`）：本地未打包扩展路径防注入与 `manifest.json` Fail-Closed 校验、Windows/POSIX `--disable-extensions-except` + `--load-extension` 注入、SQLite v3→v4 无损迁移、模板/备份往返、启动前拦截、HTTP `POST /api/v1/profiles/bulk-extensions` 与 MCP `extensionPaths` `oneOf` 契约
- **自动化任务中心与本机定时调度**（`AutomationTaskCenterTests`）：`AutomationScheduleDraft` 强校验、`SqliteAutomationScheduleRepository` CRUD 与外键置空、`FileAutomationReceiptStore` 单任务/批量回执解析与损坏 JSON 容错、`AutomationScheduleBackgroundRunner` 到期判定与防并发重叠执行
- **桌面高频 UX 与快捷键重构**（`DesktopUxAndShortcutsTests`）：分组快捷筛选胶囊与组合搜索、五组全局快捷键分发与弹窗/IME/长按防误触、`FingerprintFormState` 扩展目录无损往返及系统托盘关闭行为持久化
- **本地 CDP、自动化 API、CLI、MCP、并发批量运行器与 SDK**（`BrowserCookieParserTests`、`LocalAutomationApiServerTests`、`CliAndMcpTests`、`CdpClientAndRunnerIntegrationTests`、`CdpActionsAndWindowSyncTests`、`ExtendedApiCliMcpAndSdkTests`、`RealKernelCdpEndToEndTests`）：受控回环 CDP 端口与交互原语（`click`/`type`/`wait`/`scroll`）、受控 CDP 多窗口同步器（含单字段与 64 KB UTF-8 载荷上限加固）、HTTP API 端点与 OpenAPI 3.1 契约核对、零依赖 TypeScript SDK 实连、MCP 工具与安全模式、`isles batch run` JSON/Markdown 汇总报告、Cookie 脱敏解析与真实 Chromium 159 端到端验证
- **指纹人格、18-GPU/14-档案真实硬件语料库与 C#↔C++ 契约**（`FingerprintPersonaGeneratorTests`、`FingerprintOverridesTests`、`HardwareProfileCorpusTests`、`KernelPatchContractTests`）：确定性种子、18 款 GPU 预设与 14 套市场加权硬件档案（全量通过 `isles-0017` 与 75 规则镜像预检）、`FingerprintFormState` 启动页/书签/硬件抽样往返与非法覆写 Fail-Closed 拦截
- **代理健康测速、窗口平铺与非破坏性书签同步**（`ProxyHealthCheckServiceTests`、`WindowLayoutCalculatorTests`、`ChromiumBookmarksSeederTests`）：在线出口测速与离线纯 TCP 回退、错误脱敏与 SQLite 快照落库、4 种窗口排布几何无越界/无重叠校验、`Default/Bookmarks` 非破坏性同步与清理
- **跨平台 Core / Infrastructure / CLI 安全底座**（`CrossPlatformSupportTests`）：Windows/macOS/Linux XDG 路径解析、POSIX AES-256-GCM 密钥保护器（`0600` 主密钥与 `ISLES_MASTER_PASSPHRASE` PBKDF2-SHA256 防篡改）及 POSIX `--fury-fp-fd`/`--fury-oscrypt-fd` 命令行拼装
- **SQLite 历史版本迁移与环境模板/批量事务**（`SqliteRepositoryTests`、`SqliteV3AndTemplatesTests`、`JsonSettingsStoreTests`）：历史版本无损升级、`startup_urls`/`bookmarks` 校验、原子批量换绑代理/改分组、模板 CRUD 与 `.islesbackup` 完整往返
- **会话生命周期与并发边界**（`ProfileSessionManagerTests`）：按 ID 串行启动、异常/取消补偿回收、早期退出码 78 诊断、与 `Dispose()` / 重叠 `StopAllAsync` 并发竞争、空停后再启动与连续多轮同步退出回归
- **离线自检服务与批量迁移**（`LocalCheckupServerTests`、`BatchProxyParserTests`、`BackupArchiveCryptoTests`、`WorkspaceTransferServiceTests`、`WorkspaceControllerBackupTests`）：回环 CSP 路由、多行解析与凭据脱敏、PBKDF2+AES-GCM 防篡改加解密、单只读事务导出快照、导出失败保留旧备份文件、单事务原子导入与重复 ID / 悬挂引用拒绝、回滚重试
- **本地 SOCKS5 中继**（`LocalSocks5RelayTests`）：带 Basic 认证的 HTTP CONNECT 与 RFC 1929 SOCKS5 上游端到端回环转发、CRLF 注入/超大响应头拦截、UDP ASSOCIATE 拒绝校验
- **出口地理探测**（`EgressIpLookupTests`）：多格式 JSON 解析与失败/IPv6 回退
- **匿名管道命令行**（`Win32PipeProcessLauncherTests`）：Windows `CommandLineToArgvW` 引号与尾随反斜杠转义、句柄开关、防 DNS 泄露规则与零敏感信息验证
- **密钥、租约与存储**（`DpapiSecretProtectorTests`、`ProfileKeyStoreTests`、`SqliteRepositoryTests`、`JsonSettingsStoreTests`）：Windows 真实 DPAPI 加解密、32B 密钥并发无覆盖原子落盘、SQLite `user_version` 迁移与外键级联解绑、配置并发原子更新与损坏文件备份
- **代理串解析**（`ProxyParserTests`）：多协议 URI / 冒号串 / IPv6 / 显式端口 / 重复凭据边界校验
- **内核定位与同步/补丁脚本**（`LocalKernelLocatorTests`、`KernelScriptsTests`）：PE 头与同级文件校验、`ISLES_KERNEL_PATH` 第四顺位、`sync-kernel.ps1` 占用保护/首次与多版本中断恢复/`-Rollback`、真实临时 Git 仓单/多补丁漂移、副本哈希篡改与残缺账本拒绝测试
- **多语言、日志与桌面冒烟**（`AppLocalizerTests`、`DesktopShellSmokeTests`）：词条键与占位符一致性、`KernelSourceKind` 双语映射、滚动文件日志落盘、AwAUI + AwA.Arc 与 `WorkspaceController` 装配（含启动/删除互斥与磁盘清理失败重试）
- **开源合规与自动化发布打包守卫**（`RepositoryComplianceTests`、`ReleasePackagingTests`）：许可证与第三方声明正文及精确版权核对、GN 去除注释后的有效值验证、禁止旧品牌与硬编码 CDM 密钥、`scripts/package-release.ps1` 实测打包/`.pdb` 剔除/`SHA256SUMS.txt` 校验/`widevinecdm` 与缺文件拦截，以及 `.github/workflows/release.yml` 40 位 SHA 与最小权限断言

</details>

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

第 1 步至第 8 步核心里程碑（覆盖工程底座、57 个加固补丁、匿名管道、防 DNS 泄露中继、离线自检、CDP / HTTP API / CLI / MCP、细粒度指纹编辑器、自动化发布、效率套件、多窗口协同、TS/Python SDK、跨平台底座、独立扩展隔离管理、桌面自动化任务中心、高频 UX 快捷键/托盘，以及内置 AI Agent 安全运行时、零侵入 MV3 侧边栏、Per-Profile Subagent 编排与全界面 Studio 焕新）已全部交付完成。

> 👉 完整里程碑明细与后续演进规划请参阅独立文档：**[docs/ROADMAP.md](docs/ROADMAP.md)**（[English](docs/ROADMAP.en.md)）。

---

## 参与贡献与致谢

- **仓库维护者（管理员）**可直接向 `main` 分支提交推送（已取消强制管理员绕过限制）；**外部社区贡献者**通过 **Fork → 功能分支 → Pull Request → CI 校验与 Code Owner 审查** 合入。提交前请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 与 [SECURITY.md](SECURITY.md)。
- 致谢 [Chromium](https://www.chromium.org/)、[AwAUI & AwA.Arc](https://github.com/AwAUI/AwAUI)、[Fury `core/patches/` (BSD-3-Clause)](https://github.com/furyteamtop/fury-antidetect-browser) 与 [Lucide Icons](https://lucide.dev/) 等优秀开源项目。

<div align="center">

---

<sub>MIT Licensed · Local-First · Zero Telemetry · <a href="#top">↑ 返回顶部</a></sub>

</div>

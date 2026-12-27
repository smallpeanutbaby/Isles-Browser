<a id="top"></a>

<div align="center">

# Isles Browser 开发路线图

**版本里程碑、已交付能力全景与后续演进规划**

<p>
  <a href="../README.md"><img src="https://img.shields.io/badge/Current%20Release-v0.2.2-16A34A?style=flat-square" alt="Current Release v0.2.2" /></a>
  <img src="https://img.shields.io/badge/Milestones-Step%201%20~%208%20Done-0F766E?style=flat-square" alt="Steps 1-8 Done" />
  <img src="https://img.shields.io/badge/Tests-689%20Passing-512BD4?style=flat-square&logo=checkmarx&logoColor=white" alt="689 Tests" />
</p>

**简体中文** · [English](ROADMAP.en.md) · [← 返回项目主页](../README.md)

</div>

---

## 演进总览

```mermaid
flowchart LR
    S1["第 1 步<br/>工程底座与合规骨架"] --> S2["第 2 步<br/>人格引擎与无盘通道"]
    S2 --> S3["第 3 步<br/>离线自检与加密备份"]
    S3 --> S4["第 4 步<br/>CDP / API / CLI / MCP"]
    S4 --> S5["第 5 步 (v0.1.0)<br/>细粒度指纹与自动发布"]
    S5 --> S6["第 6 步 (v0.2.0)<br/>效率套件 / SDK / 跨平台"]
    S6 --> S7["第 7 步 (v0.2.1)<br/>扩展隔离 / 任务中心 / CIG / UX"]
    S7 --> S8["第 8 步 (v0.2.2)<br/>内置 AI Agent / 侧边栏 / Studio UI"]
    S8 -.-> S9["后续规划<br/>全平台内核 / 自托管加密同步"]
```

---

## 已完成里程碑

### [x] 第 1 步：工程化骨架、合规红线与双语无边框壳子
- **工程与合规门禁**：建立 `Core` / `Infrastructure` / `Desktop` / `Cli` / `Tests` 分层架构，启用 `TreatWarningsAsErrors`、`StyleCop.Analyzers`、`AnalysisLevel=latest-recommended`、`packages.lock.json` 锁定与 MIT / `NOTICE` / `THIRD-PARTY-NOTICES.md` / LGPL 动态 `ffmpeg.dll` 自动化合规守护。
- **首批 56 个 Chromium 159 加固补丁（截至第 1 步，后续于第 7 步扩至 57 个）**：集成 41 个上游 BSD-3 基础指纹补丁（零 AGPL）+ 15 个 Isles 独立安全加固与品牌/原创多尺寸图标补丁，永久禁用 `bundle_widevine_cdm`。
- **无边框桌面端**：基于 AwAUI + AwA.Arc 打造无边框浅色/深色主题界面，内置 `zh-CN` / `en-US` 实时双语切换与 SQLite + Windows DPAPI 本地存储。

### [x] 第 2 步：确定性人格引擎、防 DNS 泄露中继与无盘管道启动
- **确定性指纹人格引擎**：基于 `SHA-256("isles-persona-v1:" + ProfileId)` 生成稳定跨重启的 Schema v1 指纹人格，与 C++ `fury_config.cc` 保持 75 条规则 / 67 个键 / 4 个动态前缀的跨语言契约校验。
- **零磁盘、零 `argv` 匿名管道注入**：通过 Win32 匿名管道与 `PROC_THREAD_ATTRIBUTE_HANDLE_LIST` 传递指纹 JSON 与每环境独立 32 字节 `os_crypt` 密钥（配合 `isles-0013` 无缝 EOF 读取）。
- **防 DNS 泄露本地中继与出口对齐**：每环境独立 `127.0.0.1` RFC 1928 SOCKS5 中继（支持 SOCKS5 / HTTP / HTTPS 上游，拒绝 UDP 绕过）与可选出口 IP / 时区 / 经纬度自动探测。
- **会话生命周期与跨进程租约锁**：按 ID 串行启停、优雅退出优先、早期退出码 `78` 诊断与跨进程锁文件（`locks/<profile-guid>.lock`）。

### [x] 第 3 步：内置离线指纹自检页、批量代理导入与口令加密备份
- **离线指纹自检服务**：零外网 `http://127.0.0.1:<port>/checkup` 安全上下文页面，一次性核验 Main Frame / Dedicated Worker / Same-Origin Iframe 一致性、WebGL↔WebGPU 厂商对齐、Canvas 读回确定性、ClientRects↔`measureText()` 字形对齐与 WebRTC 私网泄露。
- **批量代理导入**：支持多行代理粘贴、实时脱敏错误预览与一键加密入库（涵盖标准 URI、带协议四段冒号串、无协议冒号串及 IPv6 变体）。
- **跨机加密备份（`.islesbackup`）**：采用 PBKDF2-SHA256（310,000 次迭代）+ AES-256-GCM 口令加密导出，单事务原子导入并自动重映射代理外键与目标机重新加密。

### [x] 第 4 步：受控本地 CDP、认证 HTTP API、原生 CLI 与 stdio MCP
- **受控本地 CDP**：默认关闭、仅绑定 `127.0.0.1`，清理并核验 `DevToolsActivePort` + `/json/version`，保持 `navigator.webdriver === false`，兼容 Playwright `connectOverCDP`。
- **本地认证 HTTP API**：零依赖实现回环监听、`Host` 防 DNS Rebinding 校验、拒绝全部 `Origin` 跨源头与恒定时间 Bearer Token 鉴权。
- **原生 CLI 与 MCP Server**：交付 `isles` 命令行工具、CDP Cookie 导入导出（Isles 信封 / Playwright `storageState` / Netscape `cookies.txt`）、原生 stdio JSON-RPC 2.0 MCP Server（`isles mcp`）及兼容 Playwright 自动升级的零依赖 JS 运行器（[automation/runner.mjs](../automation/runner.mjs)）。

### [x] 第 5 步（`v0.1.0`）：自定义指纹细粒度微调面板与自动化发布流程
- **细粒度指纹编辑器**：支持逐项覆写硬件档位、触控点数、分辨率/DPR、GPU、地区/时区/语言/经纬度、WebRTC IP、网络/电池与微扰种子；落地 SQLite `user_version = 2` 迁移、乐观并发 `updated_at` 冲突保护与 75 规则离线实时预览。
- **自动化 Release 发布流水线**：落地 [scripts/package-release.ps1](../scripts/package-release.ps1) 与 [.github/workflows/release.yml](../.github/workflows/release.yml)，支持双变体 ZIP（便携 NativeAOT + 框架依赖）、`.pdb`/`.xml` 剔除、`widevinecdm*` 与合规文件拦截、同卷原子暂存与不完整回滚现场保留、解压后 `isles.exe --help` 冒烟、归档内 `RELEASE-MANIFEST.json` 与独立 Linux `sha256sum -c SHA256SUMS.txt` 核验。

### [x] 第 6 步（`v0.2.0`）：效率套件、多窗口协同、SDK 生态与跨平台底座
- **代理测速与健康徽章**：单条/并发批量测速（自动去重 + 乱序旧时间戳防覆盖）、离线纯 TCP 回退、错误脱敏持久化与 UI 实时延迟/离线徽章。
- **克隆、模板与多选批量操作**：一键克隆（新 GUID + 重摇显式微扰种子）、可复用环境模板 CRUD（`ProfileTemplate`）以及多选批量错峰启动、停止、原子换绑代理/改分组与安全删除（接入引用计数自动回收的 `ProfileOperationGate`）。
- **一键窗口平铺与受控 CDP 多窗口同步**：4 种精确比例无越界排布模式（`Grid`/`Horizontal`/`Vertical`/`Cascade`，NativeAOT Win32 实现）与零全局 Win32 钩子的受控 CDP 主从同步器（CSPRNG 随机抖动 + 串行生命周期管理）。
- **持久化启动页与非破坏性预置书签（截至第 6 步）**：SQLite `user_version = 3`（后于第 7 步演进至 `v4`）存储 `startup_urls` 与 `bookmarks`，启动时非破坏性同步 `Default/Bookmarks` 中受管 `Isles Presets` 文件夹，对损坏既有书签文件 Fail-Closed 保留原字节。
- **自动化与 SDK 生态完善（截至第 6 步）**：新增 CDP `click`/`type`/`wait`/`scroll` 原语、扩展至 **39 个 HTTP API 端点**（后于第 7 步增至 40 个，见 [docs/openapi.yaml](openapi.yaml) OpenAPI 3.1.0）与 **20 项 MCP 工具**（含 `oneOf` 联合 Schema 契约）、`isles batch run` 并发批量执行与 JSON/Markdown 汇总报告（取消时强杀运行器子进程树），并发布零依赖 [TypeScript SDK](../sdk/typescript/isles-client.mjs) 与 [Python SDK](../sdk/python/isles_browser/client.py)。
- **真实硬件语料库与跨平台底座（截至第 6 步）**：内置 18 款通过 `isles-0017` 校验的桌面 GPU 预设 + 14 套市场权重硬件档案；`Core` / `Infrastructure` / `Cli` 完整支持 Windows / macOS / Linux（POSIX `--fury-fp-fd` 匿名管道、POSIX AES-256-GCM `0600` 密钥 / `ISLES_MASTER_PASSPHRASE`、Linux `/proc` + macOS `ps -ww` 跨进程租约恢复与 Ubuntu/macOS CI 矩阵，该阶段交付 **280 项自动化测试**）。

### [x] 第 7 步（`v0.2.1`）：隔离扩展管理、桌面自动化任务中心、CIG 加固与高频桌面 UX
- **Chromium 159 组件化 `ffmpeg.dll` 渲染器 CIG 补丁（第 57 个补丁）**：新增 `isles-0024-allow-component-ffmpeg-cig.patch`，在 Windows 渲染进程 `PreSpawnChild` 中按存在性为独立 `ffmpeg.dll` 放行 `AllowExtraDll`，无需禁用沙箱即可消除 `0x241` 冲突。
- **纵深安全硬化闭环**：`CdpWindowSynchronizer` 强制执行单字段长度上限与单轮 64 KB UTF-8 载荷预算（超限丢弃并记录脱敏告警）；`PosixSecretProtector` 启动加载已有 `.isles-master.key`/`.salt` 时复检并强制收紧至严格 `0600` 权限（无法验证时 Fail-Closed）。
- **按环境/模板隔离的本地未打包扩展管理**：新增 `ProfileExtensionValidator`（路径防注入与启动前 Fail-Closed `manifest.json` 校验）、Windows/POSIX `--disable-extensions-except` + `--load-extension` 隔离注入、SQLite `user_version = 4` 迁移、`.islesbackup` 加密备份往返、第 40 个 HTTP API 端点 `POST /api/v1/profiles/bulk-extensions`、TS/Python SDK、CLI `--extension` 与 MCP `isles_update_profile` `extensionPaths` `oneOf` 契约。
- **桌面自动化任务中心与本机轻量定时调度**：新增「自动化」一级页面（`AutomationPageView`），自动扫描 `<dataDir>/artifacts/` 展示单任务 `receipt.json` 与批量 `batch-report.json` 历史回执及一键重跑，并支持 SQLite `automation_schedules` CRUD 与防并发重叠后台调度（`AutomationScheduleBackgroundRunner`）。
- **高频桌面 UX、壳层重构与 Node 24 / Coverlet CI**：将 `MainShellView` 按职责拆分为多份分部文件并抽离纯逻辑服务（`ProfileGroupFilter` / `ShellShortcutDispatcher` / `DesktopTrayManager`）；新增环境分组快捷筛选胶囊、五组全局快捷键（`Ctrl+K`/`Ctrl+N`/`Ctrl+T`/`Ctrl+R`/`F5`/`Escape`）与可选「关闭时最小化至系统托盘」；全工作流升级为 Node 24 原生 40 位 SHA、macOS 矩阵切至 `macos-15-intel`、接入 `coverlet.collector` `XPlat Code Coverage`，该阶段交付 **302 项自动化测试**。

### [x] 第 8 步（`v0.2.2`）：内置 AI Agent 安全底座、零侵入侧边栏、Per-Profile Subagent 与全界面 Studio 焕新
- **纵深安全 Agent 运行时（Phase 0 ~ Phase 2）**：落地唯一工具总闸 `BrowserToolRuntime`、HMAC `Capability Token`（绑定 `ProfileId`/`SessionGeneration`/`Audience`/`ConnectionNonce`）、独立 `AgentRelayKillSwitch` 心跳断路器与 Pinned-IP `AgentEgressRelay` 防 DNS Rebinding / SSRF 出网闸门、两阶段人工审批（`PreActionGrant` + `PostNavigationRecheck`）与 CAS `ProfileActionLease` 串行动作租约、`workspace-host.lock` 独占宿主状态机、持久长连 `CdpSessionHub`（AXTree + open Shadow DOM / Iframe `Ref` 快照、`DocumentEpoch` 过期拦截、弹窗与上传/下载沙箱）以及 SQLite `user_version = 5` 跨进程迁移与 `agent_runs` / `agent_steps` / `FileAgentSecretStore` / `FileAgentArtifactStore`。
- **双形态交互体验（形态 1 桌面工作台 + 形态 2 浏览器内置零侵入 MV3 侧边栏）**：桌面端交付免滚动对话式 AI Agent 工作台、独立「运营商配置 / 模型配置 / 技能配置 / 插件配置」模块与防长按误批人工审批弹窗；浏览器端内置 `extensions/isles-agent-sidepanel`（零 `content_scripts`、零 `debugger`、零页面指纹污染，通过 OS ACL 本地命名管道 + 父进程谱系校验直连宿主并与桌面工作台双向实时同步）。
- **Per-Profile Subagent 并发编排与跨进程调度租约（Phase 4）**：新增 `depth=1` 的 `AgentSubagentCoordinator`（单环境固定并发 1、独占环境/会话租约与独立预算，`isles agent batch` + HTTP API `/api/v1/agent/*` 扩至 **43 个 OpenAPI 端点**），以及基于 `BEGIN IMMEDIATE` + 心跳续租的跨进程 `automation_schedules` 原子认领。
- **全站 Studio 级视觉与无障碍焕新**：重构深浅双套主题令牌与侧边栏导航层级，消除输入框双层边框与高对比度刺眼描边，补齐键盘可达性、乐观并发冲突无损保留与双语 `1200×760` / `960×620` 几何零溢出测试，全量扩充至 **689 项自动化测试**。

---

## 后续探索方向（Planned / Backlog）

> [!NOTE]
> 以下为社区可共建与后续版本探索方向，具体优先级视实际使用反馈与维护节奏而定，欢迎通过 GitHub Issues 或 Pull Request 参与讨论（参见 [CONTRIBUTING.md](../CONTRIBUTING.md)）。

- [ ] **全平台预编内核与桌面端适配**：补齐 Linux / macOS Chromium 159 GN 配置、补丁编译脚本与跨平台桌面 UI 打包。
- [ ] **团队协作（可选零信任同步）**：在严格保持“本地优先、默认零外联”的前提下，探索用户自托管（S3 / WebDAV / Git）端到端加密配置同步方案。
- [ ] **扩展 `.crx` 自动解包与市场清单**：在已有本地未打包扩展隔离机制之上，支持离线 `.crx` 签名验真解包与扩展版本快照管理。

<div align="center">

---

<sub>[← 返回项目主页](../README.md) · [English](ROADMAP.en.md) · [自动化开发手册](AUTOMATION.md) · <a href="#top">↑ 返回顶部</a></sub>

</div>

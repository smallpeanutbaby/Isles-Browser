<a id="top"></a>

<div align="center">

# Isles Browser 自动化开发手册

**本地 CDP · 原生 CLI · 认证 HTTP API · stdio MCP · Node.js 运行器**

<p>
  <img src="https://img.shields.io/badge/Bind-127.0.0.1%20Loopback-18181B?style=flat-square" alt="Loopback Only" />
  <img src="https://img.shields.io/badge/OpenAPI-3.1%20%2B%20TS%2FPy%20SDK-2563EB?style=flat-square" alt="OpenAPI 3.1 + TS/Py SDK" />
  <img src="https://img.shields.io/badge/Node.js-%E2%89%A5%2022-339933?style=flat-square&logo=nodedotjs&logoColor=white" alt="Node.js 22+" />
</p>

**简体中文** · [English](AUTOMATION.en.md) · [← 返回项目主页](../README.md)

</div>

---

Isles Browser 提供完整、**默认关闭（Opt-In）**、严格限定于本机回环地址（`127.0.0.1`）的浏览器自动化体系。在开启自动化控制时，依然完整保留：

<table>
  <tr>
    <td width="50%" valign="top">
      <b>🛡️ 反检测与指纹一致性</b><br />
      内核补丁 <code>fury/0300</code> 在 CDP 驱动下仍保持 <code>navigator.webdriver === false</code>，完整保留 Schema v1 只读共享内存指纹注入。
    </td>
    <td width="50%" valign="top">
      <b>🌐 防 DNS 泄露本地中继</b><br />
      绑定上游代理的环境仍强制经 <code>127.0.0.1</code> 随机端口 SOCKS5 中继与 <code>--host-resolver-rules</code> 转发，杜绝本机 DNS 泄露。
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <b>🍪 独立持久化登录态</b><br />
      独立 <code>user-data</code> 与 DPAPI 32B <code>os_crypt</code> 密钥；停机优先经浏览器级 CDP <code>Browser.close</code> 刷盘退出，跨重启无损保留登录态。
    </td>
    <td width="50%" valign="top">
      <b>🔒 跨进程环境租约锁</b><br />
      <code>&lt;dataDir&gt;\locks\&lt;profile-guid&gt;.lock</code> 协调桌面端、CLI、HTTP API 与 MCP 并发访问，防止双开损坏或误删活跃环境。
    </td>
  </tr>
</table>

## 目录

1. [前置准备与二进制路径](#1-前置准备与二进制路径)
2. [架构与运行模式选择](#2-架构与运行模式选择)
3. [受控本地 CDP 远程调试](#3-受控本地-cdp-远程调试)
4. [本地认证 HTTP API 完整参考](#4-本地认证-http-api-完整参考)
5. [原生命令行 `isles` 完整参考](#5-原生命令行-isles-完整参考)
6. [Cookie 导入导出与登录态迁移](#6-cookie-导入导出与登录态迁移)
7. [JS 自动化脚本与并发批量运行器（`isles run` / `isles batch run`）](#7-js-自动化脚本与并发批量运行器isles-run--isles-batch-run)
8. [原生 MCP Server（`isles mcp`）接入指南与工具参考](#8-原生-mcp-serverisles-mcp接入指南与工具参考)
9. [安全边界、已知限制与常见问题](#9-安全边界已知限制与常见问题)

---

## 1. 前置准备与二进制路径

- **操作系统**：Windows 10 / 11 x64（完整桌面端 + 预编 Chromium 159 内核）；`IslesBrowser.Core`、`IslesBrowser.Infrastructure`、`IslesBrowser.Cli`（含 HTTP API / MCP / POSIX `--fury-fp-fd` 管道与 AES-256-GCM 密钥存储）同时支持 Linux / macOS 构建与运行
- **OpenAPI 3.1 与零依赖 SDK**：完整机器可读契约位于 [docs/openapi.yaml](openapi.yaml)，配套零依赖 TypeScript/ESM 客户端 [sdk/typescript/isles-client.mjs](../sdk/typescript/isles-client.mjs)（含 `.d.ts`）与 Python 3.10+ 标准库客户端 [sdk/python/isles_browser/client.py](../sdk/python/isles_browser/client.py)
- **已就绪的 Isles Chromium 内核**：在桌面端「设置」指定、放入 `kernel/current/` 或通过 `ISLES_KERNEL_PATH` 指定
- **Node.js ≥ 22**（仅在使用 `isles run` / `automation/isles-runtime.mjs` 零依赖内置 WebSocket 驱动时需要；若脚本所在项目已安装 `playwright` / `playwright-core`，运行器会改用 Playwright 驱动）

### 构建或发布 `isles.exe`

构建解决方案后，CLI 可执行文件默认输出至 `src\IslesBrowser.Cli\bin\Release\net10.0\isles.exe`（**不会自动加入系统 `PATH`**）。你可以任选以下方式调用：

```powershell
# 方式 A：通过 dotnet run 直接运行（仓库根目录）
dotnet run --project src/IslesBrowser.Cli --configuration Release -- diagnose --json

# 方式 B：将构建输出目录临时加入当前终端 PATH，然后直接使用简写 isles
$env:PATH = "$PWD\src\IslesBrowser.Cli\bin\Release\net10.0;$env:PATH"
isles --help

# 方式 C：发布独立 win-x64 NativeAOT 版本（产出原生 isles.exe、e_sqlite3.dll 与 automation/ 脚本）
dotnet publish src/IslesBrowser.Cli/IslesBrowser.Cli.csproj -c Release -r win-x64 -p:NativeAot=true -p:NuGetLockFilePath="obj\aot.lock.json" -o artifacts/publish-cli-aot
```

> [!TIP]
> 本文后续示例为了简洁使用 `isles ...` 简写，请确保已按方式 B 加入 `PATH`，或替换为 `isles.exe` 的完整路径 / `dotnet run --project src/IslesBrowser.Cli --configuration Release -- ...`。

---

## 2. 架构与运行模式选择

```mermaid
flowchart LR
    subgraph Clients["自动化调用方"]
        CLI["isles CLI"]
        MCP["AI Agent / MCP<br/>(isles mcp)"]
        RUN["JS Runner / Playwright<br/>(isles run)"]
        HTTP["自定义 HTTP 客户端"]
    end

    subgraph Host["本地宿主 (Desktop --enable-api 或 isles serve)"]
        API["LocalAutomationApiServer<br/>127.0.0.1 · Bearer · Host/Origin 护栏"]
        MGR["ProfileSessionManager<br/>租约锁 · Win32 匿名管道 · SOCKS5 中继"]
    end

    subgraph Browser["隔离浏览器环境"]
        CDP["Isles Chromium 159<br/>127.0.0.1 受控 CDP · webdriver=false"]
    end

    CLI -->|"Bearer HTTP"| API
    HTTP -->|"Bearer HTTP"| API
    MCP -->|"自动发现或进程内托管"| API
    RUN -->|"自动发现或临时托管"| API
    RUN -.->|"connectOverCDP / WS"| CDP
    API --> MGR
    MGR -->|"Pipe IPC + Loopback Relay"| CDP
```

Isles Browser 支持两种宿主模式提供自动化控制，并允许 CLI / MCP / JS 脚本自动发现存活宿主：

| 使用场景 | 推荐宿主模式 | 说明 |
|---|---|---|
| 边用桌面界面观察、边跑脚本或 AI Agent | **桌面端开启本地自动化 API** | 在桌面端「设置 → 自动化与本地 CDP」中开启，或带 `--enable-api [--api-port <port>]` 启动 `IslesBrowser.Desktop.exe` |
| 无界面服务器 / 纯命令行脚本批处理 | **无头守护进程 `isles serve`** | 在独立终端前台常驻运行，按 `Ctrl+C` 优雅停止服务及全部受管浏览器 |
| 单次脚本执行、跑完即关 | **直跑 `isles run`（无需预先 `serve`）** | 有存活宿主时直接复用；否则自动启动临时内存 API 与浏览器，脚本结束自动停机回收 |
| 直接接入 AI Agent（Claude / Cursor / VS Code / Antigravity / Codex） | **原生 `isles mcp`** | 优先复用存活宿主；没有宿主时在 MCP 进程内托管会话，连接关闭时自动清理全部浏览器（传 `--require-host` 可禁止自行托管） |

同一数据目录同一时刻只能由一个进程管理。`isles run`、`isles batch run`、`isles mcp` 与 `isles launch --wait` 只有在没有其他 Isles Browser 进程占用该目录时才能自行托管会话；如果桌面端开着但未开启本地 API，它们会报错退出，此时请开启 API 或关闭桌面端。

### 进程发现与协调文件

当桌面端或 `isles serve` 开启本地 HTTP API 时，会在数据目录（默认 `%LOCALAPPDATA%\IslesBrowser\`，可用 `--data-dir` 覆盖）下使用以下运行期文件：

- `<dataDir>\locks\workspace-host.lock`：独占宿主锁，由当前管理该数据目录的唯一进程持有（桌面端、`isles serve` 或自行托管的命令）。
- `<dataDir>\automation-api.json`：**敏感运行期发现文件**，包含监听端口、随机 Bearer 令牌，以及管理员操作所需的管理员令牌。能读到它的人就能控制全部环境，切勿外传（正常停机时仅对仍属本进程的文件尽力删除；若进程被异常强杀或文件被外部占用可能残留）：

```json
{
  "processId": 18420,
  "port": 51923,
  "baseUrl": "http://127.0.0.1:51923",
  "token": "<随机 Bearer 令牌>",
  "adminToken": "<随机管理员令牌>",
  "mode": "daemon",
  "startedAtUtc": "2026-12-23T16:00:00Z"
}
```

---

## 3. 受控本地 CDP 远程调试

### 开启方式

1. **桌面端**：进入「设置 → 自动化与本地 CDP」勾选开启本地 CDP（可选固定端口，留空或 `0` 为随机空闲端口），随后启动任意环境，环境行将显示 `CDP :<port>` 标签。
2. **CLI / HTTP API / MCP**：调用 `isles launch <profile> --cdp`、`POST /api/v1/profiles/{id}/launch`（默认 `enableCdp: true`）或 `isles_launch_profile` 时自动开启。

### 端点发现原理（无竞态）

- 启动内核前，Isles Browser 会先清理该环境 `user-data\DevToolsActivePort` 旧文件，并注入 `--remote-debugging-address=127.0.0.1 --remote-debugging-port=<0|指定端口>`。
- 内核启动后，[CdpEndpointResolver.cs](../src/IslesBrowser.Infrastructure/Kernel/CdpEndpointResolver.cs) 轮询读取新生成的 `DevToolsActivePort` 并校验 `http://127.0.0.1:<port>/json/version`，将核验后的 `cdpPort`、`cdpHttpUrl` 与 `cdpWebSocketUrl` 写入会话快照（`ProfileSessionInfo`）。
- 仅允许回环地址（`127.0.0.1`），绝不对外网卡暴露调试端口。

### 使用 Playwright 直接接管已启动的 Isles 环境

```javascript
import { chromium } from 'playwright';

// 端口来自桌面端 CDP :<port> 标签、isles launch --json 或 GET /api/v1/sessions
const browser = await chromium.connectOverCDP('http://127.0.0.1:51234');
const context = browser.contexts()[0] ?? await browser.newContext();
const page = context.pages()[0] ?? await context.newPage();

await page.goto('https://example.com');
const webdriver = await page.evaluate(() => navigator.webdriver); // false（由 fury/0300 保护）
console.log({ title: await page.title(), webdriver });

// 仅断开 CDP 连接，不关闭 Isles 浏览器进程
await browser.close();
```

---

## 4. 本地认证 HTTP API 完整参考

### 安全协议与连接限制

由 [LocalAutomationApiServer.cs](../src/IslesBrowser.Infrastructure/Automation/LocalAutomationApiServer.cs) 零依赖实现：

> [!IMPORTANT]
> - **监听地址**：严格仅绑定 `127.0.0.1`（`IPAddress.Loopback`）。
> - **DNS Rebinding 防御**：校验 `Host` 头必须匹配 `127.0.0.1:<port>` 或 `localhost:<port>`，否则直接返回 `403 Forbidden`。
> - **浏览器跨源拦截**：拒绝**任何**携带 `Origin` 请求头的请求（返回 `403 Forbidden`），防止任意网页脚本调用本机 API。
> - **强制 Bearer 鉴权**：所有 `/api/v1/*` 端点均须携带 `Authorization: Bearer <token>`（服务端使用恒定时间比对，缺失或错误返回 `401 Unauthorized`）。
> - **能力令牌**：控制浏览器会话还需要短期能力令牌，权限最高的操作还需要管理员令牌（见[授权要求](#授权要求)）。

- **正文与超时限制**：
  - 不支持 `Transfer-Encoding: chunked`（需带 `Content-Length`，否则返回 `411 Length Required`；支持 `Expect: 100-continue`）。
  - 请求头上限 `8 KB`；请求体上限默认 `256 KB`、`/api/v1/proxies/import` 为 `512 KB`、`/api/v1/sessions/{id}/cookies` 为 `4 MB`（超限返回 `413 Content Too Large`）。
  - 最大并发连接 `32`（超出返回 `503`）；单次服务端请求处理超时 `25 秒`（超时返回 `504 Gateway Timeout`）。`/wait` 会加上请求的 `timeoutMs`，`/proxies/check-all` 随代理数量增加，Agent 任务使用自己的时限。

### 授权要求

| 调用 | 所需请求头 |
|---|---|
| 所有端点 | `Authorization: Bearer <token>` |
| `/api/v1/sessions/{id}/*`，以及 `/api/v1/sync/start`、`/api/v1/sync/action` | Bearer，加 `X-Isles-Capability` 与 `X-Isles-Connection-Nonce` |
| 仅限管理员：`/cookies`、`/eval`、`/cdp`，以及 `Evaluate` 同步动作 | 同上，且能力令牌须为 `tier3`，签发时必须携带 `X-Isles-Admin-Token` |
| `/api/v1/agent/*` | Bearer，加 `X-Isles-Admin-Token` |

能力令牌由 `POST /api/v1/capabilities/issue` 签发，请求体为 `{ "profileId", "audience": "api", "maxTier": "tier1", "interactiveAuthorized": false, "ttlSeconds": 60 }`。连接随机数（nonce）由调用方自行生成，至少 8 个字符，签发时和之后每次使用该令牌时都要携带同一个值。管理员操作使用 `"maxTier": "tier3"` 与 `"interactiveAuthorized": true`。一个能力令牌只对一个环境的一次浏览器会话有效，有效期 5 至 300 秒。CLI 与两个官方 SDK 会自动完成这些步骤。

> **不兼容变更**：旧版本只凭 Bearer 令牌即可调用 `/api/v1/sessions/{id}/*` 与上述两个同步端点，现在缺少能力令牌会返回 `403 Forbidden`。自行编写的脚本需先签发能力令牌，并在每次请求中携带上表所列请求头。

### HTTP 端点速查表

请求与响应结构见 [openapi.yaml](openapi.yaml)。

| 方法 | 路径 | 用途 | 请求体 | 成功状态码 |
|---|---|---|---|---|
| `GET` | `/api/v1/health` | 检查服务、内核与活动会话健康状态 | 无 | `200 OK` |
| `GET` | `/api/v1/profiles` | 列出全部环境及实时运行/CDP 状态 | 无 | `200 OK` |
| `POST` | `/api/v1/profiles` | 创建新隔离环境（可选 `fingerprintOverrides`、`startupUrls`、`bookmarks`、`extensionPaths`） | `CreateProfileRequest` | `201 Created` |
| `POST` | `/api/v1/profiles/bulk-proxy` | 单事务批量换绑多个环境的代理（或 `null` 切回直连） | `BulkAssignProxyRequest` | `200 OK` |
| `POST` | `/api/v1/profiles/bulk-group` | 单事务批量修改多个环境的分组名 | `BulkAssignGroupRequest` | `200 OK` |
| `POST` | `/api/v1/profiles/bulk-extensions` | 单事务批量更新多个环境的隔离本地扩展目录白名单（或 `null` 清空） | `BulkAssignExtensionsRequest` | `200 OK` |
| `GET` | `/api/v1/profiles/{id}` | 读取单个环境详情及其运行会话状态 | 无 | `200 OK` |
| `PUT` | `/api/v1/profiles/{id}` | **全量替换**指定环境字段与可选 `fingerprintOverrides`/`startupUrls`/`bookmarks`/`extensionPaths`（省略字段将清空为 `null`；支持可选 `expectedUpdatedAt` 乐观并发令牌，不匹配返回 `409`；经 75 规则镜像预检） | `CreateProfileRequest` | `200 OK` |
| `DELETE` | `/api/v1/profiles/{id}` | 删除已停止环境并清理本地资料目录 | 无 | `200 OK` |
| `POST` | `/api/v1/profiles/{id}/clone` | 克隆指定环境（新 GUID、自动重摇显式微扰种子，保留启动页与书签） | `CloneProfileRequest`（可空） | `201 Created` |
| `POST` | `/api/v1/profiles/{id}/launch` | 启动（或复用）隔离环境并可选开启 CDP 与额外启动页 | `LaunchProfileRequest`（可空） | `200 OK` |
| `POST` | `/api/v1/profiles/{id}/stop` | 优雅关闭指定环境（支持按 `expectedSessionId` 条件停机） | `StopProfileRequest`（可空） | `200 OK` |
| `GET` | `/api/v1/proxies` | 列出全部代理配置与最近健康快照（脱敏，不含密码） | 无 | `200 OK` |
| `POST` | `/api/v1/proxies/import` | 批量文本导入代理并加密入库 | `{ "lines": "..." }` | `200 OK` |
| `POST` | `/api/v1/proxies/check-all` | 并发批量检测代理连通性、延迟与出口地理位置并持久化快照 | `BatchCheckProxiesRequest`（可空） | `200 OK` |
| `POST` | `/api/v1/proxies/{id}/check` | 检测单条代理连通性与出口延迟（离线回退纯 TCP 探测） | `CheckProxyRequest`（可空） | `200 OK` |
| `GET` | `/api/v1/templates` | 列出全部可复用环境与指纹预设模板 | 无 | `200 OK` |
| `POST` | `/api/v1/templates` | 创建环境与指纹预设模板 | `UpsertTemplateRequest` | `201 Created` |
| `PUT` | `/api/v1/templates/{id}` | 更新指定预设模板 | `UpsertTemplateRequest` | `200 OK` |
| `DELETE` | `/api/v1/templates/{id}` | 删除指定预设模板 | 无 | `200 OK` |
| `GET` | `/api/v1/hardware-corpus` | 获取全部 18 款桌面 GPU 预设与 14 套市场加权真实硬件档案 | 无 | `200 OK` |
| `GET` | `/api/v1/sessions` | 列出全部当前活动会话与 CDP 端点 | 无 | `200 OK` |
| `POST` | `/api/v1/sessions/stop-all` | 优雅关闭全部活动浏览器环境与中继 | 无 | `200 OK` |
| `POST` | `/api/v1/sessions/arrange` | 一键排布运行中浏览器窗口（`grid`/`horizontal`/`vertical`/`cascade`） | `ArrangeWindowsRequest`（可空） | `200 OK` |
| `GET` | `/api/v1/sessions/{id}/targets` | 列出指定运行中环境的 CDP 页面/Worker 目标 | 无 | `200 OK` |
| `GET` | `/api/v1/sessions/{id}/cookies` | 导出指定运行中环境的全部 Cookie（标准化 JSON 信封） | 无 | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/cookies` | 向运行中环境导入 Cookie（JSON 数组 / Playwright `storageState` / Netscape `cookies.txt`） | 原始文本（最大 4 MB） | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/navigate` | 控制标签页导航至 `http(s)://` 或 `about:blank` | `NavigateRequest` | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/observe` | 结构化抓取页面 URL、标题、可见交互元素及可选截图 | `ObserveRequest`（可空） | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/eval` | 在页面上下文执行 JS 表达式并按值返回 JSON | `EvalRequest` | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/screenshot` | 捕获标签页 PNG 截图（返回 Base64） | `ScreenshotRequest`（可空） | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/click` | 按 CSS 选择器经 CDP 派发真实鼠标点击事件 | `ClickRequest` | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/type` | 聚焦可选选择器并经 CDP 输入文本（支持先清空与回车） | `TypeTextRequest` | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/wait` | 轮询等待 CSS 选择器出现（支持可见性与超时设置） | `WaitForSelectorRequest` | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/scroll` | 经 CDP 派发滚轮滚动事件 | `ScrollRequest`（可空） | `200 OK` |
| `POST` | `/api/v1/sessions/{id}/cdp` | 透传任意原始 CDP JSON-RPC 方法（支持浏览器级或页面级） | `CdpCommandRequest` | `200 OK` |
| `POST` | `/api/v1/capabilities/issue` | 为单个环境签发短期能力令牌（见[授权要求](#授权要求)） | `IssueCapabilityRequest` | `200 OK` |
| `POST` | `/api/v1/agent/run` | 在单个环境中运行 AI Agent，结束后返回运行结果 | `profileId`、`providerId`、`goal`；可选 `allowedDomains` 或 `allowAnyPublic`、`maxSteps`、`autoLaunchIfStopped`、`headless`、`enableSidePanel` | `200 OK` |
| `POST` | `/api/v1/agent/batch` | 在多个环境中运行 AI Agent，结束后返回汇总报告 | `profileIds`、`providerId`、`goal`；可选项相同，另有 `maxConcurrency`，没有 `enableSidePanel` | `200 OK` |
| `GET` | `/api/v1/sync` | 查询多窗口受控 CDP 同步器实时状态 | 无 | `200 OK` |
| `POST` | `/api/v1/sync/start` | 启动主控→从属多窗口受控 CDP 同步（带 CSPRNG 拟人抖动；需能力令牌，见下） | `StartWindowSyncRequest` | `200 OK` |
| `POST` | `/api/v1/sync/stop` | 停止多窗口受控 CDP 同步器 | 无 | `200 OK` |
| `POST` | `/api/v1/sync/action` | 向当前同步窗口组显式广播单条导航/点击/输入/滚动/求值动作（需能力令牌，见下） | `BroadcastWindowSyncRequest` | `200 OK` |

`/api/v1/sync/start` 与 `/api/v1/sync/action` 的能力令牌须为**主控环境**签发。每个窗口各自核验动作租约、Agent 网络闸门与出网策略：显式广播时主控被拒返回 `403` / `409` 且不再执行从属窗口，从属被拒记入 `failedFollowers`；经 API 启动的实时镜像同样逐窗口核验，被拒的从属窗口跳过该动作，API 服务停止时镜像随之结束。

某个窗口卡住（脚本长时间运行、弹窗未关闭）不会影响其他窗口：显式广播中单个窗口最多执行 15 秒，超时的从属窗口记入 `failedFollowers`；实时镜像中从属窗口的点击、输入、滚动超过 5 秒或页面跳转超过 10 秒未响应时，暂停向它同步，恢复响应后自动继续。暂停期间的点击和输入不会补发，错过页面跳转的会先跳到主控当前地址。`GET /api/v1/sync` 的 `unresponsiveProfileIds` 列出当前无响应的窗口。

### 常见错误状态码

| 状态码 | 触发场景 |
|---|---|
| `400 Bad Request` | 无效 JSON、缺少必填字段、非法 GUID、非法 `fingerprintOverrides`、不存在的 `proxyId` 或 Cookie 解析全失败 |
| `401 Unauthorized` | 缺失或无效的 `Authorization: Bearer <token>` |
| `403 Forbidden` | 非回环 `Host` 头、请求携带了 `Origin` 头，或缺少有效的能力令牌 / 管理员令牌、被安全策略拒绝 |
| `404 Not Found` | 未知路由、环境不存在或会话未运行 |
| `409 Conflict` | 删除运行中/被他进程锁定的环境、`PUT /api/v1/profiles/{id}` 携带的 `expectedUpdatedAt` 乐观并发冲突、会话未开启 CDP、启动冲突，或该环境正被其他操作（如 Agent 任务）占用 |
| `411 Length Required` | 使用了分块传输 `Transfer-Encoding: chunked` |
| `413 Content Too Large` | 请求体超出对应端点允许上限 |
| `422 Unprocessable Entity` | 内核拒绝指纹配置（退出码 `78`） |
| `502 Bad Gateway` | 本地 CDP HTTP / WebSocket 通信或 CDP 命令执行失败 |
| `503 Service Unavailable` | 未检测到可用内核、当前宿主不提供 Agent 侧边栏，或服务端并发连接达到上限（32） |
| `504 Gateway Timeout` | 服务端等待本地操作或 CDP 响应超时（默认 25 秒；等待元素和批量检测代理会按请求延长） |

### 请求与响应 JSON 示例（PowerShell）

```powershell
# 1. 读取本机自动发现文件（需先在另一终端运行 `isles serve` 或在桌面端开启本地 API）
$disc = Get-Content "$env:LOCALAPPDATA\IslesBrowser\automation-api.json" -Raw | ConvertFrom-Json
$headers = @{ Authorization = "Bearer $($disc.token)" }

# 2. 健康检查
Invoke-RestMethod -Uri "$($disc.baseUrl)/api/v1/health" -Headers $headers

# 3. 创建环境
$profile = Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/profiles" `
  -Headers $headers -ContentType 'application/json' `
  -Body (@{ name = 'API-Demo-01'; groupName = 'Auto'; notes = 'Created via API' } | ConvertTo-Json)

# 4. 带 CDP 启动环境（enableCdp 默认为 true；cdpPort=0 为随机空闲端口）
$session = Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/profiles/$($profile.id)/launch" `
  -Headers $headers -ContentType 'application/json' `
  -Body (@{ initialUrl = 'https://example.com'; enableCdp = $true; cdpPort = 0; headless = $false } | ConvertTo-Json)
$session | Format-List profileId, sessionId, processId, cdpHttpUrl, cdpWebSocketUrl, reusedExisting

# 5. 会话操作需要能力令牌；-Admin 申请管理员级别
$nonce = [guid]::NewGuid().ToString('N')
function Get-SessionHeaders([string]$ProfileId, [switch]$Admin) {
  $issue = $headers + @{ 'X-Isles-Connection-Nonce' = $nonce }
  if ($Admin) { $issue['X-Isles-Admin-Token'] = $disc.adminToken }
  $tier = if ($Admin) { 'tier3' } else { 'tier1' }
  $cap = Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/capabilities/issue" `
    -Headers $issue -ContentType 'application/json' `
    -Body (@{ profileId = $ProfileId; audience = 'api'; maxTier = $tier; interactiveAuthorized = [bool]$Admin } | ConvertTo-Json)
  return $headers + @{ 'X-Isles-Capability' = $cap.token; 'X-Isles-Connection-Nonce' = $nonce }
}

# 6. 导航与结构化观测
Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/sessions/$($profile.id)/navigate" `
  -Headers (Get-SessionHeaders $profile.id) -ContentType 'application/json' `
  -Body (@{ url = 'https://example.com' } | ConvertTo-Json)

$obs = Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/sessions/$($profile.id)/observe" `
  -Headers (Get-SessionHeaders $profile.id) -ContentType 'application/json' `
  -Body (@{ includeScreenshot = $false } | ConvertTo-Json)

# 7. 透传任意原始 CDP 命令（仅限管理员；scope 可选 "browser" 或 "page"；指定 targetId 时直接路由至对应页面）
Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/sessions/$($profile.id)/cdp" `
  -Headers (Get-SessionHeaders $profile.id -Admin) -ContentType 'application/json' `
  -Body (@{ method = 'Browser.getVersion'; scope = 'browser' } | ConvertTo-Json)

# 8. 条件优雅停机（仅当 sessionId 仍匹配当前会话时停机，防误杀并发重建的会话）
Invoke-RestMethod -Method Post -Uri "$($disc.baseUrl)/api/v1/profiles/$($profile.id)/stop" `
  -Headers $headers -ContentType 'application/json' `
  -Body (@{ expectedSessionId = $session.sessionId } | ConvertTo-Json)
```

---

## 5. 原生命令行 `isles` 完整参考

### 全局选项与环境标识匹配规则

- **全局选项**（可置于任意位置）：
  - `--data-dir <path>`：覆盖默认数据目录 `%LOCALAPPDATA%\IslesBrowser`（便携/多实例隔离）
  - `--json`：输出机器可读 JSON（适合脚本解析与管道处理）
- **环境标识 `<id|name>` 解析规则**：支持精确 GUID、唯一名称（忽略大小写）或唯一 GUID 前缀（若重名或前缀歧义会明确报错，避免误操作）。
- **帮助与选项校验**：`isles <命令> --help` 只显示帮助，不执行命令；未知选项或漏写选项值会直接报错。
- **退出码**：`0` 成功，`1` 出错，`130` 被 `Ctrl+C`（Linux/macOS 上还包括 `SIGTERM`）中断。`serve`、`mcp` 以及浏览器已启动的 `launch --wait` 以这种方式停止时返回 `0`。

### 命令全表

| 命令 | 完整语法与选项 | 是否需要存活守护进程 |
|---|---|---|
| `diagnose` | `isles diagnose [--json]` | 否（同时探测守护进程存活状态；未检测到内核时退出码为 `1`） |
| `serve` | `isles serve [--port <p>] [--json]` | 本身即前台常驻守护进程（`Ctrl+C` 优雅关闭全部受管会话） |
| `mcp` | `isles mcp [--require-host] [--allow-admin-tools]` | 否（优先复用存活宿主，否则进程内托管；`--require-host` 时必须有存活宿主） |
| `profiles list` | `isles profiles list [--json]` | 否（有守护进程时附带实时会话与 CDP 信息） |
| `profiles create` | `isles profiles create <name> [--group <g>] [--proxy <guid>] [--notes <n>] [--extension <dir>]... [--json]` | 否 |
| `profiles clone` | `isles profiles clone <id\|name> [--name <newName>] [--no-proxy] [--json]` | 否（新 GUID 并重摇显式微扰种子） |
| `profiles delete` | `isles profiles delete <id\|name> [--json]` | 否（会检查跨进程租约锁，拦截活跃环境） |
| `proxies list` | `isles proxies list [--json]` | 否（输出脱敏，不含密码） |
| `proxies import` | `isles proxies import --in <proxies.txt> [--json]` | 否（批量加密入库） |
| `proxies check` | `isles proxies check [<id\|all>] [--lookup-url <url>] [--concurrency <n>] [--json]` | 否（支持并发检测并持久化健康快照） |
| `templates list` | `isles templates list [--json]` | 否 |
| `templates create` | `isles templates create <name> [--desc <d>] [--group <g>] [--from-profile <id\|name>] [--extension <dir>]... [--json]` | 否 |
| `templates delete` | `isles templates delete <id\|name> [--json]` | 否 |
| `launch` | `isles launch <id\|name> [--url <http(s)://...>] [--cdp\|--no-cdp] [--cdp-port <p>] [--headless] [--extension <dir>]... [--wait] [--json]` | 不带 `--wait` 时**需要**；带 `--wait` 时前台自行托管，且不能有其他宿主在运行 |
| `stop` | `isles stop <id\|name> \| --all [--json]` | **需要** |
| `sessions` | `isles sessions [--json]` | 否（无守护进程时返回空列表） |
| `sessions arrange` | `isles sessions arrange [--mode grid\|horizontal\|vertical\|cascade] [--cols <n>] [--json]` | **需要** |
| `sync status` | `isles sync status [--json]` | **需要** |
| `sync start` | `isles sync start <master> <follower1> [...] [--jitter-min <ms>] [--jitter-max <ms>] [--json]` | **需要** |
| `sync stop` | `isles sync stop [--json]` | **需要** |
| `targets` | `isles targets <id\|name> [--json]` | **需要** |
| `navigate` | `isles navigate <id\|name> <url> [--target <id>] [--json]` | **需要** |
| `observe` | `isles observe <id\|name> [--target <id>] [--screenshot <pngPath>] [--json]` | **需要** |
| `eval` | `isles eval <id\|name> <js-expression> [--target <id>] [--json]` | **需要** |
| `screenshot` | `isles screenshot <id\|name> --out <file.png> [--target <id>] [--full-page] [--json]` | **需要** |
| `cookies export` | `isles cookies export <id\|name> [--out <cookies.json>] [--json]` | **需要** |
| `cookies import` | `isles cookies import <id\|name> --in <cookies.json\|cookies.txt> [--json]` | **需要** |
| `run` | `isles run <script.mjs> --profile <id\|name> [--artifacts <dir>] [--url <url>] [--headless] [--keep-open] [--node <path>] [--json]` | 否（仅 `--keep-open` 要求已有守护进程） |
| `batch run` | `isles batch run <script.mjs> (--profiles <a,b> \| --group <g> \| --all) [--concurrency 3] [--url <url>] [--headless] [--artifacts <dir>] [--report-out <json>] [--markdown-out <md>] [--json]` | 否（无守护进程时共享临时内部 API，并发运行并输出 JSON/Markdown 汇总报告） |
| `agent providers` | `isles agent providers list \| delete <id> \| test <id> [--json]` | 否 |
| `agent providers add` | `isles agent providers add --name <n> --base-url <url> --model <m> [--api-key-stdin \| --api-key-env <VAR>] [--llm-proxy <url>] [--max-steps <n>] [--json]` | 否（密钥加密存储） |
| `agent skills` | `isles agent skills list \| add --name <n> --prompt <text> [--allow-domain <d>]... \| delete <id> [--json]` | 否 |
| `agent runs` | `isles agent runs [--json]` | 否 |
| `agent audit` | `isles agent audit [--limit <n>] [--json]` | 否（读取 `logs\agent-audit.jsonl` 中最新的记录） |
| `agent run` | `isles agent run --profile <id\|name> --provider <id\|name> [--model <m>] --goal <text> [--allow-domain <d>... \| --allow-any-public] [--max-steps <n>] [--auto-launch] [--headless] [--sidepanel] [--standalone] [--json]` | 不带 `--standalone` 时**需要** |
| `agent batch` | `isles agent batch --profiles <a,b> --provider <id\|name> [--model <m>] --goal <text> [--allow-domain <d>... \| --allow-any-public] [--concurrency 2] [--max-steps <n>] [--auto-launch] [--headless] [--export-format json\|csv\|md] [--json]` | **需要** |

### 运行 AI Agent

```powershell
Get-Content .\key.txt | isles agent providers add --name MyVendor --base-url https://api.example.com/v1 --model my-model --api-key-stdin
isles agent run --profile US-Research-01 --provider MyVendor --goal "查一下营业时间" --allow-domain example.com --auto-launch
```

- API 密钥请用 `--api-key-stdin` 或 `--api-key-env` 传入。`--api-key <key>` 仍可使用，但会给出警告，因为密钥会留在进程列表与终端历史中。
- 用 `--allow-domain` 列出 Agent 可访问的网站（可重复），或用 `--allow-any-public` 允许所有公网网站；两者都不给时，Agent 打不开任何网站。
- 供应商有多个模型时需加 `--model`，否则命令会列出候选并停止。
- 从 CLI 或 HTTP API 启动的任务运行期间无人审批：需要审批的操作会被拒绝（`approval_unavailable`），本应暂停的任务以失败结束，每个任务最多工作 10 分钟。需要亲自审批步骤时，请从桌面端或侧边栏启动任务。
- `--sidepanel` 需要桌面端。
- 启动结果中的 `StartupWarning` 不为空时，环境已启动，但时区、语言或 WebRTC 地址可能与真实出口不一致，常见原因是查不到出口地区。

### 典型双终端工作流示例

```powershell
# 终端 1：前台启动无头守护进程（直到按 Ctrl+C 停止）
isles serve

# 终端 2：创建、启动、控制并关闭环境
isles diagnose --json
isles profiles create US-Research-01 --group Research
isles launch US-Research-01 --cdp --url https://example.com --json
isles targets US-Research-01
isles observe US-Research-01 --screenshot .\shot.png --json
isles eval US-Research-01 "({ title: document.title, webdriver: navigator.webdriver })" --json
isles screenshot US-Research-01 --out .\full.png --full-page
isles stop US-Research-01
```

---

## 6. Cookie 导入导出与登录态迁移

### 持久化登录态机制

- 在任意 Isles 环境内完成一次登录后，该环境的 Cookie 与存储状态会使用独立的 32 字节 `os_crypt` 密钥加密持久化在 `profiles\<profile-guid>\user-data\` 中。
- 停机时 `ProfileSessionManager` 优先经浏览器级 CDP 发送 `Browser.close` 让 Chromium 完整刷盘退出，跨重启稳定复用登录态。
- 出于 Chromium App-Bound Encryption（`v20`）与防关联隔离边界，**不支持**直接热接管宿主机 Chrome/Edge 原始用户目录；跨工具迁移登录态请使用 Cookie 导入导出接口。

### 支持的 3 种 Cookie 导入格式

由 [BrowserCookieParser.cs](../src/IslesBrowser.Core/Automation/BrowserCookieParser.cs) 统一解析（错误报告全程脱敏，绝不回显 Cookie `value`）：

1. **Isles 导出的标准信封 JSON**（`{ "profileId": "...", "exportedAtUtc": "...", "cookies": [...] }`）
2. **Playwright `storageState` JSON**（含顶层 `cookies` 数组）或**纯 Cookie JSON 数组**（`[{ "name": "...", "value": "...", "domain": "...", "path": "/", ... }]`）
3. **Netscape `cookies.txt` 制表符格式**（支持 `#HttpOnly_` 前缀与 `#` 注释行）

```powershell
# 导出运行中环境的全部 Cookie
isles cookies export US-Research-01 --out .\us-cookies.json

# 导入到另一个运行中环境（支持 JSON 或 Netscape cookies.txt）
isles cookies import US-Backup-02 --in .\us-cookies.json
```

导出的文件包含有效登录态，请像密码一样保管；在 Linux 与 macOS 上仅本人可读。

---

## 7. JS 自动化脚本与并发批量运行器（`isles run` / `isles batch run`）

`isles run` 通过 [automation/runner.mjs](../automation/runner.mjs) 与 [automation/isles-runtime.mjs](../automation/isles-runtime.mjs) 驱动隔离环境：

- **双引擎自动切换**：若脚本所在目录或其上级目录已安装 `playwright` 或 `playwright-core`，自动通过 `chromium.connectOverCDP` 注入真实 Playwright `page`/`context`/`browser`（`driver: "playwright"`）；否则零 npm 依赖回退到 Node.js ≥ 22 内置 `WebSocket` 的轻量 CDP 驱动（`driver: "cdp-native"`）。
- **自动会话托管**：若已有存活守护进程，优先复用或拉起并按 `ownedSessionId` 安全收尾（传 `--keep-open` 可保留窗口不关闭）；若无守护进程，自动启动临时内部 API 与浏览器并在脚本结束后自动停机清理。

### 运行器注入的环境变量

| 环境变量 | 说明 |
|---|---|
| `ISLES_CDP_URL` | 本地回环 CDP HTTP 根地址（如 `http://127.0.0.1:51234`） |
| `ISLES_CDP_WS` | 本地回环浏览器级 CDP WebSocket 地址 |
| `ISLES_API_URL` | 本地回环自动化 HTTP API 根地址 |
| `ISLES_API_TOKEN` | 当前会话对应的 Bearer 鉴权令牌 |
| `ISLES_PROFILE_ID` / `ISLES_PROFILE_NAME` | 目标环境 GUID 与显示名称 |
| `ISLES_ARTIFACTS_DIR` | 本次运行的产物输出目录（`receipt.json` 及截图等均存放于此） |

管理员令牌不会传给脚本，因此在脚本内创建的 SDK 客户端无法执行仅限管理员的调用，请改用 `page.evaluate()`、`isles.cookies` 与 `isles.cdp()`。

### 编写自定义 `.mjs` 自动化脚本

脚本需导出默认异步函数 `export default async function ({ page, context, browser, isles, expect })`（或命名导出 `export async function run(...)`）：

```javascript
// my-task.mjs
export default async function ({ page, context, isles, expect }) {
  await page.goto('https://example.com', { timeout: 15000 });
  await page.waitForSelector('h1');

  const info = await page.evaluate(() => ({
    title: document.title,
    webdriver: navigator.webdriver,
    ua: navigator.userAgent,
  }));

  // 确认反检测生效
  expect(info.webdriver).toBe(false);
  expect(info.title).toContain('Example');

  // 保存截图并自动记录到 receipt.json 的 artifacts 列表（拒绝越界目录遍历）
  const shot = isles.artifactPath('landing.png');
  await page.screenshot({ path: shot, fullPage: true });

  // 结构化观测与 Cookie 读取
  const obs = await isles.observe({ screenshot: false });
  const cookies = await isles.cookies.export();

  return {
    driver: isles.session.driver,
    info,
    interactiveElements: obs.elements.length,
    cookieCount: cookies.length,
  };
}
```

#### 运行器内置对象 API 速查

- **`page`**（零依赖 `NativeCdpPage` 兼容常用 Playwright 方法；安装 Playwright 时直接为原生 `Page`）：
  - `goto(url, { timeout })`、`evaluate(fnOrExpr, ...args)`、`url()`、`title()`、`content()`、`waitForSelector(selector, { timeout })`、`click(selector)`、`fill(selector, value)`、`screenshot({ path, fullPage })`、`send(cdpMethod, params, timeoutMs)`、`close()`
- **`context`**：`pages()`、`newPage()`、`cookies()`、`addCookies(cookies)`
- **`isles`**：
  - `isles.session`：`{ profileId, cdpHttpUrl, cdpWsUrl, driver, artifactsDir }`
  - `isles.artifactPath(relativeName)`：解析并校验路径位于 `artifactsDir` 内，自动登记至 `receipt.json`
  - `isles.observe({ targetId, screenshot })`：调用本地 API 或页面脚本返回结构化观测结果
  - `isles.cookies.export()` / `isles.cookies.import(cookieArray)`：经浏览器级 CDP 读写 Cookie
  - `isles.cdp(method, params)`：向浏览器级 CDP WebSocket 发送任意原始命令
- **`expect(actual)`**：支持 `toBe`、`toEqual`、`toContain`、`toMatch`、`toBeTruthy`、`toBeFalsy`、`toHaveLength` 以及 `.not.*` 反向断言。

### 结构化运行回执（`receipt.json`）

每次 `isles run` 结束都会在 `--artifacts <dir>`（默认 `<dataDir>\artifacts\<timestamp>-<id>\`）写入 `receipt.json` 并输出至标准输出（`result` 中的 `BigInt` 会转成字符串，循环引用会被截断）：

```json
{
  "ok": true,
  "script": "D:\\code\\Isles Browser\\automation\\examples\\check-fingerprint.mjs",
  "profileId": "11111111-2222-4333-8444-555555555555",
  "driver": "cdp-native",
  "startedAt": "2026-12-23T16:10:00.000Z",
  "finishedAt": "2026-12-23T16:10:02.410Z",
  "durationMs": 2410,
  "result": { "driver": "cdp-native", "pageUrl": "about:blank" },
  "artifacts": ["D:\\...\\fingerprint-probe.png"],
  "error": null
}
```

### 并发批量运行与结构化汇总报告（`isles batch run`）

当需要对一组环境并发执行同一 `.mjs` 脚本并产出可审计报告时，使用 `isles batch run`：

```powershell
# 按分组并发 3 个环境运行，同时输出 JSON 与 Markdown 汇总报告
isles batch run .\automation\examples\check-fingerprint.mjs `
  --group Research --concurrency 3 --headless `
  --report-out .\artifacts\batch-report.json `
  --markdown-out .\artifacts\batch-report.md
```

- 目标选择三选一：`--profiles <a,b>`、`--group <g>` 或 `--all`；并发度 `--concurrency` 默认 `3`（范围 `1..16`）。
- 每个环境写入独立子产物目录 `<artifactsDir>/<profile-guid>/`（含 `stdout.log`、`stderr.log` 与 `receipt.json`）；报告会列出每个失败环境中脚本自身的错误。
- **取消安全清理**：若中途按 `Ctrl+C` 或外部取消 CLI，运行器会立即强杀整个 Node.js 子进程树（回收持有 `ISLES_API_TOKEN` 与 CDP 端点的子进程）并安全关闭本次拉起的浏览器会话。

---

## 8. 原生 MCP Server（`isles mcp`）接入指南与工具参考

[McpServer.cs](../src/IslesBrowser.Cli/McpServer.cs) 实现了零外部依赖的原生 stdio MCP Server（JSON-RPC 2.0，协议版本 `2024-11-05`，支持 `initialize`、`ping`、`tools/list`、`tools/call` 与 `notifications/cancelled` 通知）。工具调用依次执行；`ping` 与取消请求会立即处理，即使有耗时调用正在进行。

### 客户端配置示例（Claude Desktop / Cursor / VS Code / Antigravity / Codex）

> [!TIP]
> `command` 请填写本机构建或发布后的 `isles.exe` 绝对路径（或确保 `isles.exe` 已加入系统 `PATH`）；如需隔离数据目录，可在 `args` 中附加 `"--data-dir", "D:\\IslesPortable"`。

```json
{
  "mcpServers": {
    "isles-browser": {
      "command": "D:\\path\\to\\isles.exe",
      "args": ["mcp"]
    }
  }
}
```

### 安全模式与管理员工具

服务默认以安全模式运行，因为 Agent 可能照着网页里的文字行事。此时下表标有**仅限管理员**的工具既不会列出也不会执行，`isles_update_profile` 不接受 `proxyId` 与 `extensionPaths`，`isles_screenshot` 不接受 `outputPath`。如需使用，请以 `"args": ["mcp", "--allow-admin-tools"]` 启动。创建、修改、删除、启动与停止环境都会记入 `logs\agent-audit.jsonl`。

### MCP 工具完整清单

| 工具名 | 作用 | 参数（`*` 表示必填） |
|---|---|---|
| `isles_diagnose` | 检查本地内核、SQLite 工作区与自动化守护进程状态 | 无 |
| `isles_list_profiles` | 列出全部隔离环境及其运行态与 CDP 端点 | 无 |
| `isles_create_profile` | 创建新的隔离浏览器环境 | `name*` (string), `groupName` (string), `proxyId` (string GUID), `notes` (string) |
| `isles_update_profile` | 按字段增量更新既有环境的名称、分组、代理、备注、启动页、独立扩展目录或细粒度指纹覆写（省略字段保持原值，内置乐观并发守卫） | `profile*` (string), `name` (string), `groupName` (string / null), `proxyId` (string / null, **仅限管理员**), `notes` (string / null), `startupUrls` (string / string[] / null), `extensionPaths` (string / string[] / null, **仅限管理员**), `fingerprintOverrides` (object / JSON string / null) |
| `isles_delete_profile` | **仅限管理员。** 删除已停止环境并清理本地隔离资料目录 | `profile*` (string: GUID / 唯一前缀 / 名称) |
| `isles_launch_profile` | 带本地回环 CDP 启动隔离防检测环境 | `profile*` (string), `initialUrl` (string), `cdpPort` (integer, `0`=自动), `headless` (boolean) |
| `isles_stop_profile` | 优雅关闭运行中环境并释放代理中继 | `profile*` (string) |
| `isles_list_sessions` | 列出当前全部运行中会话及其回环 CDP 端点 | 无 |
| `isles_list_targets` | 列出运行中环境打开的 CDP 页面/标签目标 | `profile*` (string) |
| `isles_navigate` | 导航标签页至 `http://`、`https://` 或 `about:blank` | `profile*` (string), `url*` (string), `targetId` (string) |
| `isles_observe` | 抓取页面结构化观测（URL、标题、可见交互元素及可选截图） | `profile*` (string), `targetId` (string), `includeScreenshot` (boolean) |
| `isles_evaluate` | **仅限管理员。** 在标签页执行 JavaScript 表达式并返回 JSON 值 | `profile*` (string), `expression*` (string), `targetId` (string), `awaitPromise` (boolean, 默认 `true`) |
| `isles_screenshot` | 捕获标签页 PNG 截图（返回 Base64 或直接写入 `outputPath`） | `profile*` (string), `targetId` (string), `fullPage` (boolean), `outputPath` (string, **仅限管理员**) |
| `isles_export_cookies` | **仅限管理员。** 从运行中环境导出全部 Cookie 为标准 JSON | `profile*` (string) |
| `isles_import_cookies` | **仅限管理员。** 向运行中环境导入 Cookie（JSON 数组 / Playwright `storageState` / Netscape `cookies.txt`） | `profile*` (string), `cookies*` (string) |
| `isles_click` | 按 CSS 选择器经 CDP 点击页面可见元素并返回点击坐标 | `profile*` (string), `selector*` (string), `targetId` (string) |
| `isles_type` | 聚焦可选选择器并经 CDP 输入文本（可选先清空与按回车） | `profile*` (string), `text*` (string), `selector` (string), `clearFirst` (boolean), `pressEnter` (boolean), `targetId` (string) |
| `isles_wait_for` | 轮询等待匹配 CSS 选择器的元素出现（支持可见性与超时设置） | `profile*` (string), `selector*` (string), `timeoutMs` (integer, `100`..`60000`, 默认 `10000`), `visible` (boolean, 默认 `true`), `targetId` (string) |
| `isles_scroll` | 经 CDP 在页面或目标元素处派发鼠标滚轮滚动事件 | `profile*` (string), `deltaX` (number, 默认 `0`), `deltaY` (number, 默认 `480`), `selector` (string), `targetId` (string) |
| `isles_arrange_windows` | 按指定模式一键排布全部运行中的受管浏览器窗口 | `mode` (`grid`/`horizontal`/`vertical`/`cascade`, 默认 `grid`), `columns` (integer, `1..8`) |

### 零依赖 TypeScript / Python SDK 快速示例

- **TypeScript / Node.js ≥ 22**（[sdk/typescript/isles-client.mjs](../sdk/typescript/isles-client.mjs) + [isles-client.d.ts](../sdk/typescript/isles-client.d.ts)）：

```javascript
import { IslesClient } from './sdk/typescript/isles-client.mjs';

const client = IslesClient.discover(); // 自动读取 automation-api.json
const { gpuPresets, archetypes } = await client.getHardwareCorpus();
const profile = await client.createProfile({ name: 'SDK-TS-01', startupUrls: ['https://example.com'] });
await client.arrangeWindows({ mode: 'grid', columns: 2 });
```

- **Python ≥ 3.10**（纯标准库，零第三方依赖，[sdk/python/isles_browser/client.py](../sdk/python/isles_browser/client.py)）：

```python
from isles_browser import IslesClient

client = IslesClient.discover()  # 自动发现并显式绕过系统代理
print(client.get_health())
print(client.check_all_proxies(max_concurrency=4))
```

两个 SDK 都会自动申请能力令牌。仅限管理员的调用（`evaluate`、`sendCdp` / `send_cdp`、Cookie 导入导出、`Evaluate` 同步动作）还需要管理员令牌，`discover()` 会从发现文件读取。没有该令牌的客户端（例如用 `isles run` 的环境变量创建的客户端）不会发出请求，直接以状态 `403` 报错。

> [!NOTE]
> **JSON 字段命名约定**：HTTP API 外层包装 DTO（如 `profile`、`running`、`session`、`gpuPresets`）采用 `camelCase`，而嵌入的核心领域记录（如 `BrowserProfile` 的 `Id`/`Name`、`ProfileTemplate`、`ProxyHealthCheckResult`、`WindowArrangeResult`）保持 `PascalCase`；完整精确字段定义以 [docs/openapi.yaml](openapi.yaml) 和 [sdk/typescript/isles-client.d.ts](../sdk/typescript/isles-client.d.ts) 为准。

---

## 9. 安全边界、已知限制与常见问题

<details open>
<summary><b>1. 为什么 <code>isles launch</code> 提示 “No running Isles automation daemon found”？</b></summary>

不带 `--wait` 的 `isles launch` 需要把浏览器窗口和本地 SOCKS5 中继托管给常驻宿主进程；请先在另一终端运行 `isles serve`（或在桌面端「设置」开启本地自动化 API），或改用 `isles launch <profile> --wait` 前台托管。
</details>

<details open>
<summary><b>2. 为什么开启自动化 API 时磁盘会出现 <code>automation-api.json</code>？</b></summary>

该文件用于让同机本用户的 CLI、MCP 与 JS 运行器自动发现随机回环端口、Bearer 令牌与管理员令牌，属于敏感运行期文件；正常停机时会对仍属本进程的文件尽力清理，若宿主被任务管理器强杀或文件被占用可能残留（下次启动时会通过 PID 存活校验自动忽略陈旧文件）。
</details>

<details open>
<summary><b>3. Chromium 159 内核渲染进程 CIG 与 <code>ffmpeg.dll</code> 补丁说明（<code>isles-0024</code>）</b></summary>

- 当内核采用 `is_component_build = false` + `is_component_ffmpeg = true`（`windows-x64-oss.gn` / `windows-x64-full.gn`）时，Windows 渲染进程 CIG 默认会以 `0x241` 拒绝加载未签名 `ffmpeg.dll`。仓库现已包含 [isles-0024-allow-component-ffmpeg-cig.patch](../kernel/patches/isles/isles-0024-allow-component-ffmpeg-cig.patch)，在 `ChromeContentBrowserClient::PreSpawnChild` 中按存在性为 `ffmpeg.dll` 调用 `AllowExtraDll`，从根源解决渲染器加载冲突而无需禁用沙箱（需使用包含第 57 个补丁重编后的内核）。
- 仓库坚持**不注入 `--no-sandbox`** 以保留 Chromium 完整沙箱安全边界；真实 Chromium 159 端到端测试与本地回环 RFC 6455 WebSocket 模拟 CDP 测试共同覆盖浏览器级与页面级全链路。
</details>

<details open>
<summary><b>4. 如何让 <code>isles run</code> 使用 Playwright 而不是内置零依赖驱动？</b></summary>

在脚本所在目录（或其上级目录）中安装 `playwright` 或 `playwright-core` 即可，`automation/isles-runtime.mjs` 会自动检测并无缝切换，脚本无需改动任何导入代码，可在 `receipt.json` 的 `driver` 字段确认当前为 `"playwright"` 还是 `"cdp-native"`。
</details>

<div align="center">

---

<sub>[← 返回项目主页](../README.md) · [English](AUTOMATION.en.md) · <a href="#top">↑ 返回顶部</a></sub>

</div>

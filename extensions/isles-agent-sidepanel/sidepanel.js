"use strict";

const NATIVE_HOST_NAME = "org.islesbrowser.agent.sidepanel";
const EMPTY_RUN_ID = "00000000-0000-0000-0000-000000000000";
const RETRY_DELAYS_MS = [1000, 2000, 5000, 10000, 30000];
const STABLE_CONNECTION_MS = 30000;
// A key or click already on its way when an approval pops up must not answer it.
const APPROVAL_SETTLE_MS = 500;

const TEXTS = {
  en: {
    approvalTitle: "Approval needed",
    approvalHint: "Esc rejects. Holding a key down never approves.",
    reject: "Reject (default)",
    approve: "Approve once",
    goalLabel: "Task goal",
    goalPlaceholder: "Describe what the agent should do in this browser...",
    run: "Run",
    pause: "Pause",
    resume: "Resume",
    cancel: "Cancel",
    timeline: "Timeline",
    profile: (id) => `Profile ${id}`,
    unbound: "Not connected to a profile",
    noConfig: "This browser was opened without the side panel. Reopen the profile with the side panel turned on.",
    connectionLost: "Connection lost. Reconnecting...",
    disconnected: (reason) => `Disconnected: ${reason}`,
    hostClosed: "The Isles Browser app closed the connection.",
    goalNotSent: "The goal was not sent. Click Run to try again.",
    clickToReconnect: "Click Run to reconnect.",
    goal: (goal) => `Goal: ${goal}`,
    busy: "Another task is already running, so the goal was not started.",
    requestFailed: "The request failed.",
    step: (index, tool, state) => `Step ${index}: ${tool}${state}`,
    action: "Action",
    detail: "Details",
    target: "Target",
    request: "Request",
    page: "Page",
    reason: "Reason",
    status: {
      Idle: "Idle",
      Connecting: "Connecting",
      Reconnecting: "Reconnecting",
      Disconnected: "Disconnected",
      Starting: "Starting",
      Queued: "Queued",
      Running: "Running",
      WaitingApproval: "Needs approval",
      Pausing: "Pausing",
      Paused: "Paused",
      Cancelling: "Cancelling",
      Cancelled: "Cancelled",
      Completed: "Completed",
      Failed: "Failed"
    },
    approvalState: { approved: " (approved)", rejected: " (rejected)", denied: " (not completed)" },
    tools: {
      observe_page: "Read the page",
      extract_text: "Read the page text",
      list_tabs: "List tabs",
      capture_screenshot: "Take a screenshot",
      navigate: "Open an address",
      click: "Click",
      double_click: "Double-click",
      hover: "Hover",
      type: "Type text",
      press_key: "Press a key",
      select_option: "Choose an option",
      submit_form: "Submit a form",
      scroll: "Scroll",
      go_back: "Go back",
      reload: "Reload",
      new_tab: "Open a tab",
      switch_tab: "Switch tab",
      close_tab: "Close a tab",
      wait_for: "Wait",
      handle_dialog: "Answer a dialog",
      finish: "Finish",
      model_reply: "Unusable model reply",
      network_fetch_recheck: "Send a request"
    }
  },
  zh: {
    approvalTitle: "需要你批准",
    approvalHint: "按 Esc 拒绝。长按按键不会批准。",
    reject: "拒绝（默认）",
    approve: "批准一次",
    goalLabel: "任务目标",
    goalPlaceholder: "描述 Agent 要在这个浏览器里做什么…",
    run: "运行",
    pause: "暂停",
    resume: "继续",
    cancel: "取消",
    timeline: "执行记录",
    profile: (id) => `环境 ${id}`,
    unbound: "未连接到环境",
    noConfig: "这个浏览器打开时没有启用侧边栏。请启用侧边栏后重新打开环境。",
    connectionLost: "连接已断开，正在重新连接…",
    disconnected: (reason) => `连接已断开：${reason}`,
    hostClosed: "Isles Browser 应用关闭了连接。",
    goalNotSent: "目标没有发送。点“运行”重试。",
    clickToReconnect: "点“运行”重新连接。",
    goal: (goal) => `目标：${goal}`,
    busy: "已有任务在运行，这个目标没有启动。",
    requestFailed: "请求失败。",
    step: (index, tool, state) => `第 ${index} 步：${tool}${state}`,
    action: "动作",
    detail: "具体操作",
    target: "目标",
    request: "实际请求",
    page: "所在页面",
    reason: "原因",
    status: {
      Idle: "空闲",
      Connecting: "正在连接",
      Reconnecting: "正在重连",
      Disconnected: "未连接",
      Starting: "正在启动",
      Queued: "排队中",
      Running: "运行中",
      WaitingApproval: "待审批",
      Pausing: "正在暂停",
      Paused: "已暂停",
      Cancelling: "正在取消",
      Cancelled: "已取消",
      Completed: "已完成",
      Failed: "失败"
    },
    approvalState: { approved: "（已批准）", rejected: "（已拒绝）", denied: "（未完成）" },
    tools: {
      observe_page: "读取页面",
      extract_text: "读取页面文字",
      list_tabs: "列出标签页",
      capture_screenshot: "截图",
      navigate: "打开网址",
      click: "点击",
      double_click: "双击",
      hover: "悬停",
      type: "输入文字",
      press_key: "按键",
      select_option: "选择选项",
      submit_form: "提交表单",
      scroll: "滚动",
      go_back: "后退",
      reload: "刷新",
      new_tab: "新建标签页",
      switch_tab: "切换标签页",
      close_tab: "关闭标签页",
      wait_for: "等待",
      handle_dialog: "回应弹窗",
      finish: "完成",
      model_reply: "模型回复无法使用",
      network_fetch_recheck: "发送请求"
    }
  }
};

const profileMetaEl = document.getElementById("profileMeta");
const statusBadgeEl = document.getElementById("statusBadge");
const approvalCardEl = document.getElementById("approvalCard");
const approvalDetailsEl = document.getElementById("approvalDetails");
const rejectBtn = document.getElementById("rejectBtn");
const approveBtn = document.getElementById("approveBtn");
const goalInput = document.getElementById("goalInput");
const runBtn = document.getElementById("runBtn");
const pauseBtn = document.getElementById("pauseBtn");
const resumeBtn = document.getElementById("resumeBtn");
const cancelBtn = document.getElementById("cancelBtn");
const timelineEl = document.getElementById("timeline");

let text = TEXTS.en;
let status = "Connecting";
let activeRunId = null;
let pendingApproval = null;
let approvalShownAt = 0;

let sessionConfig = null;
let nativePort = null;
let connecting = false;
let readyAt = 0;
let retryCount = 0;
let awaitingRunState = false;
// Set when the task reports something after its state was requested: the answer may then already be out of date.
let changedSinceRequest = false;
let refusalReason = "";
// A goal entered while disconnected. It has never been sent, so sending it after reconnecting cannot start it twice.
let queuedRun = null;

// With several windows open, the run must act on the tab being viewed in this panel's own window.
let panelWindowId;
chrome.windows.getCurrent().then((win) => {
  panelWindowId = win.id;
}).catch(() => {});

// The panel follows the language of the app, not of the profile, whose browser may pretend to be in another country.
function applyLanguage(language) {
  const chinese = String(language || "").toLowerCase().startsWith("zh");
  text = chinese ? TEXTS.zh : TEXTS.en;
  document.documentElement.lang = chinese ? "zh-CN" : "en";
  for (const el of document.querySelectorAll("[data-text]")) {
    el.textContent = text[el.dataset.text];
  }
  for (const el of document.querySelectorAll("[data-placeholder]")) {
    el.placeholder = text[el.dataset.placeholder];
  }
  setStatus(status);
}

function appendTimeline(line) {
  const item = document.createElement("div");
  item.className = "timeline-item";
  item.textContent = line;
  timelineEl.appendChild(item);
  while (timelineEl.children.length > 100) {
    timelineEl.removeChild(timelineEl.firstChild);
  }
}

function setStatus(newStatus) {
  status = newStatus || "Idle";
  statusBadgeEl.textContent = text.status[status] || status;
  const active = ["Running", "WaitingApproval", "Paused", "Pausing"].includes(status);
  runBtn.disabled = active || ["Connecting", "Reconnecting", "Starting", "Queued", "Cancelling"].includes(status);
  pauseBtn.disabled = status !== "Running";
  // Resuming before the pause has taken effect simply withdraws it.
  resumeBtn.disabled = status !== "Paused" && status !== "Pausing";
  cancelBtn.disabled = !active;
}

function toolLabel(toolName) {
  return text.tools[toolName] || toolName || "-";
}

function showApproval(approval) {
  const wasOpen = pendingApproval !== null;
  pendingApproval = approval;
  approvalDetailsEl.replaceChildren();
  if (!approval) {
    const hadFocus = approvalCardEl.contains(document.activeElement);
    approvalCardEl.classList.add("hidden");
    if (wasOpen && hadFocus) {
      goalInput.focus();
    }
    return;
  }

  // Each value gets a cell of its own, so text taken from the page cannot pose as another row.
  const request = [approval.httpMethod, approval.destinationUrl].filter(Boolean).join(" ");
  const rows = [
    [text.action, toolLabel(approval.toolName)],
    [text.detail, approval.actionDetail],
    [text.target, approval.targetDescription === request ? "" : approval.targetDescription],
    [text.request, request],
    [text.page, approval.initialUrl || approval.initialOrigin],
    [text.reason, approval.reason]
  ];
  for (const [label, value] of rows) {
    if (value) {
      const term = document.createElement("dt");
      term.textContent = label;
      const detail = document.createElement("dd");
      detail.textContent = String(value);
      approvalDetailsEl.append(term, detail);
    }
  }

  approvalShownAt = Date.now();
  approvalCardEl.classList.remove("hidden");
  // Default-reject safety: always move focus onto Reject whenever an approval opens or updates.
  rejectBtn.focus();
}

function answerApproval(approved) {
  if (pendingApproval === null || Date.now() - approvalShownAt < APPROVAL_SETTLE_MS) {
    return;
  }
  const { runId, approvalGeneration } = pendingApproval;
  showApproval(null);
  // Rejecting pauses the task.
  setStatus(approved ? "Running" : "Pausing");
  send({ type: "approval_decision", runId, approvalGeneration, approved });
}

async function loadSessionConfig() {
  if (sessionConfig === null) {
    try {
      const resp = await fetch(chrome.runtime.getURL("session-config.json"));
      const cfg = resp.ok ? await resp.json() : null;
      if (cfg && cfg.capabilityToken && cfg.pipeName && cfg.profileId && cfg.sessionId) {
        sessionConfig = cfg;
      }
    } catch {
      // Reported by connect() below.
    }
    applyLanguage(sessionConfig && sessionConfig.language ? sessionConfig.language : navigator.language);
  }
  return sessionConfig;
}

async function connect() {
  if (nativePort !== null || connecting) {
    return;
  }
  connecting = true;
  const cfg = await loadSessionConfig();
  connecting = false;
  profileMetaEl.textContent = cfg ? text.profile(String(cfg.profileId).slice(0, 8)) : text.unbound;
  if (cfg === null) {
    stopReconnecting(text.noConfig);
    return;
  }

  refusalReason = "";
  nativePort = chrome.runtime.connectNative(NATIVE_HOST_NAME);
  nativePort.onMessage.addListener(handleHostMessage);
  nativePort.onDisconnect.addListener(() => {
    const reason = chrome.runtime.lastError ? chrome.runtime.lastError.message : text.hostClosed;
    handleDisconnect(refusalReason || reason);
  });
  nativePort.postMessage({
    type: "hello",
    profileId: cfg.profileId,
    sessionId: cfg.sessionId,
    pipeName: cfg.pipeName,
    connectionNonce: cfg.connectionNonce,
    capabilityToken: cfg.capabilityToken,
    dataDirectory: cfg.dataDirectory || undefined
  });
}

function handleDisconnect(reason) {
  const wasReady = readyAt !== 0;
  // Only a connection that lasted earns fresh retries; one that keeps dropping right away must not loop forever.
  if (wasReady && Date.now() - readyAt >= STABLE_CONNECTION_MS) {
    retryCount = 0;
  }
  nativePort = null;
  readyAt = 0;
  awaitingRunState = false;
  // An approval cannot be answered while disconnected; it comes back with the task state after reconnecting.
  showApproval(null);

  if (retryCount >= RETRY_DELAYS_MS.length) {
    stopReconnecting(reason);
    return;
  }
  if (wasReady) {
    appendTimeline(text.connectionLost);
  }
  setStatus(wasReady || status === "Reconnecting" ? "Reconnecting" : "Connecting");
  setTimeout(connect, RETRY_DELAYS_MS[retryCount]);
  retryCount += 1;
}

function stopReconnecting(reason) {
  setStatus("Disconnected");
  appendTimeline(text.disconnected(reason));
  appendTimeline(queuedRun ? text.goalNotSent : text.clickToReconnect);
  queuedRun = null;
}

function send(message) {
  if (readyAt !== 0) {
    nativePort.postMessage({ ...message, profileId: sessionConfig.profileId });
  }
}

// The host answers with the current state of this profile's task, or with its result if it has finished meanwhile.
function requestRunState() {
  awaitingRunState = true;
  changedSinceRequest = false;
  send({ type: "sync_run", runId: activeRunId });
}

function startRun(run) {
  setStatus("Starting");
  send(run);
}

// Only a fresh press may operate the two buttons: a key held down since before the approval opened repeats.
for (const button of [approveBtn, rejectBtn]) {
  button.addEventListener("keydown", (e) => {
    if (e.repeat && (e.key === "Enter" || e.key === " ")) {
      e.preventDefault();
    }
  });
}
approveBtn.addEventListener("click", () => answerApproval(true));
rejectBtn.addEventListener("click", () => answerApproval(false));

document.addEventListener("keydown", (e) => {
  // While text is being composed, Escape belongs to the input method.
  if (e.key === "Escape" && !e.isComposing && !e.repeat && pendingApproval !== null) {
    e.preventDefault();
    answerApproval(false);
  }
});

runBtn.addEventListener("click", () => {
  const goal = goalInput.value.trim();
  const run = goal ? { type: "start_run", goal, windowId: panelWindowId } : null;
  if (run !== null) {
    appendTimeline(text.goal(goal));
  }
  if (readyAt !== 0) {
    if (run === null) {
      goalInput.focus();
    } else {
      startRun(run);
    }
    return;
  }
  // Disconnected: Run reconnects first, even without a goal.
  queuedRun = run;
  retryCount = 0;
  setStatus("Connecting");
  connect();
});

pauseBtn.addEventListener("click", () => {
  if (activeRunId) {
    // The task stops only after the action it has already begun; its own report then says Paused.
    setStatus("Pausing");
    send({ type: "pause_run", runId: activeRunId });
  }
});

resumeBtn.addEventListener("click", () => {
  if (activeRunId) {
    setStatus("Running");
    send({ type: "resume_run", runId: activeRunId });
    // A withdrawn pause produces no report of its own.
    requestRunState();
  }
});

cancelBtn.addEventListener("click", () => {
  if (activeRunId) {
    setStatus("Cancelling");
    send({ type: "cancel_run", runId: activeRunId });
  }
});

function handleHostMessage(msg) {
  if (!msg || typeof msg !== "object") {
    return;
  }
  if (msg.type === "ready") {
    readyAt = Date.now();
    requestRunState();
    return;
  }
  if (readyAt === 0) {
    // The host refused the handshake and is about to close the connection.
    refusalReason = String(msg.message || "");
    return;
  }

  const runId = msg.runId && msg.runId !== EMPTY_RUN_ID ? msg.runId : null;
  if (msg.type === "error" && runId === null) {
    // A refused command says nothing about the task, which may still be running: ask for its real state.
    appendTimeline(String(msg.summary || msg.message || text.requestFailed));
    if (msg.command === "sync_run") {
      awaitingRunState = false;
      setStatus("Idle");
    } else if (!awaitingRunState) {
      requestRunState();
    }
    return;
  }

  if (msg.type === "step") {
    appendTimeline(text.step(msg.stepIndex, toolLabel(msg.toolName), text.approvalState[msg.approvalState] || ""));
    return;
  }
  if (!msg.runState && !("stepIndex" in msg)) {
    // Command receipts only repeat what the click has already shown, and can arrive after newer reports.
    return;
  }
  if (msg.runState) {
    if (changedSinceRequest) {
      requestRunState();
      return;
    }
  } else if (["status", "approval", "completed", "error"].includes(msg.type)) {
    changedSinceRequest = true;
  }

  if (runId !== null) {
    activeRunId = runId;
  }
  if (msg.type === "status") {
    showApproval(null);
    if (msg.status === "Idle") {
      activeRunId = null;
    }
    // A report sent before the task noticed the click must not undo what the badge says.
    const outdated = !msg.runState && (status === "Cancelling" || (status === "Pausing" && msg.status === "Running"));
    if (!outdated) {
      setStatus(msg.status);
    }
  } else if (msg.type === "approval") {
    showApproval(msg.pendingApproval);
    setStatus("WaitingApproval");
  } else if (msg.type === "completed" || msg.type === "error") {
    showApproval(null);
    activeRunId = null;
    setStatus(msg.status);
    if (msg.summary) {
      appendTimeline(String(msg.summary));
    }
  }

  if (msg.runState) {
    awaitingRunState = false;
    if (queuedRun !== null && activeRunId === null) {
      startRun(queuedRun);
    } else if (queuedRun !== null) {
      appendTimeline(text.busy);
    }
    queuedRun = null;
  }
}

applyLanguage(navigator.language);
connect();

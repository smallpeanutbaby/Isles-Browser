export interface DiscoveryInfo {
  baseUrl: string;
  port: number;
  token: string;
  processId: number;
  mode: string;
}

export interface ProfileBookmark {
  title: string;
  url: string;
  folder?: string | null;
}

export interface BrowserProfile {
  Id: string;
  Name: string;
  GroupName?: string | null;
  ProxyId?: string | null;
  Notes?: string | null;
  CreatedAt: string;
  UpdatedAt: string;
  FingerprintOverrides?: Record<string, unknown> | null;
  StartupUrls?: string[] | null;
  Bookmarks?: ProfileBookmark[] | null;
  ExtensionPaths?: string[] | null;
}

export interface ProfileSessionInfo {
  ProfileId: string;
  ProcessId: number;
  KernelVersion: string;
  LocalRelayPort?: number | null;
  PublicIp: string;
  Timezone: string;
  Locale: string;
  StartedAt: string;
  CdpPort?: number | null;
  CdpHttpUrl?: string | null;
  CdpWebSocketUrl?: string | null;
  SessionId: string;
  ReusedExisting: boolean;
}

export interface ProxyHealthCheckResult {
  ProxyId: string;
  Ok: boolean;
  LatencyMs?: number | null;
  EgressIp?: string | null;
  CountryCode?: string | null;
  Timezone?: string | null;
  CheckedAtUtc: string;
  ErrorMessage?: string | null;
}

export interface WindowArrangeResult {
  ArrangedCount: number;
  SkippedCount: number;
  Mode: number;
  WorkAreaWidth: number;
  WorkAreaHeight: number;
}

export interface WindowSyncStatus {
  active: boolean;
  masterProfileId?: string | null;
  followerProfileIds: string[];
  syncedActionsCount: number;
  jitterMinMs: number;
  jitterMaxMs: number;
  startedAtUtc?: string | null;
}

export function resolveDefaultDataDirectory(overrideDir?: string): string;
export function readDiscoveryFile(options?: { dataDir?: string; discoveryFile?: string }): DiscoveryInfo;

export class IslesClient {
  readonly baseUrl: string;
  readonly token: string;
  readonly timeoutMs: number;

  constructor(config: { baseUrl: string; token: string; timeoutMs?: number });
  static discover(options?: { dataDir?: string; discoveryFile?: string; timeoutMs?: number }): IslesClient;

  request<T = unknown>(method: string, route: string, body?: unknown, contentType?: string): Promise<T>;
  getHealth(): Promise<Record<string, unknown>>;
  listProfiles(): Promise<{ profiles: Array<{ profile: BrowserProfile; running: boolean; session: ProfileSessionInfo | null }> }>;
  getProfile(id: string): Promise<{ profile: BrowserProfile; running: boolean; session: ProfileSessionInfo | null }>;
  createProfile(req: Record<string, unknown>): Promise<BrowserProfile>;
  updateProfile(id: string, req: Record<string, unknown>): Promise<BrowserProfile>;
  deleteProfile(id: string): Promise<{ deleted: boolean; diskCleanupError?: string | null }>;
  cloneProfile(id: string, req?: { name?: string; includeProxy?: boolean }): Promise<BrowserProfile>;
  bulkAssignProxy(profileIds: string[], proxyId?: string | null): Promise<{ updatedCount: number }>;
  bulkAssignGroup(profileIds: string[], groupName?: string | null): Promise<{ updatedCount: number }>;
  bulkAssignExtensions(profileIds: string[], extensionPaths?: string[] | null): Promise<{ updatedCount: number }>;
  launchProfile(id: string, req?: { initialUrl?: string; enableCdp?: boolean; cdpPort?: number; headless?: boolean; startupUrls?: string[]; extensionPaths?: string[] }): Promise<ProfileSessionInfo>;
  stopProfile(id: string, expectedSessionId?: string): Promise<{ stopped: boolean; status?: string | null; error?: string | null }>;

  listProxies(): Promise<{ proxies: Array<Record<string, unknown>> }>;
  importProxies(lines: string): Promise<{ importedCount: number; skippedCount: number }>;
  checkProxy(id: string, lookupUrl?: string): Promise<ProxyHealthCheckResult>;
  checkAllProxies(req?: { proxyIds?: string[]; lookupUrl?: string; maxConcurrency?: number }): Promise<{ results: ProxyHealthCheckResult[] }>;

  listTemplates(): Promise<{ templates: Array<Record<string, unknown>> }>;
  createTemplate(req: Record<string, unknown>): Promise<Record<string, unknown>>;
  updateTemplate(id: string, req: Record<string, unknown>): Promise<Record<string, unknown>>;
  deleteTemplate(id: string): Promise<{ deleted: boolean }>;
  getHardwareCorpus(): Promise<{ gpuPresets: Array<Record<string, unknown>>; archetypes: Array<Record<string, unknown>> }>;

  listSessions(): Promise<{ sessions: ProfileSessionInfo[] }>;
  stopAllSessions(): Promise<{ stopped: boolean; status?: string | null }>;
  arrangeWindows(req?: { mode?: 'grid' | 'horizontal' | 'vertical' | 'cascade'; columns?: number; profileIds?: string[] }): Promise<WindowArrangeResult>;
  listTargets(profileId: string): Promise<{ targets: Array<Record<string, unknown>> }>;
  exportCookies(profileId: string): Promise<Record<string, unknown>>;
  importCookies(profileId: string, rawPayload: string): Promise<{ importedCount: number; skippedCount: number; errors: Array<Record<string, unknown>> }>;
  navigate(profileId: string, url: string, targetId?: string): Promise<{ targetId: string; frameId: string; errorText?: string | null }>;
  observe(profileId: string, options?: { targetId?: string; includeScreenshot?: boolean }): Promise<Record<string, unknown>>;
  evaluate(profileId: string, expression: string, options?: { targetId?: string; awaitPromise?: boolean }): Promise<{ targetId: string; value: unknown }>;
  screenshot(profileId: string, options?: { targetId?: string; fullPage?: boolean }): Promise<{ targetId: string; format: 'png'; dataBase64: string }>;
  click(profileId: string, selector: string, targetId?: string): Promise<{ targetId: string; x: number; y: number }>;
  type(profileId: string, text: string, options?: { selector?: string; clearFirst?: boolean; pressEnter?: boolean; targetId?: string }): Promise<{ ok: boolean; targetId: string }>;
  waitFor(profileId: string, selector: string, options?: { timeoutMs?: number; visible?: boolean; targetId?: string }): Promise<{ found: boolean; targetId: string; elapsedMs: number }>;
  scroll(profileId: string, options?: { deltaX?: number; deltaY?: number; selector?: string; targetId?: string }): Promise<{ ok: boolean; targetId: string }>;
  sendCdp(profileId: string, method: string, params?: Record<string, unknown>, options?: { targetId?: string; scope?: 'browser' | 'page' }): Promise<{ method: string; result: unknown }>;

  getSyncStatus(): Promise<WindowSyncStatus>;
  startSync(masterProfileId: string, followerProfileIds: string[], jitterMinMs?: number, jitterMaxMs?: number): Promise<WindowSyncStatus>;
  stopSync(): Promise<WindowSyncStatus>;
  broadcastSyncAction(action: Record<string, unknown>, includeMaster?: boolean): Promise<Record<string, unknown>>;
}

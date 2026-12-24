import {
  type AppLanguage,
  DEFAULT_LANGUAGE,
  getTranslations,
  normalizeLanguage,
} from "./i18n";
import { getFallbackPresets } from "./presets";
import type {
  AggregatedMailStateDto,
  BootstrapPayload,
  DeleteMailboxResultDto,
  GlobalSettingsDto,
  HostCapabilitiesDto,
  HostCommandPayload,
  HostMessage,
  HostPlatform,
  HostResponseMessage,
  MailboxEntryDto,
  NotificationPausePreset,
  SaveMailboxRequestPayload,
  SaveMailboxResultDto,
  SettingsChangedPayload,
  TestConnectionRequestPayload,
  TestConnectionResultDto,
  TestNotificationResultDto,
  UiLifecycleStatePayload,
  UpdateCheckResultDto,
  UpdateGlobalSettingsPayload,
  UpdateGlobalSettingsResultDto,
} from "./types";

interface WebView2MessageEvent extends Event {
  data: unknown;
}

interface ChromeWebView {
  postMessage: (message: string) => void;
  addEventListener: (
    type: "message",
    listener: (event: WebView2MessageEvent) => void
  ) => void;
  removeEventListener: (
    type: "message",
    listener: (event: WebView2MessageEvent) => void
  ) => void;
}

interface WebKitMessageHandler {
  postMessage: (message: string) => void;
}

declare global {
  interface Window {
    chrome?: {
      webview?: ChromeWebView;
    };
    webkit?: {
      messageHandlers?: {
        mailchecker?: WebKitMessageHandler;
      };
    };
    __mailCheckerReceive?: (payload: unknown) => void;
  }
}

export interface BridgeListeners {
  onBootstrap: (payload: BootstrapPayload) => void;
  onStateChanged: (payload: AggregatedMailStateDto) => void;
  onSettingsChanged: (payload: SettingsChangedPayload) => void;
  onCommand: (payload: HostCommandPayload) => void;
  onHostStateChanged?: (payload: HostCapabilitiesDto) => void;
}

export interface ImportPreview {
  token: string;
  count: number;
  removed: number;
  missing: number;
  launchOnStartup: boolean;
}

export interface RequestResult<T> {
  ok: boolean;
  data?: T;
  error?: string;
  errors?: string[];
}

interface PendingRequest {
  resolve: (result: RequestResult<unknown>) => void;
  timer: ReturnType<typeof setTimeout>;
}

const REQUEST_TIMEOUT_MS = 32_000;

function createUuid(): string {
  if (typeof crypto !== "undefined" && typeof crypto.randomUUID === "function") {
    return crypto.randomUUID();
  }

  const bytes = new Uint8Array(16);
  if (typeof crypto !== "undefined" && typeof crypto.getRandomValues === "function") {
    crypto.getRandomValues(bytes);
  } else {
    for (let i = 0; i < bytes.length; i++) {
      bytes[i] = Math.floor(Math.random() * 256);
    }
  }

  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

function getWebView2(): ChromeWebView | null {
  return window.chrome?.webview ?? null;
}

function getWebKitHandler(): WebKitMessageHandler | null {
  return window.webkit?.messageHandlers?.mailchecker ?? null;
}

function postRawToHost(serialized: string): boolean {
  const webView2 = getWebView2();
  if (webView2) {
    webView2.postMessage(serialized);
    return true;
  }

  const webKit = getWebKitHandler();
  if (webKit) {
    webKit.postMessage(serialized);
    return true;
  }

  return false;
}

export function isRunningInDesktopHost(): boolean {
  return getWebView2() !== null || getWebKitHandler() !== null;
}

export function isRunningInWebView2(): boolean {
  return isRunningInDesktopHost();
}

export function getDefaultHostCapabilities(): HostCapabilitiesDto {
  const isWebKit = getWebKitHandler() !== null;
  const isMac =
    typeof navigator !== "undefined" &&
    /mac/i.test(navigator.platform || navigator.userAgent || "");
  return {
    platform: isWebKit ? (isMac ? "macos" : "linux") : "windows",
    trayAvailable: true,
    canExitFromWindow: isWebKit,
  };
}

class MailCheckerBridge {
  private listeners = new Set<BridgeListeners>();
  private pending = new Map<string, PendingRequest>();
  private readonly session = createUuid();
  private nextRequestSeq = 1;
  private initialized = false;

  private activeLanguage: AppLanguage = DEFAULT_LANGUAGE;
  private activePlatform: HostPlatform = getDefaultHostCapabilities().platform;

  // In-memory state used ONLY outside desktop hosts (standalone browser preview)
  private previewSettings: GlobalSettingsDto = {
    skin: "black",
    trayMenuSize: "small",
    language: DEFAULT_LANGUAGE,
    pollIntervalSeconds: 60,
    soundEnabled: true,
    systemNotificationsEnabled: true,
    launchOnStartup: false,
    notificationsPausedUntilUtc: null,
  };
  private previewMailboxes: MailboxEntryDto[] = [];

  public subscribe(listener: BridgeListeners): () => void {
    this.ensureListening();
    this.listeners.add(listener);

    if (postRawToHost(JSON.stringify({ type: "ready" }))) {
      // Host will reply with bootstrap event.
    } else {
      queueMicrotask(() => {
        listener.onBootstrap(this.buildPreviewBootstrap());
      });
    }

    return () => {
      this.listeners.delete(listener);
    };
  }

  public async saveMailbox(
    payload: SaveMailboxRequestPayload
  ): Promise<RequestResult<SaveMailboxResultDto>> {
    if (!isRunningInDesktopHost()) {
      return this.handlePreviewSave(payload);
    }
    return this.request<SaveMailboxResultDto>("saveMailbox", payload);
  }

  public async testConnection(
    payload: TestConnectionRequestPayload
  ): Promise<RequestResult<TestConnectionResultDto>> {
    if (!isRunningInDesktopHost()) {
      const t = getTranslations(this.activeLanguage, this.activePlatform);
      return {
        ok: true,
        data: {
          success: false,
          unreadCount: null,
          supportsIdle: false,
          message: t.bridge.previewImapOnlyDesktop,
        },
      };
    }
    return this.request<TestConnectionResultDto>("testConnection", payload);
  }

  public async moveMailbox(mailboxId: string, targetId: string): Promise<RequestResult<void>> {
    if (!isRunningInDesktopHost()) {
      const rows = [...this.previewMailboxes];
      const from = rows.findIndex(m => m.config.id === mailboxId);
      const to = rows.findIndex(m => m.config.id === targetId);
      if (from >= 0 && to >= 0) {
        rows.splice(to, 0, ...rows.splice(from, 1));
        this.previewMailboxes = rows;
        this.emitPreviewUpdates();
      }
      return { ok: true };
    }
    return this.request<void>("moveMailbox", { mailboxId, targetId });
  }

  public async deleteMailbox(
    mailboxId: string
  ): Promise<RequestResult<DeleteMailboxResultDto>> {
    if (!isRunningInDesktopHost()) {
      this.previewMailboxes = this.previewMailboxes.filter(
        (m) => m.config.id !== mailboxId
      );
      this.emitPreviewUpdates();
      return { ok: true, data: { deletedId: mailboxId } };
    }
    return this.request<DeleteMailboxResultDto>("deleteMailbox", { mailboxId });
  }

  public async refreshAll(): Promise<RequestResult<void>> {
    if (!isRunningInDesktopHost()) {
      return { ok: true };
    }
    return this.request<void>("refreshAll");
  }

  public async refreshMailbox(mailboxId: string): Promise<RequestResult<void>> {
    if (!isRunningInDesktopHost()) {
      return { ok: true };
    }
    return this.request<void>("refreshMailbox", { mailboxId });
  }

  public async openWebmail(payload: {
    url?: string;
    mailboxId?: string;
  }): Promise<RequestResult<void>> {
    if (!isRunningInDesktopHost()) {
      const t = getTranslations(this.activeLanguage, this.activePlatform);
      return {
        ok: false,
        error: t.bridge.previewBrowserOnlyDesktop,
      };
    }
    return this.request<void>("openWebmail", payload);
  }

  public exportSettings() {
    return this.request<{ canceled: boolean }>("exportSettings");
  }

  public previewImport() {
    return this.request<ImportPreview | { canceled: true }>("previewImport");
  }

  public replaceSettings(token: string) {
    return this.request<{ cleanupFailed: boolean }>("replaceSettings", { token });
  }

  public cancelImport(): void {
    postRawToHost(JSON.stringify({ type: "cancelImport" }));
  }

  public reportUiLifecycleState(payload: UiLifecycleStatePayload): void {
    postRawToHost(JSON.stringify({ type: "uiLifecycleState", payload }));
  }

  public async updateGlobalSettings(
    payload: UpdateGlobalSettingsPayload
  ): Promise<RequestResult<UpdateGlobalSettingsResultDto>> {
    if (payload.language !== undefined) {
      this.activeLanguage = normalizeLanguage(payload.language);
    }
    if (!isRunningInDesktopHost()) {
      this.previewSettings = {
        ...this.previewSettings,
        ...payload,
        language:
          payload.language !== undefined
            ? normalizeLanguage(payload.language)
            : this.previewSettings.language,
      };
      this.activeLanguage = this.previewSettings.language;
      this.emitPreviewUpdates();
      return { ok: true, data: { settings: { ...this.previewSettings } } };
    }
    return this.request<UpdateGlobalSettingsResultDto>(
      "updateGlobalSettings",
      payload
    );
  }

  public async setNotificationPause(
    preset: NotificationPausePreset
  ): Promise<RequestResult<UpdateGlobalSettingsResultDto>> {
    if (!isRunningInDesktopHost()) {
      const now = new Date();
      let untilUtc: string | null = null;
      if (preset === "oneHour") {
        untilUtc = new Date(now.getTime() + 60 * 60 * 1000).toISOString();
      } else if (preset === "untilMorning") {
        const target = new Date(
          now.getFullYear(),
          now.getMonth(),
          now.getHours() < 8 ? now.getDate() : now.getDate() + 1,
          8,
          0,
          0,
          0
        );
        untilUtc = target.toISOString();
      }
      this.previewSettings = {
        ...this.previewSettings,
        notificationsPausedUntilUtc: untilUtc,
      };
      this.emitPreviewUpdates();
      return { ok: true, data: { settings: { ...this.previewSettings } } };
    }

    return this.request<UpdateGlobalSettingsResultDto>(
      "setNotificationPause",
      { preset }
    );
  }

  public async checkForUpdates(): Promise<RequestResult<UpdateCheckResultDto>> {
    if (!isRunningInDesktopHost()) {
      const t = getTranslations(this.activeLanguage, this.activePlatform);
      return {
        ok: false,
        error: t.bridge.previewOnlyDesktop,
      };
    }

    return this.request<UpdateCheckResultDto>("checkForUpdates");
  }

  public async openReleaseUrl(url: string): Promise<RequestResult<void>> {
    if (!isRunningInDesktopHost()) {
      const t = getTranslations(this.activeLanguage, this.activePlatform);
      return {
        ok: false,
        error: t.bridge.previewBrowserOnlyDesktop,
      };
    }

    return this.request<void>("openReleaseUrl", { url });
  }

  public async sendTestNotification(): Promise<
    RequestResult<TestNotificationResultDto>
  > {
    if (!isRunningInDesktopHost()) {
      const t = getTranslations(this.activeLanguage, this.activePlatform);
      return {
        ok: false,
        error: t.bridge.previewOnlyDesktop,
      };
    }

    return this.request<TestNotificationResultDto>("sendTestNotification");
  }

  public hideWindow(): void {
    postRawToHost(JSON.stringify({ type: "hideWindow" }));
  }

  public quitApplication(): void {
    postRawToHost(JSON.stringify({ type: "quitApplication" }));
  }

  private ensureListening(): void {
    if (this.initialized) {
      return;
    }
    this.initialized = true;

    const webView2 = getWebView2();
    if (webView2) {
      webView2.addEventListener("message", this.handleWebView2Message);
    }

    window.__mailCheckerReceive = (payload: unknown) => {
      this.dispatchRawPayload(payload);
    };
  }

  private handleWebView2Message = (event: WebView2MessageEvent): void => {
    this.dispatchRawPayload(event.data);
  };

  private dispatchRawPayload(raw: unknown): void {
    let parsed: HostMessage | null = null;
    if (typeof raw === "string") {
      try {
        parsed = JSON.parse(raw) as HostMessage;
      } catch {
        return;
      }
    } else if (raw && typeof raw === "object") {
      parsed = raw as HostMessage;
    }

    if (!parsed || typeof parsed.type !== "string") {
      return;
    }

    if (parsed.type === "response") {
      this.resolvePending(parsed);
      return;
    }

    for (const listener of this.listeners) {
      switch (parsed.type) {
        case "bootstrap":
          this.activeLanguage = normalizeLanguage(
            parsed.payload.settings.language
          );
          if (parsed.payload.host?.platform) {
            this.activePlatform = parsed.payload.host.platform;
          }
          listener.onBootstrap(parsed.payload);
          break;
        case "stateChanged":
          listener.onStateChanged(parsed.payload);
          break;
        case "settingsChanged":
          this.activeLanguage = normalizeLanguage(
            parsed.payload.settings.language
          );
          listener.onSettingsChanged(parsed.payload);
          break;
        case "command":
          listener.onCommand(parsed.payload);
          break;
        case "hostStateChanged":
          this.activePlatform = parsed.payload.platform;
          listener.onHostStateChanged?.(parsed.payload);
          break;
      }
    }
  }

  private resolvePending(msg: HostResponseMessage): void {
    const entry = this.pending.get(msg.requestId);
    if (!entry) {
      return;
    }
    clearTimeout(entry.timer);
    this.pending.delete(msg.requestId);
    entry.resolve({
      ok: msg.ok,
      data: msg.data,
      error: msg.error,
      errors: msg.errors,
    });
  }

  private request<T>(type: string, payload?: unknown): Promise<RequestResult<T>> {
    if (!isRunningInDesktopHost()) {
      const t = getTranslations(this.activeLanguage, this.activePlatform);
      return Promise.resolve({
        ok: false,
        error: t.bridge.noHostConnection,
      });
    }

    const requestId = `${this.session}_${this.nextRequestSeq++}`;
    return new Promise<RequestResult<T>>((resolve) => {
      const timer = setTimeout(() => {
        this.pending.delete(requestId);
        const t = getTranslations(this.activeLanguage, this.activePlatform);
        resolve({
          ok: false,
          error: t.bridge.requestTimeout,
        });
      }, type === "previewImport" || type === "exportSettings" ? 600_000 : REQUEST_TIMEOUT_MS);

      this.pending.set(requestId, {
        resolve: resolve as (result: RequestResult<unknown>) => void,
        timer,
      });

      const body =
        payload === undefined
          ? { type, requestId }
          : { type, requestId, payload };

      postRawToHost(JSON.stringify(body));
    });
  }

  private buildPreviewBootstrap(): BootstrapPayload {
    return {
      settings: { ...this.previewSettings },
      presets: getFallbackPresets(this.previewSettings.language),
      mailboxes: this.previewMailboxes,
      state: this.buildPreviewState(),
      pendingAction: null,
      host: getDefaultHostCapabilities(),
      appVersion: "1.5.0",
    };
  }

  private buildPreviewState(): AggregatedMailStateDto {
    return {
      totalUnread: 0,
      errorCount: 0,
      activeMailboxCount: this.previewMailboxes.filter((m) => m.config.enabled)
        .length,
      isAnyChecking: false,
      notificationsPausedUntilUtc:
        this.previewSettings.notificationsPausedUntilUtc ?? null,
      mailboxes: this.previewMailboxes.map((m) => ({
        mailboxId: m.config.id,
        displayName: m.config.displayName || m.config.username,
        username: m.config.username,
        presetId: m.config.presetId,
        webmailUrl: m.config.webmailUrl,
        enabled: m.config.enabled,
        notificationsEnabled: m.config.notificationsEnabled,
        state: m.config.enabled ? "pending" : "disabled",
        unreadCount: null,
        lastCheckedUtc: null,
        lastError: null,
        usingIdle: m.config.useIdle,
        hasError: false,
        recentEvents: [],
      })),
    };
  }

  private handlePreviewSave(
    payload: SaveMailboxRequestPayload
  ): RequestResult<SaveMailboxResultDto> {
    const id = payload.isNew
      ? createUuid().replace(/-/g, "")
      : payload.config.id;
    const savedEntry: MailboxEntryDto = {
      config: { ...payload.config, id },
      hasStoredPassword:
        Boolean(payload.password) ||
        (!payload.isNew &&
          Boolean(
            this.previewMailboxes.find((m) => m.config.id === id)
              ?.hasStoredPassword
          )),
    };
    const idx = this.previewMailboxes.findIndex((m) => m.config.id === id);
    if (idx >= 0) {
      this.previewMailboxes[idx] = savedEntry;
    } else {
      this.previewMailboxes = [...this.previewMailboxes, savedEntry];
    }
    this.emitPreviewUpdates();
    const t = getTranslations(this.previewSettings.language);
    return {
      ok: true,
      data: {
        mailboxId: id,
        message: t.feedback.mailboxSavedPreview,
      },
    };
  }

  private emitPreviewUpdates(): void {
    const state = this.buildPreviewState();
    const settingsPayload: SettingsChangedPayload = {
      settings: { ...this.previewSettings },
      mailboxes: [...this.previewMailboxes],
      presets: getFallbackPresets(this.previewSettings.language),
    };
    for (const listener of this.listeners) {
      listener.onSettingsChanged(settingsPayload);
      listener.onStateChanged(state);
    }
  }
}

export const bridge = new MailCheckerBridge();

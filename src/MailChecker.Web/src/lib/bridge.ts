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
  HostCommandPayload,
  HostMessage,
  HostResponseMessage,
  MailboxEntryDto,
  SaveMailboxRequestPayload,
  SaveMailboxResultDto,
  SettingsChangedPayload,
  TestConnectionRequestPayload,
  TestConnectionResultDto,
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

declare global {
  interface Window {
    chrome?: {
      webview?: ChromeWebView;
    };
  }
}

export interface BridgeListeners {
  onBootstrap: (payload: BootstrapPayload) => void;
  onStateChanged: (payload: AggregatedMailStateDto) => void;
  onSettingsChanged: (payload: SettingsChangedPayload) => void;
  onCommand: (payload: HostCommandPayload) => void;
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

function getWebView(): ChromeWebView | null {
  return window.chrome?.webview ?? null;
}

export function isRunningInWebView2(): boolean {
  return getWebView() !== null;
}

class MailCheckerBridge {
  private listeners = new Set<BridgeListeners>();
  private pending = new Map<string, PendingRequest>();
  private readonly session = crypto.randomUUID();
  private nextRequestSeq = 1;
  private initialized = false;

  private activeLanguage: AppLanguage = DEFAULT_LANGUAGE;

  // In-memory state used ONLY outside WebView2 (standalone browser preview)
  private previewSettings: GlobalSettingsDto = {
    lightTheme: false,
    language: DEFAULT_LANGUAGE,
    pollIntervalSeconds: 60,
    soundEnabled: true,
    systemNotificationsEnabled: true,
    launchOnStartup: false,
  };
  private previewMailboxes: MailboxEntryDto[] = [];

  public subscribe(listener: BridgeListeners): () => void {
    this.ensureListening();
    this.listeners.add(listener);

    const webView = getWebView();
    if (webView) {
      webView.postMessage(JSON.stringify({ type: "ready" }));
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
    if (!getWebView()) {
      return this.handlePreviewSave(payload);
    }
    return this.request<SaveMailboxResultDto>("saveMailbox", payload);
  }

  public async testConnection(
    payload: TestConnectionRequestPayload
  ): Promise<RequestResult<TestConnectionResultDto>> {
    if (!getWebView()) {
      const t = getTranslations(this.activeLanguage);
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

  public async deleteMailbox(
    mailboxId: string
  ): Promise<RequestResult<DeleteMailboxResultDto>> {
    if (!getWebView()) {
      this.previewMailboxes = this.previewMailboxes.filter(
        (m) => m.config.id !== mailboxId
      );
      this.emitPreviewUpdates();
      return { ok: true, data: { deletedId: mailboxId } };
    }
    return this.request<DeleteMailboxResultDto>("deleteMailbox", { mailboxId });
  }

  public async refreshAll(): Promise<RequestResult<void>> {
    if (!getWebView()) {
      return { ok: true };
    }
    return this.request<void>("refreshAll");
  }

  public async refreshMailbox(mailboxId: string): Promise<RequestResult<void>> {
    if (!getWebView()) {
      return { ok: true };
    }
    return this.request<void>("refreshMailbox", { mailboxId });
  }

  public async openWebmail(payload: {
    url?: string;
    mailboxId?: string;
  }): Promise<RequestResult<void>> {
    if (!getWebView()) {
      const t = getTranslations(this.activeLanguage);
      return {
        ok: false,
        error: t.bridge.previewBrowserOnlyDesktop,
      };
    }
    return this.request<void>("openWebmail", payload);
  }

  public async updateGlobalSettings(
    payload: UpdateGlobalSettingsPayload
  ): Promise<RequestResult<UpdateGlobalSettingsResultDto>> {
    if (payload.language !== undefined) {
      this.activeLanguage = normalizeLanguage(payload.language);
    }
    if (!getWebView()) {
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

  public hideWindow(): void {
    const webView = getWebView();
    if (webView) {
      webView.postMessage(JSON.stringify({ type: "hideWindow" }));
    }
  }

  private ensureListening(): void {
    if (this.initialized) {
      return;
    }
    this.initialized = true;

    const webView = getWebView();
    if (!webView) {
      return;
    }

    webView.addEventListener("message", this.handleRawMessage);
  }

  private handleRawMessage = (event: WebView2MessageEvent): void => {
    let parsed: HostMessage | null = null;
    if (typeof event.data === "string") {
      try {
        parsed = JSON.parse(event.data) as HostMessage;
      } catch {
        return;
      }
    } else if (event.data && typeof event.data === "object") {
      parsed = event.data as HostMessage;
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
      }
    }
  };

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
    const webView = getWebView();
    if (!webView) {
      const t = getTranslations(this.activeLanguage);
      return Promise.resolve({
        ok: false,
        error: t.bridge.noHostConnection,
      });
    }

    const requestId = `${this.session}_${this.nextRequestSeq++}`;
    return new Promise<RequestResult<T>>((resolve) => {
      const timer = setTimeout(() => {
        this.pending.delete(requestId);
        const t = getTranslations(this.activeLanguage);
        resolve({
          ok: false,
          error: t.bridge.requestTimeout,
        });
      }, REQUEST_TIMEOUT_MS);

      this.pending.set(requestId, {
        resolve: resolve as (result: RequestResult<unknown>) => void,
        timer,
      });

      const body =
        payload === undefined
          ? { type, requestId }
          : { type, requestId, payload };

      webView.postMessage(JSON.stringify(body));
    });
  }

  private buildPreviewBootstrap(): BootstrapPayload {
    return {
      settings: { ...this.previewSettings },
      presets: getFallbackPresets(this.previewSettings.language),
      mailboxes: this.previewMailboxes,
      state: this.buildPreviewState(),
      pendingAction: null,
    };
  }

  private buildPreviewState(): AggregatedMailStateDto {
    return {
      totalUnread: 0,
      errorCount: 0,
      activeMailboxCount: this.previewMailboxes.filter((m) => m.config.enabled)
        .length,
      isAnyChecking: false,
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
      })),
    };
  }

  private handlePreviewSave(
    payload: SaveMailboxRequestPayload
  ): RequestResult<SaveMailboxResultDto> {
    const id = payload.isNew
      ? crypto.randomUUID().replace(/-/g, "")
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

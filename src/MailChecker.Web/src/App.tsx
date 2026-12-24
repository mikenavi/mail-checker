import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { AlertTriangle } from "lucide-react";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { AppHeader } from "@/components/AppHeader";
import { DeleteMailboxDialog } from "@/components/DeleteMailboxDialog";
import { EmptyState } from "@/components/EmptyState";
import { GlobalSettings } from "@/components/GlobalSettings";
import {
  type EditorFeedback,
  MailboxEditor,
  type MailboxPaneTab,
} from "@/components/MailboxEditor";
import { MailboxList } from "@/components/MailboxList";
import { MailboxOverview } from "@/components/MailboxOverview";
import { TooltipProvider } from "@/components/ui/tooltip";
import {
  bridge,
  getDefaultHostCapabilities,
  isRunningInDesktopHost,
} from "@/lib/bridge";
import {
  DEFAULT_LANGUAGE,
  getTranslations,
  normalizeLanguage,
} from "@/lib/i18n";
import { I18nProvider } from "@/lib/i18n-context";
import {
  FALLBACK_PRESETS,
  formatPauseUntil,
  getFallbackPresets,
  isNotificationPauseActive,
  PRESET_IDS,
} from "@/lib/presets";
import type {
  AggregatedMailStateDto,
  GlobalSettingsDto,
  HostCapabilitiesDto,
  MailboxEntryDto,
  MailboxSnapshotDto,
  NotificationPausePreset,
  ProviderPresetDto,
  SaveMailboxRequestPayload,
  TestConnectionRequestPayload,
  UpdateGlobalSettingsPayload,
} from "@/lib/types";

const EMPTY_FEEDBACK: EditorFeedback = { kind: "idle" };

type GlobalErrorState =
  | { code?: "deleteFailed" | "openWebmailMissingUrl"; text?: string }
  | null;

const DEFAULT_SETTINGS: GlobalSettingsDto = {
  skin: "black",
  trayMenuSize: "small",
  language: DEFAULT_LANGUAGE,
  pollIntervalSeconds: 60,
  soundEnabled: true,
  systemNotificationsEnabled: true,
  launchOnStartup: false,
  notificationsPausedUntilUtc: null,
};

const EMPTY_STATE: AggregatedMailStateDto = {
  totalUnread: 0,
  errorCount: 0,
  activeMailboxCount: 0,
  isAnyChecking: false,
  mailboxes: [],
};

export default function App() {
  const [bootstrapped, setBootstrapped] = useState(false);
  const [appVersion, setAppVersion] = useState("1.5.0");
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [settings, setSettings] = useState<GlobalSettingsDto>(DEFAULT_SETTINGS);
  const [host, setHost] = useState<HostCapabilitiesDto>(() =>
    getDefaultHostCapabilities()
  );
  const [presets, setPresets] =
    useState<ProviderPresetDto[]>(FALLBACK_PRESETS);
  const [mailboxes, setMailboxes] = useState<MailboxEntryDto[]>([]);
  const [mailState, setMailState] =
    useState<AggregatedMailStateDto>(EMPTY_STATE);

  const [editingMailboxId, setEditingMailboxId] = useState<string | null>(
    null
  );
  const [editorTab, setEditorTab] = useState<MailboxPaneTab>("settings");
  const [isCreating, setIsCreating] = useState(false);
  const [createPresetId, setCreatePresetId] = useState<string>(
    PRESET_IDS.gmail
  );
  const [draftPresetId, setDraftPresetId] = useState<string>(PRESET_IDS.gmail);
  const [createSessionSeq, setCreateSessionSeq] = useState(0);
  const [saveRevision, setSaveRevision] = useState(0);

  const [feedback, setFeedback] = useState<EditorFeedback>(EMPTY_FEEDBACK);
  const [isSaving, setIsSaving] = useState(false);
  const [isTesting, setIsTesting] = useState(false);
  const [pauseBusy, setPauseBusy] = useState(false);
  const [pauseTick, setPauseTick] = useState(0);
  const [deleteTarget, setDeleteTarget] = useState<MailboxEntryDto | null>(
    null
  );
  const [isDeleting, setIsDeleting] = useState(false);

  const [globalError, setGlobalError] = useState<GlobalErrorState>(null);
  const [pending, setPending] = useState<(() => void) | null>(null);
  const [dirty, setDirty] = useState(false);
  const [hasPasswordInput, setHasPasswordInput] = useState(false);
  const [isMovingMailbox, setIsMovingMailbox] = useState(false);
  const [settingsActivity, setSettingsActivity] = useState({
    hasOpenDialog: false,
    hasActiveOperation: false,
  });

  useEffect(() => {
    document.documentElement.classList.toggle("dark", settings.skin !== "white");
    document.documentElement.dataset.skin = settings.skin;
  }, [settings.skin]);

  const language = normalizeLanguage(settings.language);
  const t = getTranslations(language, host.platform);

  useEffect(() => {
    document.documentElement.lang = language;
    document.title = t.appName;
  }, [language, t.appName]);

  const navigate = useCallback(
    (action: () => void) => {
      if (isSaving || isDeleting) return;
      if (dirty) setPending(() => action);
      else action();
    },
    [dirty, isSaving, isDeleting]
  );

  const testSeqRef = useRef(0);
  const editingIdRef = useRef<string | null>(null);
  editingIdRef.current = editingMailboxId;

  const isCreatingRef = useRef(false);
  isCreatingRef.current = isCreating;

  const rawPausedUntilUtc =
    settings.notificationsPausedUntilUtc ??
    mailState.notificationsPausedUntilUtc ??
    null;

  useEffect(() => {
    if (!rawPausedUntilUtc) {
      return;
    }

    const targetMs = Date.parse(rawPausedUntilUtc);
    if (Number.isNaN(targetMs)) {
      return;
    }

    const remainingMs = targetMs - Date.now();
    if (remainingMs <= 0) {
      return;
    }

    // Cap single setTimeout duration to 30 min chunks so long waits stay reliable.
    const delayMs = Math.min(remainingMs + 250, 30 * 60 * 1000);
    const timer = window.setTimeout(() => {
      setPauseTick((n) => n + 1);
    }, delayMs);

    return () => window.clearTimeout(timer);
  }, [rawPausedUntilUtc, pauseTick]);

  const nowMs = pauseTick >= 0 ? Date.now() : Date.now();
  const activePausedUntilUtc = isNotificationPauseActive(
    rawPausedUntilUtc,
    nowMs
  )
    ? rawPausedUntilUtc
    : null;

  const pausedUntilText = activePausedUntilUtc
    ? formatPauseUntil(activePausedUntilUtc, language, host.timeFormat, nowMs)
    : "";

  const startCreateMailbox = useCallback(
    (presetId: string) => {
      if (isCreatingRef.current) return;
      navigate(() => {
        const nextPresetId = presetId || PRESET_IDS.gmail;
        testSeqRef.current++;
        setIsTesting(false);
        setIsCreating(true);
        setEditingMailboxId(null);
        setEditorTab("settings");
        setCreatePresetId(nextPresetId);
        setDraftPresetId(nextPresetId);
        setCreateSessionSeq((prev) => prev + 1);
        setFeedback(EMPTY_FEEDBACK);
      });
    },
    [navigate]
  );

  const startRef = useRef(startCreateMailbox);
  startRef.current = startCreateMailbox;
  useEffect(() => {
    const unsubscribe = bridge.subscribe({
      onBootstrap: (payload) => {
        const nextLang = normalizeLanguage(payload.settings.language);
        setSettings({ ...payload.settings, language: nextLang });
        if (payload.appVersion) {
          setAppVersion(payload.appVersion);
        }
        if (payload.host) {
          setHost(payload.host);
        }
        setPresets(
          payload.presets.length > 0
            ? payload.presets
            : getFallbackPresets(nextLang)
        );
        setMailboxes(payload.mailboxes);
        setMailState(payload.state);
        setBootstrapped(true);

        if (payload.pendingAction?.type === "addMailbox") {
          const nextPresetId = payload.pendingAction.presetId || PRESET_IDS.gmail;
          setIsCreating(true);
          setEditingMailboxId(null);
          setEditorTab("settings");
          setCreatePresetId(nextPresetId);
          setDraftPresetId(nextPresetId);
          setCreateSessionSeq((prev) => prev + 1);
          setFeedback(EMPTY_FEEDBACK);
          return;
        }

        const existingEditing = editingIdRef.current;
        const stillExists =
          existingEditing !== null &&
          payload.mailboxes.some((m) => m.config.id === existingEditing);

        if (!isCreatingRef.current) {
          setEditingMailboxId(stillExists ? existingEditing : null);
        }
      },

      onStateChanged: (nextState) => {
        setMailState(nextState);
      },

      onSettingsChanged: (payload) => {
        const nextLang = normalizeLanguage(payload.settings.language);
        setSettings({ ...payload.settings, language: nextLang });
        if (payload.presets && payload.presets.length > 0) {
          setPresets(payload.presets);
        }
        setMailboxes(payload.mailboxes);

        if (!isCreatingRef.current) {
          const currentId = editingIdRef.current;
          const stillExists =
            currentId !== null &&
            payload.mailboxes.some((m) => m.config.id === currentId);
          if (currentId !== null && !stillExists) {
            setEditingMailboxId(null);
            setEditorTab("settings");
            setDirty(false);
            setFeedback(EMPTY_FEEDBACK);
          }
        }
      },

      onCommand: (cmd) => {
        if (cmd.action === "addMailbox") {
          startRef.current(cmd.presetId);
        }
      },

      onHostStateChanged: (nextHost) => {
        setHost(nextHost);
      },
    });

    return unsubscribe;
  }, []);

  const handleRefreshAll = useCallback(() => {
    void bridge.refreshAll();
  }, []);

  const handleExitEditor = useCallback(() => {
    testSeqRef.current++;
    setIsTesting(false);
    setIsCreating(false);
    setEditingMailboxId(null);
    setEditorTab("settings");
    setDirty(false);
    setFeedback(EMPTY_FEEDBACK);
  }, []);

  const requestExitEditor = useCallback(() => {
    navigate(handleExitEditor);
  }, [navigate, handleExitEditor]);

  const isEditorOpen = isCreating || editingMailboxId !== null;

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      const isQuitKey =
        event.key.toLowerCase() === "q" ||
        (event.code === "KeyQ" && !/^[\x20-\x7e]$/.test(event.key));
      const isRefreshKey =
        event.key.toLowerCase() === "r" ||
        (event.code === "KeyR" && !/^[\x20-\x7e]$/.test(event.key));
      const isCloseWindowKey =
        event.key.toLowerCase() === "w" ||
        (event.code === "KeyW" && !/^[\x20-\x7e]$/.test(event.key));

      if (
        (event.ctrlKey || event.metaKey) &&
        !event.altKey &&
        isQuitKey &&
        host.canExitFromWindow
      ) {
        event.preventDefault();
        bridge.quitApplication();
        return;
      }

      if (
        host.platform === "macos" &&
        event.metaKey &&
        !event.ctrlKey &&
        !event.altKey &&
        isRefreshKey
      ) {
        event.preventDefault();
        handleRefreshAll();
        return;
      }

      if (
        host.platform === "macos" &&
        event.metaKey &&
        !event.ctrlKey &&
        !event.altKey &&
        isCloseWindowKey &&
        host.trayAvailable
      ) {
        event.preventDefault();
        bridge.hideWindow();
        return;
      }

      if (event.key === "F5") {
        event.preventDefault();
        handleRefreshAll();
        return;
      }

      if (event.key === "Escape" && !event.defaultPrevented) {
        if (deleteTarget !== null || pending !== null) {
          return;
        }

        const hasOpenOverlay = Boolean(
          document.querySelector(
            '[data-slot="select-content"][data-state="open"], [data-slot="dropdown-menu-content"][data-state="open"], [data-slot="alert-dialog-content"]'
          )
        );
        if (hasOpenOverlay) {
          return;
        }

        event.preventDefault();
        if (settingsOpen) {
          setSettingsOpen(false);
        } else if (isEditorOpen) {
          navigate(handleExitEditor);
        } else if (host.trayAvailable) {
          bridge.hideWindow();
        }
      }
    };

    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [
    deleteTarget,
    pending,
    navigate,
    handleExitEditor,
    handleRefreshAll,
    host.canExitFromWindow,
    host.platform,
    host.trayAvailable,
    settingsOpen,
    isEditorOpen,
  ]);

  const snapshotsById = useMemo(() => {
    const map = new Map<string, MailboxSnapshotDto>();
    for (const snap of mailState.mailboxes) {
      map.set(snap.mailboxId, snap);
    }
    return map;
  }, [mailState.mailboxes]);

  const editingEntry = useMemo(() => {
    if (isCreating || !editingMailboxId) {
      return null;
    }
    return mailboxes.find((m) => m.config.id === editingMailboxId) ?? null;
  }, [isCreating, mailboxes, editingMailboxId]);

  const activeSnapshot = editingEntry
    ? snapshotsById.get(editingEntry.config.id) ?? null
    : null;

  const handleConfigureMailbox = useCallback(
    (mailboxId: string) => {
      if (!isCreatingRef.current && editingIdRef.current === mailboxId) {
        setEditorTab("settings");
        return;
      }
      navigate(() => {
        testSeqRef.current++;
        setIsTesting(false);
        setIsCreating(false);
        setEditingMailboxId(mailboxId);
        setEditorTab("settings");
        setFeedback(EMPTY_FEEDBACK);
      });
    },
    [navigate]
  );

  const handleViewHistory = useCallback(
    (mailboxId: string) => {
      if (!isCreatingRef.current && editingIdRef.current === mailboxId) {
        setEditorTab("history");
        return;
      }
      navigate(() => {
        testSeqRef.current++;
        setIsTesting(false);
        setIsCreating(false);
        setEditingMailboxId(mailboxId);
        setEditorTab("history");
        setFeedback(EMPTY_FEEDBACK);
      });
    },
    [navigate]
  );

  const handleSaveMailbox = useCallback(
    async (payload: SaveMailboxRequestPayload) => {
      setIsSaving(true);
      setFeedback({ kind: "info", code: "saving" });

      const result = await bridge.saveMailbox(payload);
      setIsSaving(false);

      if (!result.ok || !result.data) {
        setFeedback({
          kind: "error",
          code: "saveFailed",
          text: result.errors?.join(" ") || result.error || undefined,
        });
        return;
      }

      setIsCreating(false);
      setEditingMailboxId(result.data.mailboxId);
      setSaveRevision((prev) => prev + 1);
      setDirty(false);
      setFeedback({
        kind: "success",
        code: isRunningInDesktopHost() ? "saved" : "savedPreview",
      });
    },
    []
  );

  const handleTestConnection = useCallback(
    async (payload: TestConnectionRequestPayload) => {
      const seq = ++testSeqRef.current;
      setIsTesting(true);
      setFeedback({ kind: "info", code: "testing" });

      const result = await bridge.testConnection(payload);
      if (testSeqRef.current !== seq) {
        return;
      }

      setIsTesting(false);

      if (!result.ok || !result.data) {
        setFeedback({
          kind: "error",
          code: "testFailed",
          text: result.errors?.join(" ") || result.error || undefined,
        });
        return;
      }

      if (result.data.success) {
        if (result.data.unreadCount !== null) {
          setFeedback({
            kind: "success",
            code: "testSuccess",
            unreadCount: result.data.unreadCount,
            supportsIdle: result.data.supportsIdle,
          });
        } else {
          setFeedback({
            kind: "success",
            text: result.data.message,
          });
        }
        return;
      }

      setFeedback({
        kind: "error",
        code: "testFailed",
        text: result.data.message || undefined,
      });
    },
    []
  );

  const handleConfirmDelete = useCallback(async (mailboxId: string) => {
    testSeqRef.current++;
    setIsTesting(false);
    setIsDeleting(true);
    const result = await bridge.deleteMailbox(mailboxId);
    setIsDeleting(false);
    setDeleteTarget(null);

    if (!result.ok) {
      setGlobalError({
        code: "deleteFailed",
        text: result.error,
      });
      return;
    }

    if (!isCreatingRef.current && editingIdRef.current === mailboxId) {
      setEditingMailboxId(null);
      setDirty(false);
      setFeedback(EMPTY_FEEDBACK);
    }
  }, []);

  const handleMoveMailbox = useCallback(
    async (mailboxId: string, targetId: string) => {
      setGlobalError(null);
      setIsMovingMailbox(true);
      try {
        const result = await bridge.moveMailbox(mailboxId, targetId);
        if (!result.ok && result.error) {
          setGlobalError({ text: result.error });
        }
      } finally {
        setIsMovingMailbox(false);
      }
    },
    []
  );

  const handleOpenWebmail = useCallback(
    async (payload: { url?: string; mailboxId?: string }) => {
      const result = await bridge.openWebmail(payload);
      if (!result.ok) {
        setGlobalError({
          code: "openWebmailMissingUrl",
          text: result.error,
        });
      }
    },
    []
  );

  const handleRefreshMailbox = useCallback((mailboxId: string) => {
    void bridge.refreshMailbox(mailboxId);
  }, []);

  const handleUpdateGlobalSettings = useCallback(
    async (patch: UpdateGlobalSettingsPayload) => {
      setGlobalError(null);
      const result = await bridge.updateGlobalSettings(patch);
      if (result.data?.settings) {
        const nextLang = normalizeLanguage(result.data.settings.language);
        setSettings({ ...result.data.settings, language: nextLang });
      }
      if (!result.ok && result.error) {
        setGlobalError({ text: result.error });
      }
    },
    []
  );

  const handlePauseAlerts = useCallback(
    async (preset: NotificationPausePreset) => {
      setPauseBusy(true);
      setGlobalError(null);
      try {
        const result = await bridge.setNotificationPause(preset);
        if (result.data?.settings) {
          const nextLang = normalizeLanguage(result.data.settings.language);
          setSettings({ ...result.data.settings, language: nextLang });
          setPauseTick((n) => n + 1);
        }
        if (!result.ok && result.error) {
          setGlobalError({ text: result.error });
        }
      } finally {
        setPauseBusy(false);
      }
    },
    []
  );

  const resolvedGlobalError = globalError
    ? globalError.text ||
      (globalError.code === "deleteFailed"
        ? t.feedback.deleteFailed
        : t.feedback.openWebmailMissingUrl)
    : "";

  const showEmptyState = mailboxes.length === 0 && !isCreating;
  const showEditor = isCreating || editingEntry !== null;
  const editorResetKey = isCreating
    ? `create:${createPresetId}:${createSessionSeq}`
    : `edit:${editingEntry?.config.id ?? "none"}:${saveRevision}`;

  const uiHasUnsavedDraft = showEditor && (dirty || isCreating || hasPasswordInput);
  const uiHasPasswordInput = showEditor && hasPasswordInput;
  const uiHasOpenDialog =
    deleteTarget !== null || pending !== null || settingsActivity.hasOpenDialog;
  const uiHasActiveOperation =
    isSaving ||
    isTesting ||
    isDeleting ||
    pauseBusy ||
    isMovingMailbox ||
    settingsActivity.hasActiveOperation;

  const lastReportedLifecycleRef = useRef<string>("");
  useEffect(() => {
    if (!bootstrapped) {
      return;
    }

    const payload = {
      hasUnsavedDraft: uiHasUnsavedDraft,
      hasPasswordInput: uiHasPasswordInput,
      hasOpenDialog: uiHasOpenDialog,
      hasActiveOperation: uiHasActiveOperation,
    };
    const key = `${payload.hasUnsavedDraft ? 1 : 0}${payload.hasPasswordInput ? 1 : 0}${payload.hasOpenDialog ? 1 : 0}${payload.hasActiveOperation ? 1 : 0}`;
    if (lastReportedLifecycleRef.current === key) {
      return;
    }

    lastReportedLifecycleRef.current = key;
    bridge.reportUiLifecycleState(payload);
  }, [
    bootstrapped,
    uiHasUnsavedDraft,
    uiHasPasswordInput,
    uiHasOpenDialog,
    uiHasActiveOperation,
  ]);

  return (
    <I18nProvider language={language} platform={host.platform} timeFormat={host.timeFormat}>
      <TooltipProvider delayDuration={300}>
        <div className="flex h-screen w-screen flex-col overflow-hidden bg-background text-foreground">
          <AppHeader
            state={mailState}
            bootstrapped={bootstrapped}
            settingsOpen={settingsOpen}
            onToggleSettings={bootstrapped ? () => setSettingsOpen(!settingsOpen) : undefined}
            showBackToOverview={!settingsOpen && showEditor && mailboxes.length > 0}
            onBackToOverview={requestExitEditor}
            showQuitButton={!host.trayAvailable && host.canExitFromWindow}
            onQuit={() => bridge.quitApplication()}
            pausedUntilText={pausedUntilText || null}
            pauseBusy={pauseBusy}
            onResumeAlerts={() => void handlePauseAlerts("resume")}
          />

          {bootstrapped &&
            (host.platform === "linux" || host.platform === "macos") &&
            !host.trayAvailable && (
            <div
              role="status"
              className="flex shrink-0 items-center gap-2 border-b border-amber-800/70 bg-amber-950/50 px-4 py-1.5 text-xs text-amber-300 select-none"
            >
              <AlertTriangle className="size-3.5 shrink-0" />
              <span className="truncate">{t.trayFallback.banner}</span>
            </div>
          )}

          {settingsOpen && (
            <GlobalSettings
              settings={settings}
              appVersion={appVersion}
              hasDraft={dirty || isSaving || isDeleting}
              pausedUntilUtc={activePausedUntilUtc}
              pauseBusy={pauseBusy}
              onPauseAlerts={handlePauseAlerts}
              onImported={handleExitEditor}
              trayAvailable={host.trayAvailable}
              onUpdate={(patch) => void handleUpdateGlobalSettings(patch)}
              onActivityChange={setSettingsActivity}
            />
          )}

          {/* Keep the mailbox draft mounted while viewing app settings. */}
          <div className={settingsOpen ? "hidden" : "contents"}>
            {!bootstrapped ? (
              <main
                role="status"
                aria-busy="true"
                aria-label={t.header.loading}
                className="flex flex-1 min-h-0 items-center justify-center bg-background"
              >
                <div className="space-y-2.5 text-center">
                  <div className="mx-auto h-3 w-36 animate-pulse rounded bg-muted" />
                  <div className="mx-auto h-2.5 w-52 animate-pulse rounded bg-muted/60" />
                </div>
              </main>
            ) : showEmptyState ? (
              <EmptyState presets={presets} onStartCreate={startCreateMailbox} />
            ) : (
              <main className="flex flex-1 min-h-0 overflow-hidden">
                {mailboxes.length > 0 && (
                  <MailboxList
                    mailboxes={mailboxes}
                    snapshotsById={snapshotsById}
                    editingMailboxId={isCreating ? null : editingEntry?.config.id ?? null}
                    isCreating={isCreating}
                    draftPresetId={draftPresetId}
                    activeMailboxCount={mailState.activeMailboxCount}
                    isAnyChecking={mailState.isAnyChecking}
                    isBusy={isSaving || isDeleting}
                    onConfigureMailbox={handleConfigureMailbox}
                    onViewHistory={handleViewHistory}
                    onStartCreate={() => startCreateMailbox(PRESET_IDS.gmail)}
                    onRefreshAll={handleRefreshAll}
                    onRefreshMailbox={handleRefreshMailbox}
                    onMove={handleMoveMailbox}
                    onOpenWebmail={(mailboxId, url) =>
                      void handleOpenWebmail({ mailboxId, url })
                    }
                    onRequestDelete={(entry) => {
                      if (!isSaving && !isDeleting) setDeleteTarget(entry);
                    }}
                  />
                )}

                {showEditor ? (
                  <MailboxEditor
                    key={editorResetKey}
                    onDirty={setDirty}
                    onPasswordInputChange={setHasPasswordInput}
                    presets={presets}
                    existingMailboxes={mailboxes}
                    editingEntry={editingEntry}
                    isCreating={isCreating}
                    initialPresetId={createPresetId}
                    activeTab={editorTab}
                    onTabChange={setEditorTab}
                    snapshot={activeSnapshot}
                    feedback={feedback}
                    isSaving={isSaving}
                    isTesting={isTesting}
                    onSave={(payload) => void handleSaveMailbox(payload)}
                    onTestConnection={(payload) =>
                      void handleTestConnection(payload)
                    }
                    onCancelCreate={requestExitEditor}
                    onRefreshMailbox={handleRefreshMailbox}
                    onOpenWebmailUrl={(url) => void handleOpenWebmail({ url })}
                    onClearFeedback={() => setFeedback(EMPTY_FEEDBACK)}
                    onDraftPresetChange={setDraftPresetId}
                  />
                ) : (
                  <MailboxOverview
                    mailboxes={mailboxes}
                    snapshotsById={snapshotsById}
                    state={mailState}
                    onOpenWebmail={(mailboxId, url) =>
                      void handleOpenWebmail({ mailboxId, url })
                    }
                    onRefreshMailbox={handleRefreshMailbox}
                    onConfigureMailbox={handleConfigureMailbox}
                    onViewHistory={handleViewHistory}
                  />
                )}
              </main>
            )}
          </div>

          {resolvedGlobalError && (
            <div
              role="alert"
              className="flex items-center justify-between gap-4 border-t border-red-900/70 bg-red-950/90 px-4 py-2 text-xs text-red-200"
            >
              <span>{resolvedGlobalError}</span>
              <button
                type="button"
                className="shrink-0 underline underline-offset-2 hover:text-red-300"
                onClick={() => setGlobalError(null)}
              >
                {t.feedback.closeError}
              </button>
            </div>
          )}

          <AlertDialog
            open={pending !== null}
            onOpenChange={(open) => {
              if (!open) setPending(null);
            }}
          >
            <AlertDialogContent>
              <AlertDialogTitle>{t.discardDialog.title}</AlertDialogTitle>
              <AlertDialogDescription>
                {t.discardDialog.description}
              </AlertDialogDescription>
              <AlertDialogFooter>
                <AlertDialogCancel>
                  {t.discardDialog.keepEditing}
                </AlertDialogCancel>
                <AlertDialogAction
                  variant="destructive"
                  onClick={() => {
                    const nextAction = pending;
                    setPending(null);
                    setDirty(false);
                    nextAction?.();
                  }}
                >
                  {t.discardDialog.discard}
                </AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>

          <DeleteMailboxDialog
            mailbox={deleteTarget}
            isDeleting={isDeleting}
            onCancel={() => setDeleteTarget(null)}
            onConfirm={(id) => void handleConfirmDelete(id)}
          />
        </div>
      </TooltipProvider>
    </I18nProvider>
  );
}

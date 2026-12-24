import { useEffect, useRef, useState } from "react";
import { bridge, type ImportPreview } from "@/lib/bridge";
import { Button } from "@/components/ui/button";
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent,
  AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import {
  AlertCircle,
  BellOff,
  BellRing,
  Check,
  ExternalLink,
  Globe,
  Loader2,
  RefreshCw,
} from "lucide-react";
import { Label } from "@/components/ui/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { Switch } from "@/components/ui/switch";
import { normalizeLanguage, SUPPORTED_LANGUAGES } from "@/lib/i18n";
import { useI18n } from "@/lib/i18n-context";
import {
  formatMorningLocalTime,
  formatPauseUntil,
  getPollIntervalOptions,
} from "@/lib/presets";
import type {
  GlobalSettingsDto,
  NotificationPausePreset,
  UpdateCheckResultDto,
  UpdateGlobalSettingsPayload,
} from "@/lib/types";

const skinColors = { black: "#09090b", white: "#fafafa", dark: "#2d2d2b" };

interface GlobalSettingsProps {
  settings: GlobalSettingsDto;
  appVersion: string;
  trayAvailable?: boolean;
  hasDraft: boolean;
  pausedUntilUtc: string | null;
  pauseBusy: boolean;
  onPauseAlerts: (preset: NotificationPausePreset) => Promise<void> | void;
  onImported: () => void;
  onUpdate: (patch: UpdateGlobalSettingsPayload) => void;
  onActivityChange?: (activity: {
    hasOpenDialog: boolean;
    hasActiveOperation: boolean;
  }) => void;
}

export function GlobalSettings({
  settings,
  appVersion,
  trayAvailable = true,
  hasDraft,
  pausedUntilUtc,
  pauseBusy,
  onPauseAlerts,
  onImported,
  onUpdate,
  onActivityChange,
}: GlobalSettingsProps) {
  const { language, t, timeFormat } = useI18n();
  const pollIntervalOptions = getPollIntervalOptions(language);

  const hasMatchingOption = pollIntervalOptions.some(
    (opt) => opt.seconds === settings.pollIntervalSeconds
  );

  const options = hasMatchingOption
    ? [...pollIntervalOptions]
    : [
        ...pollIntervalOptions,
        {
          seconds: settings.pollIntervalSeconds,
          label: t.globalSettings.pollSeconds(settings.pollIntervalSeconds),
        },
      ].sort((a, b) => a.seconds - b.seconds);

  const labels = t.globalSettings;
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<"exported" | "imported" | "cleanupWarning" | null>(null);
  const [error, setError] = useState("");

  const [testingNotification, setTestingNotification] = useState(false);
  const [testNotice, setTestNotice] = useState<"sent" | "sentMuted" | null>(null);
  const [testError, setTestError] = useState("");

  const [checkingUpdates, setCheckingUpdates] = useState(false);
  const [updateResult, setUpdateResult] = useState<UpdateCheckResultDto | null>(null);
  const [updateError, setUpdateError] = useState("");

  const previewRef = useRef<ImportPreview | null>(null);
  previewRef.current = preview;

  const hasOpenDialog = preview !== null;
  const hasActiveOperation = busy || testingNotification || checkingUpdates;

  useEffect(() => {
    onActivityChange?.({ hasOpenDialog, hasActiveOperation });
  }, [hasOpenDialog, hasActiveOperation, onActivityChange]);

  useEffect(() => {
    return () => {
      onActivityChange?.({ hasOpenDialog: false, hasActiveOperation: false });
      if (previewRef.current !== null) {
        bridge.cancelImport();
      }
    };
  }, [onActivityChange]);

  function dismissImportPreview() {
    setPreview(null);
    bridge.cancelImport();
  }

  useEffect(() => {
    setError("");
    setTestError("");
    setUpdateError("");
  }, [language]);

  const pausedUntilText = formatPauseUntil(pausedUntilUtc, language, timeFormat);
  const morningTime = formatMorningLocalTime(timeFormat);
  const alertsMutedOrPaused =
    Boolean(pausedUntilText) ||
    (!settings.soundEnabled && !settings.systemNotificationsEnabled);

  async function handleTestNotification() {
    if (testingNotification) return;
    setTestingNotification(true);
    setTestNotice(null);
    setTestError("");
    try {
      const result = await bridge.sendTestNotification();
      if (!result.ok) {
        setTestError(result.error || t.bridge.noHostConnection);
      } else {
        setTestNotice(alertsMutedOrPaused ? "sentMuted" : "sent");
      }
    } finally {
      setTestingNotification(false);
    }
  }

  async function handleCheckForUpdates() {
    if (checkingUpdates) return;
    setCheckingUpdates(true);
    setUpdateError("");
    try {
      const result = await bridge.checkForUpdates();
      if (!result.ok || !result.data) {
        setUpdateResult(null);
        setUpdateError(result.error || t.bridge.noHostConnection);
      } else {
        setUpdateResult(result.data);
      }
    } finally {
      setCheckingUpdates(false);
    }
  }

  async function handleOpenRelease(url: string) {
    setUpdateError("");
    const result = await bridge.openReleaseUrl(url);
    if (!result.ok) {
      setUpdateError(result.error || t.bridge.noHostConnection);
    }
  }

  function resolveUpdateMessage(result: UpdateCheckResultDto): string {
    switch (result.status) {
      case "upToDate":
        return labels.updateUpToDate(result.currentVersion || appVersion);
      case "updateAvailable":
        return labels.updateAvailable(result.latestVersion || "");
      case "noStableRelease":
        return labels.updateNoStable;
      case "rateLimited":
        return labels.updateRateLimited;
      case "timeout":
        return labels.updateTimeout;
      case "networkError":
        return labels.updateNetworkError;
      case "invalidResponse":
        return labels.updateInvalidResponse;
      default:
        return result.message;
    }
  }

  async function transfer(action: "export" | "import" | "replace") {
    setBusy(true);
    setError("");
    setNotice(null);
    try {
      if (action === "export") {
        const result = await bridge.exportSettings();
        if (!result.ok) setError(result.error || t.bridge.noHostConnection);
        else if (!result.data?.canceled) setNotice("exported");
      } else if (action === "import") {
        const result = await bridge.previewImport();
        if (!result.ok) setError(result.error || t.bridge.noHostConnection);
        else if (result.data && "token" in result.data) setPreview(result.data);
      } else if (preview) {
        const result = await bridge.replaceSettings(preview.token);
        setPreview(null);
        if (!result.ok) setError(result.error || t.bridge.noHostConnection);
        else {
          onImported();
          setNotice(result.data?.cleanupFailed ? "cleanupWarning" : "imported");
        }
      }
    } finally {
      setBusy(false);
    }
  }

  const row = "flex min-h-10 items-center justify-between gap-4 text-[13px]";
  const heading = "border-b border-border pb-2 text-sm font-semibold";
  const trigger = "h-8 w-36 bg-zinc-900/90 text-xs";

  return (
    <main aria-labelledby="settings-title" className="min-h-0 flex-1 overflow-y-auto">
      <div className="mx-auto max-w-[640px] space-y-4 px-7 py-4">
        <h2 id="settings-title" className="text-lg font-semibold">{labels.title}</h2>
        <section>
          <h3 className={heading}>{labels.checking}</h3>
          <div className={row}>
            <Label htmlFor="global-poll-interval">{labels.pollLabel}</Label>
            <Select
              value={String(settings.pollIntervalSeconds)}
              onValueChange={(value) => onUpdate({ pollIntervalSeconds: Number(value) })}
            >
              <SelectTrigger id="global-poll-interval" className={trigger}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent position="popper" align="end">
                {options.map((opt) => (
                  <SelectItem key={opt.seconds} value={String(opt.seconds)} className="text-xs">
                    {opt.label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className={row}>
            <Label htmlFor="global-notifications">{labels.notifications}</Label>
            <Switch
              id="global-notifications"
              checked={settings.systemNotificationsEnabled}
              onCheckedChange={(checked) => onUpdate({ systemNotificationsEnabled: checked })}
            />
          </div>
          <div className={row}>
            <Label htmlFor="global-sound">{labels.sound}</Label>
            <Switch
              id="global-sound"
              checked={settings.soundEnabled}
              onCheckedChange={(checked) => onUpdate({ soundEnabled: checked })}
            />
          </div>

          <div className="mt-1.5 space-y-2 border-t border-border/60 pt-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              {pausedUntilText ? (
                <span className="inline-flex items-center gap-1.5 text-[13px] font-medium text-amber-300 tabular-nums">
                  <BellOff className="size-3.5 shrink-0" />
                  {labels.pausedUntilStatus(pausedUntilText)}
                </span>
              ) : (
                <span className="text-[13px] font-medium text-foreground">
                  {labels.pauseAlerts}
                </span>
              )}
              <div className="flex flex-wrap items-center gap-1.5">
                {pausedUntilText && (
                  <Button
                    type="button"
                    size="sm"
                    variant="default"
                    className="h-7 px-2.5 text-xs"
                    disabled={pauseBusy}
                    onClick={() => void onPauseAlerts("resume")}
                  >
                    {labels.resumeNow}
                  </Button>
                )}
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  className="h-7 px-2.5 text-xs"
                  disabled={pauseBusy}
                  onClick={() => void onPauseAlerts("oneHour")}
                >
                  {labels.pauseOneHour}
                </Button>
                <Button
                  type="button"
                  size="sm"
                  variant="outline"
                  className="h-7 px-2.5 text-xs"
                  disabled={pauseBusy}
                  onClick={() => void onPauseAlerts("untilMorning")}
                >
                  {labels.pauseUntilMorning(morningTime)}
                </Button>
              </div>
            </div>
            <p className="text-xs leading-relaxed text-muted-foreground">
              {labels.pauseHint}
            </p>
          </div>

          <div className="mt-3 space-y-1.5 border-t border-border/60 pt-3">
            <div className="flex items-center justify-between gap-4">
              <div className="min-w-0 space-y-0.5">
                <div className="text-[13px] font-medium text-foreground">
                  {labels.testNotificationLabel}
                </div>
                <p className="text-xs leading-relaxed text-muted-foreground">
                  {labels.testNotificationHint}
                </p>
              </div>
              <Button
                type="button"
                size="sm"
                variant="outline"
                className="h-8 shrink-0 gap-1.5 text-xs"
                disabled={testingNotification}
                onClick={() => void handleTestNotification()}
              >
                {testingNotification ? (
                  <Loader2 className="size-3.5 animate-spin" />
                ) : (
                  <BellRing className="size-3.5" />
                )}
                {testingNotification
                  ? labels.testNotificationSending
                  : labels.testNotificationButton}
              </Button>
            </div>
            {testError && (
              <p role="alert" className="text-xs text-red-400">
                {testError}
              </p>
            )}
            {testNotice && (
              <p role="status" className="text-xs text-muted-foreground">
                {testNotice === "sentMuted"
                  ? labels.testNotificationSentWhileMuted
                  : labels.testNotificationSent}
              </p>
            )}
          </div>
        </section>
        <section>
          <h3 className={heading}>{labels.appearance}</h3>
          <div className={row}>
            <Label htmlFor="global-theme">{labels.theme}</Label>
            <Select
              value={settings.skin}
              onValueChange={(skin) => {
                if (skin === "black" || skin === "white" || skin === "dark") {
                  onUpdate({ skin });
                }
              }}
            >
              <SelectTrigger id="global-theme" className={trigger}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent position="popper" align="end">
                {(["black", "white", "dark"] as const).map((skin) => (
                  <SelectItem key={skin} value={skin} className="text-xs">
                    <span className="inline-flex items-center gap-2">
                      <span
                        aria-hidden="true"
                        className="size-3 rounded-sm border border-foreground/30"
                        style={{ backgroundColor: skinColors[skin] }}
                      />
                      {labels.skins[skin]}
                    </span>
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className={row}>
            <Label htmlFor="global-language">{labels.languageLabel}</Label>
            <Select
              value={language}
              onValueChange={(value) => onUpdate({ language: normalizeLanguage(value) })}
            >
              <SelectTrigger id="global-language" className={trigger}>
                <span className="inline-flex items-center gap-2">
                  <Globe className="size-3.5 text-muted-foreground" />
                  <SelectValue />
                </span>
              </SelectTrigger>
              <SelectContent position="popper" align="end">
                {SUPPORTED_LANGUAGES.map((lang) => (
                  <SelectItem key={lang.code} value={lang.code} className="text-xs">
                    {lang.nativeName}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className={row}>
            <Label htmlFor="global-tray-size">{labels.traySize}</Label>
            <Select
              value={settings.trayMenuSize}
              onValueChange={(size) => {
                if (size === "small" || size === "medium" || size === "large") {
                  onUpdate({ trayMenuSize: size });
                }
              }}
            >
              <SelectTrigger id="global-tray-size" className={trigger}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent position="popper" align="end">
                {(["small", "medium", "large"] as const).map((size) => (
                  <SelectItem key={size} value={size} className="text-xs">
                    {labels.sizes[size]}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
        </section>
        <section>
          <h3 className={heading}>{labels.startup}</h3>
          <div className={row}>
            <Label htmlFor="global-autostart">{labels.launchOnStartup}</Label>
            <Switch
              id="global-autostart"
              checked={settings.launchOnStartup}
              onCheckedChange={(checked) => onUpdate({ launchOnStartup: checked })}
            />
          </div>
          <p className="text-xs text-muted-foreground">
            {trayAvailable ? labels.minimizeToTrayHint : labels.trayUnavailableHint}
          </p>
        </section>
        <section>
          <h3 className={heading}>{labels.backup}</h3>
          <div className="flex items-center justify-between gap-5 pt-3">
            <p className="text-xs leading-relaxed text-muted-foreground">{labels.backupHint}</p>
            <div className="flex gap-2">
              <Button size="sm" variant="outline" disabled={busy} onClick={() => void transfer("export")}>
                {labels.exportFile}
              </Button>
              <Button size="sm" variant="outline" disabled={busy || hasDraft} onClick={() => void transfer("import")}>
                {labels.importFile}
              </Button>
            </div>
          </div>
          {hasDraft && <p className="mt-2 text-xs text-muted-foreground">{labels.draftHint}</p>}
          {error && <p role="alert" className="mt-2 text-xs text-red-400">{error}</p>}
          {notice && <p role="status" className="mt-2 text-xs">{labels[notice]}</p>}
        </section>
        <section>
          <h3 className={heading}>{labels.updatesHeading}</h3>
          <div className="flex flex-wrap items-center justify-between gap-4 pt-3">
            <div className="space-y-0.5">
              <div className="flex items-center gap-2 text-[13px]">
                <span className="text-muted-foreground">
                  {labels.currentVersionLabel}
                </span>
                <span className="font-medium text-foreground tabular-nums">
                  v{updateResult?.currentVersion || appVersion}
                </span>
              </div>
              {updateResult?.latestVersion && (
                <div className="flex items-center gap-2 text-xs">
                  <span className="text-muted-foreground">
                    {labels.latestStableLabel}
                  </span>
                  <span className="font-medium text-foreground tabular-nums">
                    v{updateResult.latestVersion}
                  </span>
                </div>
              )}
            </div>
            <div className="flex shrink-0 items-center gap-2">
              <Button
                type="button"
                size="sm"
                variant="outline"
                className="h-8 gap-1.5 text-xs"
                disabled={checkingUpdates}
                onClick={() => void handleCheckForUpdates()}
              >
                {checkingUpdates ? (
                  <Loader2 className="size-3.5 animate-spin" />
                ) : (
                  <RefreshCw className="size-3.5" />
                )}
                {checkingUpdates
                  ? labels.checkingUpdates
                  : labels.checkForUpdates}
              </Button>
              {updateResult?.releaseUrl &&
                updateResult.status === "updateAvailable" && (
                  <Button
                    type="button"
                    size="sm"
                    variant="default"
                    className="h-8 gap-1.5 text-xs"
                    onClick={() => void handleOpenRelease(updateResult.releaseUrl!)}
                  >
                    <ExternalLink className="size-3.5" />
                    {labels.openRelease}
                  </Button>
                )}
            </div>
          </div>

          <p className="mt-2 text-xs leading-relaxed text-muted-foreground">
            {labels.updatesHint}
          </p>

          {updateResult && (
            <div
              role={
                updateResult.status === "upToDate" ||
                updateResult.status === "updateAvailable"
                  ? "status"
                  : "alert"
              }
              className="mt-2 flex flex-wrap items-center justify-between gap-2 text-xs"
            >
              <span
                className={
                  updateResult.status === "upToDate" ||
                  updateResult.status === "updateAvailable"
                    ? "inline-flex items-center gap-1.5 text-foreground"
                    : "inline-flex items-center gap-1.5 text-red-400"
                }
              >
                {updateResult.status === "upToDate" ? (
                  <Check className="size-3.5 shrink-0 text-emerald-300" />
                ) : updateResult.status === "updateAvailable" ? (
                  <Check className="size-3.5 shrink-0" />
                ) : (
                  <AlertCircle className="size-3.5 shrink-0" />
                )}
                {resolveUpdateMessage(updateResult)}
              </span>

              {updateResult.releaseUrl &&
                updateResult.status !== "updateAvailable" && (
                  <Button
                    type="button"
                    size="sm"
                    variant="ghost"
                    className="h-7 gap-1.5 px-2 text-xs"
                    onClick={() => void handleOpenRelease(updateResult.releaseUrl!)}
                  >
                    <ExternalLink className="size-3.5" />
                    {labels.openRelease}
                  </Button>
                )}
            </div>
          )}

          {updateError && (
            <p role="alert" className="mt-2 text-xs text-red-400">
              {updateError}
            </p>
          )}
        </section>
      </div>
      <AlertDialog open={!!preview} onOpenChange={(open) => { if (!open && !busy) dismissImportPreview(); }}>
        {preview && (
          <AlertDialogContent>
            <AlertDialogHeader>
              <AlertDialogTitle>{labels.replaceTitle}</AlertDialogTitle>
              <AlertDialogDescription asChild>
                <dl className="space-y-2 text-sm">
                  {[
                    [labels.incoming, preview.count],
                    [labels.removed, preview.removed],
                    [labels.missing, preview.missing],
                    [labels.autoStart, preview.launchOnStartup ? labels.on : labels.off],
                  ].map(([label, value]) => (
                    <div className="flex justify-between gap-4" key={label}>
                      <dt>{label}</dt><dd className="text-foreground tabular-nums">{value}</dd>
                    </div>
                  ))}
                </dl>
              </AlertDialogDescription>
            </AlertDialogHeader>
            <AlertDialogFooter>
              <AlertDialogCancel disabled={busy}>{labels.cancel}</AlertDialogCancel>
              <AlertDialogAction variant="destructive" disabled={busy || hasDraft} onClick={(event) => {
                event.preventDefault();
                void transfer("replace");
              }}>
                {labels.replace}
              </AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        )}
      </AlertDialog>
    </main>
  );
}

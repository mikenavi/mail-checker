import {
  AlertCircle,
  AlertTriangle,
  Check,
  Clock,
  ExternalLink,
  History,
  Loader2,
  PauseCircle,
  RefreshCw,
  SlidersHorizontal,
} from "lucide-react";
import { ProviderLogo } from "@/components/ProviderLogo";
import { UnreadCount } from "@/components/UnreadCount";
import { Button } from "@/components/ui/button";
import { ScrollArea } from "@/components/ui/scroll-area";
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip";
import { useI18n } from "@/lib/i18n-context";
import { formatShortLocalTime } from "@/lib/presets";
import type {
  AggregatedMailStateDto,
  MailboxEntryDto,
  MailboxSnapshotDto,
} from "@/lib/types";
import { cn } from "@/lib/utils";

interface MailboxOverviewProps {
  mailboxes: readonly MailboxEntryDto[];
  snapshotsById: ReadonlyMap<string, MailboxSnapshotDto>;
  state: AggregatedMailStateDto;
  onOpenWebmail: (mailboxId: string, url: string) => void;
  onRefreshMailbox: (mailboxId: string) => void;
  onConfigureMailbox: (mailboxId: string) => void;
  onViewHistory: (mailboxId: string) => void;
}

interface MailboxWithSnapshot {
  entry: MailboxEntryDto;
  snapshot: MailboxSnapshotDto;
}

function getLatestCheckedUtc(
  entries: readonly MailboxEntryDto[],
  snapshotsById: ReadonlyMap<string, MailboxSnapshotDto>
): string | null {
  let latestMs = -1;
  let latestIso: string | null = null;

  for (const entry of entries) {
    const iso = snapshotsById.get(entry.config.id)?.lastCheckedUtc;
    if (!iso) continue;
    const ms = Date.parse(iso);
    if (!Number.isNaN(ms) && ms > latestMs) {
      latestMs = ms;
      latestIso = iso;
    }
  }

  return latestIso;
}

export function MailboxOverview({
  mailboxes,
  snapshotsById,
  state,
  onOpenWebmail,
  onRefreshMailbox,
  onConfigureMailbox,
  onViewHistory,
}: MailboxOverviewProps) {
  const { t, timeFormat } = useI18n();

  const enabledMailboxes = mailboxes.filter((m) => m.config.enabled);
  const disabledCount = mailboxes.length - enabledMailboxes.length;

  const unreadItems: MailboxWithSnapshot[] = [];
  const errorItems: MailboxWithSnapshot[] = [];
  let idleCount = 0;
  let healthyActiveCount = 0;

  for (const entry of enabledMailboxes) {
    const snapshot = snapshotsById.get(entry.config.id);
    if (!snapshot) continue;

    if (snapshot.hasError) {
      errorItems.push({ entry, snapshot });
    } else if (snapshot.state !== "pending" && snapshot.state !== "reconnecting") {
      healthyActiveCount++;
      if (snapshot.usingIdle) {
        idleCount++;
      }
    }

    if ((snapshot.unreadCount ?? 0) > 0) {
      unreadItems.push({ entry, snapshot });
    }
  }

  const latestCheckedUtc = getLatestCheckedUtc(enabledMailboxes, snapshotsById);
  const latestCheckedTime = formatShortLocalTime(latestCheckedUtc, timeFormat);
  const hasAttention = unreadItems.length > 0 || errorItems.length > 0;
  const reconnecting = state.mailboxes.some((m) => m.state === "reconnecting");
  const allPending =
    enabledMailboxes.length > 0 && !latestCheckedUtc && !hasAttention;

  const monitoringMetaParts: string[] = [];
  if (enabledMailboxes.length > 0) {
    monitoringMetaParts.push(t.overview.activeCount(enabledMailboxes.length));
  }
  if (idleCount > 0) {
    monitoringMetaParts.push(t.overview.idleCount(idleCount));
  }
  if (disabledCount > 0) {
    monitoringMetaParts.push(t.overview.disabledCount(disabledCount));
  }

  const renderHeaderMeta = () => {
    if (state.isAnyChecking) {
      return (
        <span className="inline-flex shrink-0 items-center gap-1.5 text-[11.5px] text-muted-foreground">
          <Loader2 className="size-3 animate-spin" />
          {t.overview.checkingNow}
        </span>
      );
    }

    if (latestCheckedTime) {
      return (
        <span className="shrink-0 text-[11.5px] text-zinc-400 tabular-nums">
          {t.overview.lastCheckAt(latestCheckedTime)}
        </span>
      );
    }

    if (enabledMailboxes.length > 0) {
      return (
        <span className="shrink-0 text-[11.5px] text-zinc-400">
          {t.overview.waitingFirstCheck}
        </span>
      );
    }

    return (
      <span className="shrink-0 text-[11.5px] text-zinc-400">
        {t.overview.allPausedShort}
      </span>
    );
  };

  return (
    <section
      aria-label={t.overview.title}
      className="flex flex-1 min-w-0 min-h-0 flex-col bg-card/35"
    >
      <div className="flex h-10 shrink-0 items-center justify-between gap-3 border-b border-border/80 px-4 select-none">
        <h2 className="truncate text-[13px] font-semibold text-zinc-100">
          {t.overview.title}
        </h2>
        {renderHeaderMeta()}
      </div>

      {hasAttention ? (
        <ScrollArea type="auto" className="flex-1 min-h-0">
          <div className="space-y-4 px-4 py-4">
            {unreadItems.length > 0 && (
              <div className="space-y-2">
                <div className="flex items-baseline justify-between gap-2 select-none">
                  <h3 className="text-xs font-semibold text-zinc-200">
                    {t.overview.unreadHeading}
                  </h3>
                  <span className="text-[11.5px] text-zinc-400 tabular-nums">
                    {t.overview.unreadSummary(
                      state.totalUnread,
                      unreadItems.length
                    )}
                  </span>
                </div>

                <ul className="divide-y divide-border/70">
                  {unreadItems.map(({ entry, snapshot }) => {
                    const displayName =
                      entry.config.displayName.trim() ||
                      entry.config.username.trim() ||
                      t.mailboxList.untitled;
                    const webmailUrl = entry.config.webmailUrl.trim();
                    const checkedTime = formatShortLocalTime(
                      snapshot.lastCheckedUtc,
                      timeFormat
                    );
                    const modeLabel = snapshot.state === "reconnecting"
                      ? t.mailboxList.reconnecting
                      : snapshot.usingIdle
                      ? "IDLE"
                      : t.mailboxList.statusPoll;

                    return (
                      <li
                        key={entry.config.id}
                        className="flex items-center justify-between gap-3 py-2.5"
                      >
                        <div className="flex min-w-0 items-center gap-2.5">
                          <ProviderLogo
                            presetId={entry.config.presetId}
                            className="size-4 shrink-0"
                          />
                          <div className="min-w-0">
                            <div className="flex items-center gap-1.5 min-w-0">
                              <span className="truncate text-[13px] font-medium text-zinc-100">
                                {displayName}
                              </span>
                              {snapshot.hasError && (
                                <Tooltip>
                                  <TooltipTrigger asChild>
                                    <span className="inline-flex shrink-0 text-amber-300">
                                      <AlertTriangle className="size-3.5" />
                                    </span>
                                  </TooltipTrigger>
                                  <TooltipContent side="top" sideOffset={4}>
                                    {t.overview.staleUnreadTooltip}
                                  </TooltipContent>
                                </Tooltip>
                              )}
                            </div>

                            <div className="mt-0.5 flex items-center gap-1.5 min-w-0 text-[11px] text-zinc-400">
                              {entry.config.username && (
                                <span className="truncate">
                                  {entry.config.username}
                                </span>
                              )}
                              {checkedTime && (
                                <>
                                  {entry.config.username && (
                                    <span aria-hidden="true">·</span>
                                  )}
                                  <span className="shrink-0 tabular-nums">
                                    {modeLabel} {checkedTime}
                                  </span>
                                </>
                              )}
                            </div>
                          </div>
                        </div>

                        <div className="flex shrink-0 items-center gap-2">
                          <UnreadCount snapshot={snapshot} />

                          {webmailUrl ? (
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              className="h-7 gap-1.5 px-2.5 text-xs"
                              onClick={() =>
                                onOpenWebmail(entry.config.id, webmailUrl)
                              }
                            >
                              <ExternalLink className="size-3.5" />
                              {t.overview.open}
                            </Button>
                          ) : (
                            <Tooltip>
                              <TooltipTrigger asChild>
                                <span className="inline-flex">
                                  <Button
                                    type="button"
                                    variant="ghost"
                                    size="sm"
                                    className="h-7 gap-1.5 px-2.5 text-xs"
                                    disabled
                                  >
                                    <ExternalLink className="size-3.5" />
                                    {t.overview.open}
                                  </Button>
                                </span>
                              </TooltipTrigger>
                              <TooltipContent side="left" sideOffset={6}>
                                {t.mailboxList.openMailMissingUrlTooltip}
                              </TooltipContent>
                            </Tooltip>
                          )}
                        </div>
                      </li>
                    );
                  })}
                </ul>
              </div>
            )}

            {errorItems.length > 0 && (
              <div className="space-y-2">
                <div className="flex items-baseline justify-between gap-2 select-none">
                  <h3 className="text-xs font-semibold text-foreground">
                    {t.overview.errorsHeading}
                  </h3>
                  <span className="text-[11.5px] text-red-400 tabular-nums">
                    {t.header.errorsCount(errorItems.length)}
                  </span>
                </div>

                <ul className="divide-y divide-border/70">
                  {errorItems.map(({ entry, snapshot }) => {
                    const displayName =
                      entry.config.displayName.trim() ||
                      entry.config.username.trim() ||
                      t.mailboxList.untitled;
                    const checkedTime = formatShortLocalTime(
                      snapshot.lastCheckedUtc,
                      timeFormat
                    );
                    const isChecking = snapshot.state === "checking";

                    return (
                      <li
                        key={entry.config.id}
                        className="space-y-2 py-2.5"
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <div className="flex min-w-0 items-center gap-2">
                            <AlertCircle className="size-3.5 shrink-0 text-red-400" />
                            <ProviderLogo
                              presetId={entry.config.presetId}
                              className="size-3.5 shrink-0"
                            />
                            <span className="truncate text-[13px] font-medium text-zinc-100">
                              {displayName}
                            </span>
                            <span className="shrink-0 text-xs text-red-400">
                              ·{" "}
                              {snapshot.state === "authError"
                                ? t.editor.statusAuthError
                                : t.editor.statusNetworkError}
                            </span>
                          </div>

                          <div className="flex shrink-0 items-center gap-1.5">
                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              className="h-7 gap-1.5 px-2 text-xs text-zinc-100 hover:bg-accent"
                              onClick={() => onRefreshMailbox(entry.config.id)}
                            >
                              <RefreshCw
                                className={cn(
                                  "size-3",
                                  isChecking && "animate-spin text-muted-foreground"
                                )}
                              />
                              {t.editor.retry}
                            </Button>

                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              className="h-7 gap-1.5 px-2 text-xs text-zinc-200 hover:bg-accent"
                              onClick={() => onViewHistory(entry.config.id)}
                            >
                              <History className="size-3" />
                              {t.overview.history}
                            </Button>

                            <Button
                              type="button"
                              variant="ghost"
                              size="sm"
                              className="h-7 gap-1.5 px-2 text-xs text-zinc-200 hover:bg-accent"
                              onClick={() =>
                                onConfigureMailbox(entry.config.id)
                              }
                            >
                              <SlidersHorizontal className="size-3" />
                              {t.overview.configure}
                            </Button>
                          </div>
                        </div>

                        <p className="select-text break-words text-xs leading-relaxed text-foreground">
                          {snapshot.lastError || t.overview.unknownError}
                        </p>

                        {(entry.config.username || checkedTime) && (
                          <div className="flex items-center gap-1.5 text-[11px] text-muted-foreground tabular-nums">
                            {entry.config.username && (
                              <span className="truncate">
                                {entry.config.username}
                              </span>
                            )}
                            {entry.config.username && checkedTime && (
                              <span aria-hidden="true">·</span>
                            )}
                            {checkedTime && (
                              <span className="shrink-0">
                                {t.overview.lastAttemptAt(checkedTime)}
                              </span>
                            )}
                          </div>
                        )}
                      </li>
                    );
                  })}
                </ul>
              </div>
            )}

            <div className="space-y-1 pt-0.5 text-[11.5px] text-zinc-400 select-none">
              {!reconnecting && unreadItems.length === 0 && healthyActiveCount > 0 && (
                <p>{t.overview.otherMailboxesClear}</p>
              )}
              {monitoringMetaParts.length > 0 && (
                <p className="tabular-nums">
                  {monitoringMetaParts.join(" · ")}
                </p>
              )}
            </div>
          </div>
        </ScrollArea>
      ) : (
        <div className="flex flex-1 min-h-0 flex-col items-center justify-center px-6 py-8 text-center select-none">
          <div className="flex max-w-[400px] flex-col items-center gap-3">
            {enabledMailboxes.length === 0 ? (
              <>
                <div className="flex size-10 items-center justify-center text-muted-foreground">
                  <PauseCircle className="size-5" />
                </div>
                <div className="space-y-1.5">
                  <h3 className="text-[15px] font-semibold tracking-tight text-zinc-100">
                    {t.overview.pausedTitle}
                  </h3>
                  <p className="text-xs leading-relaxed text-zinc-400">
                    {t.overview.pausedDescription}
                  </p>
                </div>
              </>
            ) : allPending || reconnecting ? (
              <>
                <div className="flex size-10 items-center justify-center text-muted-foreground">
                  {state.isAnyChecking ? (
                    <Loader2 className="size-5 animate-spin" />
                  ) : (
                    <Clock className="size-5" />
                  )}
                </div>
                <div className="space-y-1.5">
                  <h3 className="text-[15px] font-semibold tracking-tight text-zinc-100">
                    {reconnecting
                      ? t.mailboxList.reconnecting
                      : state.isAnyChecking
                      ? t.overview.initialCheckTitle
                      : t.overview.waitingTitle}
                  </h3>
                  {monitoringMetaParts.length > 0 && (
                    <p className="text-xs text-zinc-400 tabular-nums">
                      {monitoringMetaParts.join(" · ")}
                    </p>
                  )}
                </div>
              </>
            ) : (
              <>
                <div className="flex size-10 items-center justify-center text-muted-foreground">
                  <Check className="size-7" strokeWidth={1.75} />
                </div>
                <div className="space-y-1.5">
                  <h3 className="text-[15px] font-semibold tracking-tight text-zinc-100">
                    {t.overview.allReadTitle}
                  </h3>
                  <p className="text-xs leading-relaxed text-zinc-400">
                    {t.overview.allReadDescription}
                  </p>
                </div>
                {monitoringMetaParts.length > 0 && (
                  <p className="pt-1 text-[11px] text-zinc-400 tabular-nums">
                    {monitoringMetaParts.join(" · ")}
                  </p>
                )}
              </>
            )}

            {enabledMailboxes.length > 0 && (
              <p className="pt-2 text-[11px] text-zinc-400/90">
                {t.overview.settingsHint}
              </p>
            )}
          </div>
        </div>
      )}
    </section>
  );
}

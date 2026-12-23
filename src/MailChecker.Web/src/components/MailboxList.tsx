import { BellOff, ExternalLink, Plus, Trash2 } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { ScrollArea } from "@/components/ui/scroll-area";
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip";
import { useI18n } from "@/lib/i18n-context";
import {
  formatShortLocalTime,
  getProviderDotColor,
} from "@/lib/presets";
import type { MailboxEntryDto, MailboxSnapshotDto } from "@/lib/types";
import { cn } from "@/lib/utils";

interface MailboxListProps {
  mailboxes: readonly MailboxEntryDto[];
  snapshotsById: ReadonlyMap<string, MailboxSnapshotDto>;
  selectedMailboxId: string | null;
  isCreating: boolean;
  onSelectMailbox: (mailboxId: string) => void;
  onStartCreate: () => void;
  onOpenWebmail: (mailboxId: string, url: string) => void;
  onRequestDelete: (entry: MailboxEntryDto) => void;
}

export function MailboxList({
  mailboxes,
  snapshotsById,
  selectedMailboxId,
  isCreating,
  onSelectMailbox,
  onStartCreate,
  onOpenWebmail,
  onRequestDelete,
}: MailboxListProps) {
  const { language, t } = useI18n();

  const selectedEntry =
    !isCreating && selectedMailboxId
      ? mailboxes.find((m) => m.config.id === selectedMailboxId) ?? null
      : null;

  const renderCountBadge = (
    entry: MailboxEntryDto,
    snapshot: MailboxSnapshotDto | undefined,
    isSelected: boolean
  ) => {
    if (!entry.config.enabled) {
      return (
        <Badge
          variant="outline"
          className="h-5 border-zinc-800 bg-zinc-900 px-1.5 text-[11px] font-medium text-zinc-400"
        >
          {t.mailboxList.badgeOff}
        </Badge>
      );
    }

    if (!snapshot || snapshot.state === "pending") {
      return (
        <Badge
          variant="secondary"
          className="h-5 bg-zinc-900 px-1.5 text-[11px] text-zinc-400 tabular-nums"
        >
          …
        </Badge>
      );
    }

    const unread = snapshot.unreadCount;

    if (snapshot.hasError && unread === null) {
      return (
        <Badge
          variant="outline"
          className="h-5 border-red-900/80 bg-red-950/70 px-1.5 text-[11px] font-medium text-red-300"
        >
          {snapshot.state === "authError"
            ? t.mailboxList.badgeAuthError
            : t.mailboxList.badgeError}
        </Badge>
      );
    }

    const count = unread ?? 0;
    if (count > 0) {
      const label = count > 999 ? "999+" : String(count);
      if (snapshot.hasError) {
        return (
          <Badge className="h-5 min-w-[22px] justify-center border-transparent bg-amber-500 px-1.5 text-[11px] font-semibold text-zinc-950 tabular-nums">
            {label}
          </Badge>
        );
      }

      return (
        <Badge className="h-5 min-w-[22px] justify-center border-transparent bg-red-600 px-1.5 text-[11px] font-semibold text-zinc-50 tabular-nums">
          {label}
        </Badge>
      );
    }

    if (snapshot.hasError) {
      return (
        <Badge
          variant="outline"
          className="h-5 border-red-900/80 bg-red-950/70 px-1.5 text-[11px] font-medium text-red-300"
        >
          {snapshot.state === "authError"
            ? t.mailboxList.badgeAuthError
            : t.mailboxList.badgeError}
        </Badge>
      );
    }

    return (
      <Badge
        variant="secondary"
        className={cn(
          "h-5 min-w-[22px] justify-center px-1.5 text-[11px] font-medium tabular-nums",
          isSelected
            ? "bg-zinc-950/80 text-zinc-300"
            : "bg-zinc-800/80 text-zinc-400"
        )}
      >
        0
      </Badge>
    );
  };

  const getSecondaryStatus = (
    entry: MailboxEntryDto,
    snapshot: MailboxSnapshotDto | undefined
  ): { text: string; tone: "muted" | "checking" | "error" } => {
    if (!entry.config.enabled) {
      return { text: "", tone: "muted" };
    }

    if (!snapshot || snapshot.state === "pending") {
      return { text: t.mailboxList.statusPending, tone: "muted" };
    }

    if (snapshot.state === "checking") {
      return { text: t.mailboxList.statusChecking, tone: "checking" };
    }

    if (snapshot.hasError) {
      return { text: t.mailboxList.statusError, tone: "error" };
    }

    const mode = snapshot.usingIdle ? "IDLE" : t.mailboxList.statusPoll;
    const time = formatShortLocalTime(snapshot.lastCheckedUtc, language);
    return {
      text: time ? `${mode} ${time}` : mode,
      tone: "muted",
    };
  };

  return (
    <aside
      aria-label={t.mailboxList.asideAriaLabel}
      className="flex w-[256px] min-[940px]:w-[288px] shrink-0 flex-col min-h-0 border-r border-border bg-zinc-950/70 select-none"
    >
      <div className="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-border/80 px-3">
        <div className="flex items-center gap-2 min-w-0">
          <span className="text-xs font-semibold text-zinc-200">
            {t.mailboxList.title}
          </span>
          <span className="rounded-md bg-zinc-900 px-1.5 py-0.5 text-[11px] font-medium text-zinc-400 tabular-nums">
            {mailboxes.length}
          </span>
        </div>

        <Tooltip>
          <TooltipTrigger asChild>
            <Button
              type="button"
              variant="ghost"
              size="icon-xs"
              className="text-zinc-400 hover:text-zinc-100"
              aria-label={t.mailboxList.addMailboxAriaLabel}
              onClick={onStartCreate}
            >
              <Plus className="size-3.5" />
            </Button>
          </TooltipTrigger>
          <TooltipContent side="right" sideOffset={6}>
            {t.mailboxList.addMailboxTooltip}
          </TooltipContent>
        </Tooltip>
      </div>

      <ScrollArea className="flex-1 min-h-0">
        <div className="space-y-1 p-2">
          {isCreating && (
            <div className="rounded-md border border-dashed border-zinc-600 bg-zinc-900/90 px-2.5 py-2">
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-2 min-w-0">
                  <span className="size-2 shrink-0 rounded-full bg-zinc-200" />
                  <span className="truncate text-[13px] font-medium text-zinc-100">
                    {t.mailboxList.newMailbox}
                  </span>
                </div>
                <Badge
                  variant="outline"
                  className="h-5 border-zinc-700 bg-zinc-950 px-1.5 text-[10.5px] text-zinc-300"
                >
                  {t.mailboxList.draft}
                </Badge>
              </div>
              <p className="mt-0.5 truncate pl-4 text-[11px] text-zinc-400">
                {t.mailboxList.fillDetailsHint}
              </p>
            </div>
          )}

          {mailboxes.map((entry) => {
            const snapshot = snapshotsById.get(entry.config.id);
            const isSelected =
              !isCreating && entry.config.id === selectedMailboxId;
            const displayName =
              entry.config.displayName.trim() ||
              entry.config.username.trim() ||
              t.mailboxList.untitled;
            const status = getSecondaryStatus(entry, snapshot);
            const hasError = Boolean(snapshot?.hasError);
            const subLeft =
              hasError && snapshot?.lastError
                ? snapshot.lastError
                : entry.config.username;

            return (
              <button
                key={entry.config.id}
                type="button"
                onClick={() => onSelectMailbox(entry.config.id)}
                title={
                  entry.config.webmailUrl
                    ? t.mailboxList.doubleClickOpenHint
                    : undefined
                }
                onDoubleClick={() =>
                  entry.config.webmailUrl &&
                  onOpenWebmail(entry.config.id, entry.config.webmailUrl)
                }
                aria-current={isSelected ? "true" : undefined}
                className={cn(
                  "group w-full rounded-md border px-2.5 py-2 text-left transition-colors outline-none focus-visible:ring-2 focus-visible:ring-ring/60",
                  isSelected
                    ? "border-zinc-700/90 bg-zinc-800/90"
                    : "border-transparent bg-transparent hover:border-zinc-800/80 hover:bg-zinc-900/80"
                )}
              >
                <div className="flex items-center justify-between gap-2 min-w-0">
                  <div className="flex items-center gap-2 min-w-0">
                    <span
                      className="size-2 shrink-0 rounded-full"
                      style={{
                        backgroundColor: getProviderDotColor(
                          entry.config.presetId,
                          entry.config.enabled
                        ),
                      }}
                    />
                    <span
                      className={cn(
                        "truncate text-[13px] font-medium leading-tight",
                        entry.config.enabled
                          ? "text-zinc-100"
                          : "text-zinc-400"
                      )}
                    >
                      {displayName}
                    </span>
                  </div>

                  <div className="flex shrink-0 items-center gap-1.5">
                    {!entry.config.notificationsEnabled && (
                      <BellOff
                        className="size-3.5 text-zinc-400"
                        aria-label={t.mailboxList.notificationsMutedAria}
                      />
                    )}
                    {renderCountBadge(entry, snapshot, isSelected)}
                  </div>
                </div>

                <div className="mt-1 flex items-center justify-between gap-2 pl-4 min-w-0 text-[11px] leading-tight">
                  <span
                    className={cn(
                      "truncate",
                      hasError ? "text-red-400" : "text-zinc-400"
                    )}
                  >
                    {subLeft}
                  </span>
                  <span
                    className={cn(
                      "shrink-0 tabular-nums",
                      status.tone === "checking" && "text-sky-400",
                      status.tone === "error" && "text-red-400",
                      status.tone === "muted" && "text-zinc-400"
                    )}
                  >
                    {status.text}
                  </span>
                </div>
              </button>
            );
          })}
        </div>
      </ScrollArea>

      <div className="flex h-12 shrink-0 items-center gap-2 border-t border-border bg-card/50 px-2.5">
        <Button
          type="button"
          variant="outline"
          size="default"
          className="h-8 flex-1 gap-1.5 text-xs"
          disabled={!selectedEntry?.config.webmailUrl.trim()}
          onClick={() => {
            if (selectedEntry) {
              onOpenWebmail(
                selectedEntry.config.id,
                selectedEntry.config.webmailUrl
              );
            }
          }}
        >
          <ExternalLink className="size-3.5" />
          {t.mailboxList.openMail}
        </Button>

        <Button
          type="button"
          variant="destructive"
          size="default"
          className="h-8 gap-1.5 px-2.5 text-xs"
          disabled={!selectedEntry}
          onClick={() => {
            if (selectedEntry) {
              onRequestDelete(selectedEntry);
            }
          }}
        >
          <Trash2 className="size-3.5" />
          {t.mailboxList.delete}
        </Button>
      </div>
    </aside>
  );
}

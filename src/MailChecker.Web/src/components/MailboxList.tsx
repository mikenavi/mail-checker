import { type DragEvent, useEffect, useState } from "react";
import {
  AlertCircle,
  ArrowDown,
  ArrowUp,
  BellOff,
  History,
  MoreVertical,
  Plus,
  RefreshCw,
  SlidersHorizontal,
  Trash2,
} from "lucide-react";
import { UnreadCount } from "@/components/UnreadCount";
import { ProviderLogo } from "@/components/ProviderLogo";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { ScrollArea } from "@/components/ui/scroll-area";
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip";
import { useI18n } from "@/lib/i18n-context";
import { formatShortLocalTime, PRESET_IDS } from "@/lib/presets";
import type { MailboxEntryDto, MailboxSnapshotDto } from "@/lib/types";
import { cn } from "@/lib/utils";

interface MailboxListProps {
  mailboxes: readonly MailboxEntryDto[];
  snapshotsById: ReadonlyMap<string, MailboxSnapshotDto>;
  editingMailboxId: string | null;
  isCreating: boolean;
  draftPresetId?: string;
  activeMailboxCount: number;
  isAnyChecking: boolean;
  isBusy?: boolean;
  onConfigureMailbox: (mailboxId: string) => void;
  onViewHistory: (mailboxId: string) => void;
  onStartCreate: () => void;
  onRefreshAll: () => void;
  onRefreshMailbox: (mailboxId: string) => void;
  onMove: (mailboxId: string, targetId: string) => Promise<void> | void;
  onOpenWebmail: (mailboxId: string, url: string) => void;
  onRequestDelete: (entry: MailboxEntryDto) => void;
}

interface DropIndicator {
  mailboxId: string;
  position: "before" | "after";
}

function resolveDropTargetId(
  mailboxes: readonly MailboxEntryDto[],
  sourceId: string,
  hoverId: string,
  position: "before" | "after"
): string | null {
  const fromIndex = mailboxes.findIndex((m) => m.config.id === sourceId);
  const hoverIndex = mailboxes.findIndex((m) => m.config.id === hoverId);
  if (fromIndex < 0 || hoverIndex < 0 || fromIndex === hoverIndex) {
    return null;
  }

  const destIndex =
    fromIndex < hoverIndex
      ? position === "before"
        ? hoverIndex - 1
        : hoverIndex
      : position === "before"
        ? hoverIndex
        : hoverIndex + 1;

  if (destIndex === fromIndex || destIndex < 0 || destIndex >= mailboxes.length) {
    return null;
  }

  return mailboxes[destIndex].config.id;
}

export function MailboxList({
  mailboxes,
  snapshotsById,
  editingMailboxId,
  isCreating,
  draftPresetId,
  activeMailboxCount,
  isAnyChecking,
  isBusy = false,
  onConfigureMailbox,
  onViewHistory,
  onStartCreate,
  onRefreshAll,
  onRefreshMailbox,
  onMove,
  onOpenWebmail,
  onRequestDelete,
}: MailboxListProps) {
  const { t, timeFormat } = useI18n();
  const [draggingId, setDraggingId] = useState<string | null>(null);
  const [dropIndicator, setDropIndicator] = useState<DropIndicator | null>(
    null
  );
  const [isMoving, setIsMoving] = useState(false);

  useEffect(() => {
    setDraggingId(null);
    setDropIndicator(null);
  }, [mailboxes]);

  const canReorder = mailboxes.length > 1 && !isMoving && !isBusy;

  const handleMove = async (mailboxId: string, targetId: string) => {
    if (isMoving || isBusy || mailboxId === targetId) return;
    setIsMoving(true);
    try {
      await onMove(mailboxId, targetId);
    } finally {
      setIsMoving(false);
    }
  };

  const handleDragStart = (
    e: DragEvent<HTMLLIElement>,
    mailboxId: string
  ) => {
    if (
      !canReorder ||
      (e.target instanceof Element && e.target.closest("button"))
    ) {
      e.preventDefault();
      return;
    }

    setDraggingId(mailboxId);
    setDropIndicator(null);
    e.dataTransfer.effectAllowed = "move";
    e.dataTransfer.setData("text/plain", mailboxId);
  };

  const handleDragOver = (
    e: DragEvent<HTMLLIElement>,
    hoverId: string
  ) => {
    if (!draggingId || !canReorder) return;

    if (draggingId === hoverId) {
      if (dropIndicator !== null) {
        setDropIndicator(null);
      }
      return;
    }

    const rect = e.currentTarget.getBoundingClientRect();
    const position: "before" | "after" =
      e.clientY < rect.top + rect.height / 2 ? "before" : "after";
    const targetId = resolveDropTargetId(mailboxes, draggingId, hoverId, position);

    if (!targetId) {
      if (dropIndicator !== null) {
        setDropIndicator(null);
      }
      return;
    }

    e.preventDefault();
    e.dataTransfer.dropEffect = "move";
    if (
      dropIndicator?.mailboxId !== hoverId ||
      dropIndicator.position !== position
    ) {
      setDropIndicator({ mailboxId: hoverId, position });
    }
  };

  const handleDrop = (e: DragEvent<HTMLLIElement>, hoverId: string) => {
    e.preventDefault();
    const sourceId = draggingId || e.dataTransfer.getData("text/plain");
    const rect = e.currentTarget.getBoundingClientRect();
    const position: "before" | "after" =
      e.clientY < rect.top + rect.height / 2 ? "before" : "after";

    setDraggingId(null);
    setDropIndicator(null);

    if (!sourceId || !canReorder) return;
    const targetId = resolveDropTargetId(mailboxes, sourceId, hoverId, position);
    if (targetId) {
      void handleMove(sourceId, targetId);
    }
  };

  const handleDragEnd = () => {
    setDraggingId(null);
    setDropIndicator(null);
  };

  const getSecondaryStatus = (
    entry: MailboxEntryDto,
    snapshot: MailboxSnapshotDto | undefined
  ): { text: string; tone: "muted" | "checking" | "error" } => {
    if (!entry.config.enabled) {
      return { text: t.mailboxList.badgeOff, tone: "muted" };
    }

    if (!snapshot || snapshot.state === "pending") {
      return { text: t.mailboxList.statusPending, tone: "muted" };
    }

    if (snapshot.state === "reconnecting") {
      return { text: t.mailboxList.reconnecting, tone: "muted" };
    }

    if (snapshot.state === "checking") {
      return { text: t.mailboxList.statusChecking, tone: "checking" };
    }

    if (snapshot.hasError) {
      return { text: snapshot.lastError ? "" : t.mailboxList.statusError, tone: "error" };
    }

    const mode = snapshot.usingIdle ? "IDLE" : t.mailboxList.statusPoll;
    const time = formatShortLocalTime(snapshot.lastCheckedUtc, timeFormat);
    return {
      text: time ? `${mode} ${time}` : mode,
      tone: "muted",
    };
  };

  return (
    <aside
      aria-label={t.mailboxList.asideAriaLabel}
      className="flex w-[264px] min-[920px]:w-[292px] shrink-0 flex-col min-h-0 border-r border-border bg-zinc-950/70 select-none"
    >
      <div className="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-border/80 px-3">
        <div className="flex items-center gap-2 min-w-0">
          <span className="text-xs font-semibold text-zinc-200">
            {t.mailboxList.title}
          </span>
          <span className="text-[11px] font-medium text-zinc-400 tabular-nums">
            {mailboxes.length}
          </span>
        </div>

        <div className="flex shrink-0 items-center gap-1">
          <Tooltip>
            <TooltipTrigger asChild>
              {activeMailboxCount === 0 ? (
                <span className="inline-flex">
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon-xs"
                    className="text-zinc-400 hover:text-zinc-100"
                    aria-label={t.mailboxList.checkAllAriaLabel}
                    disabled
                  >
                    <RefreshCw className="size-3.5" />
                  </Button>
                </span>
              ) : (
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-xs"
                  className="text-zinc-400 hover:text-zinc-100"
                  aria-label={t.mailboxList.checkAllAriaLabel}
                  onClick={onRefreshAll}
                >
                  <RefreshCw
                    className={cn(
                      "size-3.5",
                      isAnyChecking && "animate-spin text-muted-foreground"
                    )}
                  />
                </Button>
              )}
            </TooltipTrigger>
            <TooltipContent side="bottom" sideOffset={6}>
              {t.header.checkNowTooltip}
            </TooltipContent>
          </Tooltip>

          <Tooltip>
            <TooltipTrigger asChild>
              {isBusy || isCreating ? (
                <span className="inline-flex">
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon-xs"
                    className="text-zinc-400 hover:text-zinc-100"
                    aria-label={t.mailboxList.addMailboxAriaLabel}
                    disabled
                  >
                    <Plus className="size-3.5" />
                  </Button>
                </span>
              ) : (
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
              )}
            </TooltipTrigger>
            <TooltipContent side="bottom" align="end" sideOffset={6}>
              {t.mailboxList.addMailboxTooltip}
            </TooltipContent>
          </Tooltip>
        </div>
      </div>

      <ScrollArea className="flex-1 min-h-0">
        <div className="space-y-1 p-2">
          {isCreating && (
            <div className="rounded-md bg-zinc-900/90 px-2.5 py-2">
              <div className="flex items-center justify-between gap-2">
                <div className="flex items-center gap-2 min-w-0">
                  <ProviderLogo
                    presetId={draftPresetId ?? PRESET_IDS.custom}
                    className="size-4 shrink-0"
                  />
                  <span className="truncate text-[13px] font-medium text-zinc-100">
                    {t.mailboxList.newMailbox}
                  </span>
                </div>
                <span className="inline-flex items-center gap-1 text-[11px] text-muted-foreground">
                  {t.mailboxList.draft}
                </span>
              </div>
              <p className="mt-0.5 truncate pl-6 text-[11px] text-zinc-400">
                {t.mailboxList.fillDetailsHint}
              </p>
            </div>
          )}

          <ul
            className="space-y-1"
            onDragLeave={(e) => {
              if (
                !e.currentTarget.contains(e.relatedTarget as Node | null)
              ) {
                setDropIndicator(null);
              }
            }}
          >
            {mailboxes.map((entry, index) => {
              const snapshot = snapshotsById.get(entry.config.id);
              const isEditing =
                !isCreating && entry.config.id === editingMailboxId;
              const displayName =
                entry.config.displayName.trim() ||
                entry.config.username.trim() ||
                t.mailboxList.untitled;
              const webmailUrl = entry.config.webmailUrl.trim();
              const status = getSecondaryStatus(entry, snapshot);
              const hasError = Boolean(snapshot?.hasError);
              const subLeft =
                hasError && snapshot?.lastError
                  ? snapshot.lastError
                  : entry.config.username;
              const isDragging = draggingId === entry.config.id;
              const showDropBefore =
                dropIndicator?.mailboxId === entry.config.id &&
                dropIndicator.position === "before";
              const showDropAfter =
                dropIndicator?.mailboxId === entry.config.id &&
                dropIndicator.position === "after";

              return (
                <li
                  key={entry.config.id}
                  draggable={canReorder}
                  onDragStart={(e) => handleDragStart(e, entry.config.id)}
                  onDragOver={(e) => handleDragOver(e, entry.config.id)}
                  onDrop={(e) => handleDrop(e, entry.config.id)}
                  onDragEnd={handleDragEnd}
                  tabIndex={webmailUrl ? 0 : undefined}
                  onKeyDown={(e) => {
                    if (webmailUrl && e.target === e.currentTarget && e.key === "Enter" && !e.repeat) {
                      onOpenWebmail(entry.config.id, webmailUrl);
                    }
                  }}
                  onClick={(e) => {
                    // Portal events from the dropdown also bubble through this row.
                    if (e.detail <= 1 && e.target instanceof Element &&
                        e.target.closest("li, button") === e.currentTarget) {
                      onConfigureMailbox(entry.config.id);
                    }
                  }}
                  onDoubleClick={(e) => {
                    if (webmailUrl && e.target instanceof Element &&
                        e.target.closest("li, button") === e.currentTarget) {
                      onOpenWebmail(entry.config.id, webmailUrl);
                    }
                  }}
                  title={
                    webmailUrl
                      ? t.mailboxList.doubleClickOpenHint
                      : canReorder
                        ? t.mailboxList.dragHint
                        : undefined
                  }
                  aria-current={isEditing ? "true" : undefined}
                  className={cn(
                    "group relative cursor-pointer rounded-md p-2 transition-colors",
                    isEditing
                      ? "bg-zinc-800/90"
                      : "bg-transparent hover:bg-zinc-900/80",
                    isDragging && "opacity-45"
                  )}
                >
                  {showDropBefore && (
                    <div
                      aria-hidden="true"
                      className="pointer-events-none absolute inset-x-1 -top-[3px] z-10 h-0.5 rounded-full bg-foreground"
                    />
                  )}
                  {showDropAfter && (
                    <div
                      aria-hidden="true"
                      className="pointer-events-none absolute inset-x-1 -bottom-[3px] z-10 h-0.5 rounded-full bg-foreground"
                    />
                  )}

                  <div className="flex items-center justify-between gap-1.5 min-w-0">
                    <div className="flex min-w-0 flex-1 items-center gap-2">
                      <ProviderLogo
                        presetId={entry.config.presetId}
                        disabled={!entry.config.enabled}
                        className="size-4 shrink-0"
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

                    <div className="flex shrink-0 items-center gap-1">
                      {hasError && (
                        <AlertCircle
                          className="size-3.5 text-red-400"
                          aria-label={snapshot?.state === "authError"
                            ? t.editor.statusAuthError
                            : t.editor.statusNetworkError}
                        />
                      )}
                      <UnreadCount snapshot={snapshot} />

                      <DropdownMenu>
                        <DropdownMenuTrigger asChild>
                          <Button
                            type="button"
                            variant="ghost"
                            size="icon-xs"
                            className="text-zinc-400 hover:bg-zinc-800 hover:text-zinc-100 focus-visible:ring-0 focus-visible:inset-ring-1 focus-visible:inset-ring-ring data-[state=open]:bg-zinc-800 data-[state=open]:text-zinc-100"
                            aria-label={t.mailboxList.actionsAriaLabel(
                              displayName
                            )}
                          >
                            <MoreVertical className="size-4" />
                          </Button>
                        </DropdownMenuTrigger>
                        <DropdownMenuContent align="end" sideOffset={4}>
                          <DropdownMenuItem
                            disabled={isBusy}
                            onSelect={() =>
                              onConfigureMailbox(entry.config.id)
                            }
                          >
                            <SlidersHorizontal />
                            {t.mailboxList.menuConfigure}
                          </DropdownMenuItem>
                          <DropdownMenuItem
                            disabled={isBusy}
                            onSelect={() => onViewHistory(entry.config.id)}
                          >
                            <History />
                            <span>{t.mailboxList.menuHistory}</span>
                            {(snapshot?.recentEvents?.length ?? 0) > 0 && (
                              <span className="ml-auto text-[11px] text-muted-foreground tabular-nums">
                                {snapshot?.recentEvents?.length}
                              </span>
                            )}
                          </DropdownMenuItem>
                          <DropdownMenuItem
                            disabled={!entry.config.enabled}
                            onSelect={() => onRefreshMailbox(entry.config.id)}
                          >
                            <RefreshCw />
                            {t.mailboxList.menuCheckNow}
                          </DropdownMenuItem>
                          <DropdownMenuSeparator />
                          <DropdownMenuItem
                            disabled={index === 0 || isMoving || isBusy}
                            onSelect={() => {
                              if (index > 0) {
                                void handleMove(
                                  entry.config.id,
                                  mailboxes[index - 1].config.id
                                );
                              }
                            }}
                          >
                            <ArrowUp />
                            {t.mailboxList.menuMoveUp}
                          </DropdownMenuItem>
                          <DropdownMenuItem
                            disabled={
                              index === mailboxes.length - 1 ||
                              isMoving ||
                              isBusy
                            }
                            onSelect={() => {
                              if (index < mailboxes.length - 1) {
                                void handleMove(
                                  entry.config.id,
                                  mailboxes[index + 1].config.id
                                );
                              }
                            }}
                          >
                            <ArrowDown />
                            {t.mailboxList.menuMoveDown}
                          </DropdownMenuItem>
                          <DropdownMenuSeparator />
                          <DropdownMenuItem
                            variant="destructive"
                            disabled={isBusy}
                            onSelect={() => onRequestDelete(entry)}
                          >
                            <Trash2 />
                            {t.mailboxList.menuDelete}
                          </DropdownMenuItem>
                        </DropdownMenuContent>
                      </DropdownMenu>
                    </div>
                  </div>

                  <div className="flex items-center justify-between gap-2 pl-6 min-w-0 text-[11px] leading-tight">
                    <span
                      className={cn(
                        "truncate",
                        hasError ? "text-red-400" : "text-zinc-400"
                      )}
                    >
                      {subLeft}
                    </span>
                    <div className="flex shrink-0 items-center gap-1.5">
                      {!entry.config.notificationsEnabled && (
                        <BellOff
                          className="size-3 text-zinc-400"
                          aria-label={t.mailboxList.notificationsMutedAria}
                        />
                      )}
                      {status.text && (
                        <span
                          className={cn(
                            "tabular-nums",
                            status.tone === "checking" && "text-muted-foreground",
                            status.tone === "error" && "text-red-400",
                            status.tone === "muted" && "text-zinc-400"
                          )}
                        >
                          {status.text}
                        </span>
                      )}
                    </div>
                  </div>
                </li>
              );
            })}
          </ul>
        </div>
      </ScrollArea>
    </aside>
  );
}

import {
  AlertCircle,
  CheckCircle2,
  History,
  RefreshCw,
  RotateCw,
} from "lucide-react";
import { Button } from "@/components/ui/button";
import { ScrollArea } from "@/components/ui/scroll-area";
import { useI18n } from "@/lib/i18n-context";
import { formatEventLocalTime } from "@/lib/presets";
import type { MailboxEventSnapshotDto } from "@/lib/types";
import { cn } from "@/lib/utils";

interface MailboxHistoryProps {
  events: readonly MailboxEventSnapshotDto[];
  enabled: boolean;
  isChecking: boolean;
  onRefreshMailbox: () => void;
}

export function MailboxHistory({
  events,
  enabled,
  isChecking,
  onRefreshMailbox,
}: MailboxHistoryProps) {
  const { t, timeFormat } = useI18n();

  return (
    <div className="flex flex-1 min-h-0 flex-col">
      <div className="flex shrink-0 items-center justify-between gap-2 border-b border-border/60 px-4 py-2 text-[11px] text-muted-foreground select-none">
        <span className="truncate">{t.history.sessionCaption}</span>
        {events.length > 0 && (
          <span className="shrink-0 tabular-nums">
            {t.history.eventsCount(events.length)}
          </span>
        )}
      </div>

      {events.length === 0 ? (
        <div className="flex flex-1 min-h-0 flex-col items-center justify-center px-6 py-8 text-center select-none">
          <div className="flex max-w-[360px] flex-col items-center gap-2.5">
            <div className="flex size-9 items-center justify-center text-muted-foreground">
              <History className="size-5" />
            </div>
            <h3 className="text-sm font-medium text-foreground">
              {t.history.emptyTitle}
            </h3>
            <p className="text-xs leading-relaxed text-muted-foreground">
              {t.history.emptyDescription}
            </p>
            {enabled && (
              <Button
                type="button"
                variant="outline"
                size="sm"
                className="mt-1 h-8 gap-1.5 text-xs"
                onClick={onRefreshMailbox}
              >
                <RefreshCw
                  className={cn(
                    "size-3.5",
                    isChecking && "animate-spin text-muted-foreground"
                  )}
                />
                {t.history.checkNow}
              </Button>
            )}
          </div>
        </div>
      ) : (
        <ScrollArea type="auto" className="flex-1 min-h-0">
          <ul className="divide-y divide-border/70 px-4">
            {events.map((ev) => {
              const localTime = formatEventLocalTime(ev.timestampUtc, timeFormat);
              return (
                <li key={ev.id} className="space-y-1 py-2.5">
                  <div className="flex items-center justify-between gap-2">
                    <span
                      className={cn(
                        "inline-flex items-center gap-1.5 text-xs font-medium",
                        ev.kind === "error" && "text-red-400",
                        ev.kind === "reconnect" && "text-amber-300",
                        ev.kind === "recovered" && "text-emerald-300"
                      )}
                    >
                      {ev.kind === "error" && (
                        <AlertCircle className="size-3.5 shrink-0" />
                      )}
                      {ev.kind === "reconnect" && (
                        <RotateCw className="size-3.5 shrink-0" />
                      )}
                      {ev.kind === "recovered" && (
                        <CheckCircle2 className="size-3.5 shrink-0" />
                      )}
                      {t.history.kinds[ev.kind]}
                    </span>
                    <time
                      dateTime={ev.timestampUtc}
                      className="shrink-0 text-[11px] text-muted-foreground tabular-nums"
                    >
                      {localTime}
                    </time>
                  </div>
                  <p className="select-text break-words text-xs leading-snug text-foreground">
                    {ev.reason}
                  </p>
                  <p className="select-text break-words text-[11.5px] leading-snug text-muted-foreground">
                    {ev.outcome}
                  </p>
                </li>
              );
            })}
          </ul>
        </ScrollArea>
      )}
    </div>
  );
}

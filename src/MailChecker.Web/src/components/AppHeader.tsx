import {
  AlertTriangle,
  CheckCircle2,
  Loader2,
  LogOut,
  Mail,
  Plus,
  RefreshCw,
} from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip";
import { useI18n } from "@/lib/i18n-context";
import type { AggregatedMailStateDto } from "@/lib/types";
import { cn } from "@/lib/utils";

interface AppHeaderProps {
  state: AggregatedMailStateDto;
  onRefreshAll: () => void;
  onAddMailbox: () => void;
  showQuitButton?: boolean;
  onQuit?: () => void;
}

export function AppHeader({
  state,
  onRefreshAll,
  onAddMailbox,
  showQuitButton = false,
  onQuit,
}: AppHeaderProps) {
  const { t } = useI18n();

  const renderStatusPill = () => {
    if (state.activeMailboxCount === 0) {
      return (
        <Badge
          variant="secondary"
          className="h-6 border-zinc-800 bg-zinc-900 px-2.5 text-[11.5px] font-medium text-zinc-400"
        >
          {t.header.noActiveMailboxes}
        </Badge>
      );
    }

    if (state.totalUnread > 0) {
      return (
        <Badge
          variant="outline"
          className="h-6 border-red-900/80 bg-red-950/60 px-2.5 text-[11.5px] font-medium text-red-200 tabular-nums"
        >
          <span>{t.header.unreadCount(state.totalUnread)}</span>
          {state.errorCount > 0 && (
            <span className="ml-1 text-amber-300">
              {t.header.errorsShort(state.errorCount)}
            </span>
          )}
        </Badge>
      );
    }

    if (state.errorCount > 0) {
      return (
        <Badge
          variant="outline"
          className="h-6 border-red-900/80 bg-red-950/60 px-2.5 text-[11.5px] font-medium text-red-300 tabular-nums"
        >
          <AlertTriangle className="size-3" />
          {t.header.errorsCount(state.errorCount)}
        </Badge>
      );
    }

    return (
      <Badge
        variant="outline"
        className="h-6 border-emerald-900/80 bg-emerald-950/50 px-2.5 text-[11.5px] font-medium text-emerald-300"
      >
        <CheckCircle2 className="size-3" />
        {t.header.noNewMail}
      </Badge>
    );
  };

  return (
    <header className="flex h-[52px] shrink-0 items-center justify-between gap-3 border-b border-border bg-card/80 px-4 select-none">
      <div className="flex min-w-0 items-center gap-2.5">
        <div className="flex size-7 shrink-0 items-center justify-center rounded-md border border-zinc-700/80 bg-zinc-800 text-zinc-100">
          <Mail className="size-4" />
        </div>
        <h1 className="truncate text-sm font-semibold tracking-tight text-zinc-50">
          {t.appName}
        </h1>
        <div className="hidden min-[560px]:flex items-center gap-1.5">
          {renderStatusPill()}
          {state.isAnyChecking && (
            <Loader2
              className="size-3.5 animate-spin text-sky-400"
              aria-label={t.header.checkingAriaLabel}
            />
          )}
        </div>
      </div>

      <div className="flex shrink-0 items-center gap-2">
        <Tooltip>
          <TooltipTrigger asChild>
            <Button
              type="button"
              variant="outline"
              size="default"
              className="h-8 gap-1.5 px-3 text-xs"
              disabled={state.activeMailboxCount === 0}
              onClick={onRefreshAll}
            >
              <RefreshCw
                className={cn("size-3.5", state.isAnyChecking && "animate-spin")}
              />
              {t.header.checkNow}
            </Button>
          </TooltipTrigger>
          <TooltipContent side="bottom" sideOffset={6}>
            {t.header.checkNowTooltip}
          </TooltipContent>
        </Tooltip>

        <Button
          type="button"
          variant="default"
          size="default"
          className="h-8 gap-1.5 px-3 text-xs font-medium"
          onClick={onAddMailbox}
        >
          <Plus className="size-3.5" />
          {t.header.addMailbox}
        </Button>

        {showQuitButton && onQuit && (
          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                type="button"
                variant="outline"
                size="default"
                className="h-8 gap-1.5 px-2.5 text-xs"
                onClick={onQuit}
              >
                <LogOut className="size-3.5" />
                {t.header.quitApp}
              </Button>
            </TooltipTrigger>
            <TooltipContent side="bottom" align="end" sideOffset={6}>
              {t.header.quitAppTooltip}
            </TooltipContent>
          </Tooltip>
        )}
      </div>
    </header>
  );
}

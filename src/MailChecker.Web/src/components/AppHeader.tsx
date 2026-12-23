import appIcon from "@/MailChecker.svg";
import {
  AlertTriangle,
  ArrowLeft,
  Check,
  Loader2,
  LogOut,
} from "lucide-react";
import { Button } from "@/components/ui/button";
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip";
import { useI18n } from "@/lib/i18n-context";
import type { AggregatedMailStateDto } from "@/lib/types";

interface AppHeaderProps {
  state: AggregatedMailStateDto;
  showBackToOverview?: boolean;
  onBackToOverview?: () => void;
  showQuitButton?: boolean;
  onQuit?: () => void;
}

export function AppHeader({
  state,
  showBackToOverview = false,
  onBackToOverview,
  showQuitButton = false,
  onQuit,
}: AppHeaderProps) {
  const { t } = useI18n();

  const renderStatus = () => {
    if (state.activeMailboxCount === 0) return t.header.noActiveMailboxes;

    if (state.totalUnread > 0) {
      return (
        <>
          <span className="font-semibold text-foreground">
            {t.header.unreadCount(state.totalUnread)}
          </span>
          {state.errorCount > 0 && (
            <span className="text-red-400">{t.header.errorsShort(state.errorCount)}</span>
          )}
        </>
      );
    }

    if (state.errorCount > 0) {
      return (
        <span className="inline-flex items-center gap-1 text-red-400">
          <AlertTriangle className="size-3.5" />
          {t.header.errorsCount(state.errorCount)}
        </span>
      );
    }

    if (state.mailboxes.some((m) => m.state === "reconnecting")) {
      return t.mailboxList.reconnecting;
    }

    return (
      <>
        <Check className="size-3.5 text-muted-foreground" />
        {t.header.noNewMail}
      </>
    );
  };

  return (
    <header className="flex h-[52px] shrink-0 items-center justify-between gap-3 border-b border-border bg-card/80 px-4 select-none">
      <div className="flex min-w-0 items-center gap-2.5">
        <img src={appIcon} alt="" className="size-7 shrink-0" />
        <h1 className="truncate text-sm font-semibold tracking-tight text-zinc-50">
          {t.appName}
        </h1>
        <div className="hidden min-[560px]:flex items-center gap-1.5 border-l border-border pl-2.5 text-xs text-zinc-400 tabular-nums">
          {renderStatus()}
          {state.isAnyChecking && (
            <Loader2
              className="size-3.5 animate-spin text-muted-foreground"
              aria-label={t.header.checkingAriaLabel}
            />
          )}
        </div>
      </div>

      <div className="flex shrink-0 items-center gap-2">
        {showBackToOverview && onBackToOverview && (
          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                type="button"
                variant="ghost"
                size="default"
                className="h-8 gap-1.5 px-2.5 text-xs"
                onClick={onBackToOverview}
              >
                <ArrowLeft className="size-3.5" />
                {t.header.backToOverview}
              </Button>
            </TooltipTrigger>
            <TooltipContent side="bottom" align="end" sideOffset={6}>
              {t.header.backToOverviewTooltip}
            </TooltipContent>
          </Tooltip>
        )}

        {showQuitButton && onQuit && (
          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                type="button"
                variant="ghost"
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

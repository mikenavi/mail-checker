import appIcon from "@/MailChecker.svg";
import {
  AlertTriangle,
  ArrowLeft,
  BellOff,
  Check,
  Loader2,
  LogOut,
  Settings,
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
  bootstrapped?: boolean;
  showBackToOverview?: boolean;
  onBackToOverview?: () => void;
  settingsOpen: boolean;
  onToggleSettings?: () => void;
  showQuitButton?: boolean;
  onQuit?: () => void;
  pausedUntilText?: string | null;
  pauseBusy?: boolean;
  onResumeAlerts?: () => void;
}

export function AppHeader({
  state,
  bootstrapped = true,
  showBackToOverview = false,
  onBackToOverview,
  settingsOpen,
  onToggleSettings,
  showQuitButton = false,
  onQuit,
  pausedUntilText = null,
  pauseBusy = false,
  onResumeAlerts,
}: AppHeaderProps) {
  const { t } = useI18n();

  const renderStatus = () => {
    if (!bootstrapped) {
      return (
        <span
          role="status"
          aria-label={t.header.loading}
          className="inline-block h-2.5 w-24 animate-pulse rounded bg-muted"
        />
      );
    }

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
        {pausedUntilText && onResumeAlerts && (
          <Tooltip>
            <TooltipTrigger asChild>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                disabled={pauseBusy}
                className="h-7 gap-1.5 px-2 text-xs text-amber-300 hover:bg-accent hover:text-amber-300 tabular-nums"
                onClick={onResumeAlerts}
              >
                <BellOff className="size-3.5 shrink-0" />
                <span>{t.header.pausedUntil(pausedUntilText)}</span>
              </Button>
            </TooltipTrigger>
            <TooltipContent side="bottom" align="end" sideOffset={6}>
              {t.header.resumeAlertsTooltip}
            </TooltipContent>
          </Tooltip>
        )}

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
        {onToggleSettings && (
          <Button
            type="button"
            variant="ghost"
            className={settingsOpen ? "h-8 gap-1.5 px-2.5 text-xs transition-none" : "size-8 p-0 transition-none"}
            aria-label={settingsOpen ? t.globalSettings.back : t.globalSettings.title}
            title={settingsOpen ? undefined : t.globalSettings.title}
            onClick={onToggleSettings}
          >
            {settingsOpen ? (
              <><ArrowLeft className="size-4" />{t.globalSettings.back}</>
            ) : (
              <Settings className="size-4" />
            )}
          </Button>
        )}
      </div>
    </header>
  );
}

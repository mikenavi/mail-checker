import { Globe, Moon, Sun } from "lucide-react";
import { Label } from "@/components/ui/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { Separator } from "@/components/ui/separator";
import { Switch } from "@/components/ui/switch";
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip";
import { normalizeLanguage, SUPPORTED_LANGUAGES } from "@/lib/i18n";
import { useI18n } from "@/lib/i18n-context";
import { getPollIntervalOptions } from "@/lib/presets";
import type {
  GlobalSettingsDto,
  UpdateGlobalSettingsPayload,
} from "@/lib/types";

interface GlobalSettingsBarProps {
  settings: GlobalSettingsDto;
  trayAvailable?: boolean;
  onUpdate: (patch: UpdateGlobalSettingsPayload) => void;
}

export function GlobalSettingsBar({
  settings,
  trayAvailable = true,
  onUpdate,
}: GlobalSettingsBarProps) {
  const { language, t } = useI18n();
  const themeLabel = settings.lightTheme ? t.globalSettings.useDark : t.globalSettings.useLight;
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

  return (
    <footer className="flex h-11 shrink-0 items-center justify-between gap-2.5 border-t border-border bg-zinc-950/90 px-4 select-none">
      <div className="flex min-w-0 items-center gap-2.5 min-[860px]:gap-3.5">
        <div className="flex items-center gap-1.5 min-[860px]:gap-2">
          <Label
            htmlFor="global-poll-interval"
            className="shrink-0 text-xs font-normal text-zinc-400"
          >
            {t.globalSettings.pollLabel}
          </Label>
          <Select
            value={String(settings.pollIntervalSeconds)}
            onValueChange={(value) => {
              const seconds = Number.parseInt(value, 10);
              if (Number.isFinite(seconds)) {
                onUpdate({ pollIntervalSeconds: seconds });
              }
            }}
          >
            <SelectTrigger
              id="global-poll-interval"
              size="sm"
              className="h-7 min-w-[78px] bg-zinc-900/90 text-xs tabular-nums"
            >
              <SelectValue />
            </SelectTrigger>
            <SelectContent position="popper" side="top" sideOffset={6}>
              {options.map((opt) => (
                <SelectItem
                  key={opt.seconds}
                  value={String(opt.seconds)}
                  className="text-xs tabular-nums"
                >
                  {opt.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>

        <Separator orientation="vertical" className="h-4 bg-zinc-800" />

        <div className="flex items-center gap-1.5 min-[860px]:gap-2">
          <Switch
            id="global-sound"
            size="sm"
            checked={settings.soundEnabled}
            onCheckedChange={(checked) => onUpdate({ soundEnabled: checked })}
          />
          <Label
            htmlFor="global-sound"
            className="cursor-pointer whitespace-nowrap text-xs font-normal text-zinc-200"
          >
            {t.globalSettings.sound}
          </Label>
        </div>

        <div className="flex items-center gap-1.5 min-[860px]:gap-2">
          <Switch
            id="global-notifications"
            size="sm"
            checked={settings.systemNotificationsEnabled}
            onCheckedChange={(checked) =>
              onUpdate({ systemNotificationsEnabled: checked })
            }
          />
          <Label
            htmlFor="global-notifications"
            className="cursor-pointer whitespace-nowrap text-xs font-normal text-zinc-200"
          >
            {t.globalSettings.notifications}
          </Label>
        </div>

        <div className="flex items-center gap-1.5 min-[860px]:gap-2">
          <Switch
            id="global-autostart"
            size="sm"
            checked={settings.launchOnStartup}
            onCheckedChange={(checked) =>
              onUpdate({ launchOnStartup: checked })
            }
          />
          <Label
            htmlFor="global-autostart"
            className="cursor-pointer whitespace-nowrap text-xs font-normal text-zinc-200"
          >
            {t.globalSettings.launchOnStartup}
          </Label>
        </div>
      </div>

      <div className="flex shrink-0 items-center gap-3">
        <span className="hidden min-[960px]:block truncate text-[11px] text-zinc-400">
          {trayAvailable
            ? t.globalSettings.minimizeToTrayHint
            : t.globalSettings.trayUnavailableHint}
        </span>

        <Separator
          orientation="vertical"
          className="hidden min-[960px]:block h-4 bg-zinc-800"
        />

        <button
          id="global-theme"
          type="button"
          className="inline-flex size-7 items-center justify-center rounded-md border border-input bg-card hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring"
          aria-label={themeLabel}
          title={themeLabel}
          onClick={() => onUpdate({ lightTheme: !settings.lightTheme })}
        >
          {settings.lightTheme ? <Moon size={15} /> : <Sun size={15} />}
        </button>
        <Tooltip>
          <TooltipTrigger asChild>
            <div>
              <Select
                value={language}
                onValueChange={(value) => {
                  const nextLang = normalizeLanguage(value);
                  if (nextLang !== language) {
                    onUpdate({ language: nextLang });
                  }
                }}
              >
                <SelectTrigger
                  id="global-language"
                  size="sm"
                  aria-label={t.globalSettings.languageLabel}
                  className="h-7 min-w-[96px] gap-1.5 bg-zinc-900/90 text-xs text-zinc-200"
                >
                  <span className="inline-flex items-center gap-1.5">
                    <Globe className="size-3.5 text-zinc-400" />
                    <SelectValue />
                  </span>
                </SelectTrigger>
                <SelectContent
                  position="popper"
                  side="top"
                  align="end"
                  sideOffset={6}
                >
                  {SUPPORTED_LANGUAGES.map((lang) => (
                    <SelectItem
                      key={lang.code}
                      value={lang.code}
                      className="text-xs"
                    >
                      {lang.nativeName}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          </TooltipTrigger>
          <TooltipContent side="top" align="end" sideOffset={6}>
            {t.globalSettings.languageLabel}
          </TooltipContent>
        </Tooltip>
      </div>
    </footer>
  );
}

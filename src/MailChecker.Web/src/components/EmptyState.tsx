import { Mail, Plus, ShieldCheck } from "lucide-react";
import { Button } from "@/components/ui/button";
import { useI18n } from "@/lib/i18n-context";
import { getProviderDotColor, PRESET_IDS } from "@/lib/presets";
import type { ProviderPresetDto } from "@/lib/types";

interface EmptyStateProps {
  presets: readonly ProviderPresetDto[];
  onStartCreate: (presetId: string) => void;
}

export function EmptyState({ presets, onStartCreate }: EmptyStateProps) {
  const { t } = useI18n();

  const orderedIds = [
    PRESET_IDS.gmail,
    PRESET_IDS.yandex,
    PRESET_IDS.mailru,
    PRESET_IDS.rambler,
    PRESET_IDS.custom,
  ];

  const orderedPresets = orderedIds
    .map((id) => presets.find((p) => p.id.toLowerCase() === id))
    .filter((p): p is ProviderPresetDto => Boolean(p));

  const list = orderedPresets.length > 0 ? orderedPresets : [...presets];

  return (
    <main className="flex flex-1 min-h-0 items-center justify-center bg-background p-6 select-none">
      <div className="flex w-full max-w-[560px] flex-col items-start gap-5">
        <div className="flex size-10 items-center justify-center rounded-lg border border-zinc-800 bg-zinc-900 text-zinc-100">
          <Mail className="size-5" />
        </div>

        <div className="space-y-2">
          <h2 className="text-lg font-semibold tracking-tight text-zinc-50">
            {t.emptyState.title}
          </h2>
          <p className="max-w-[54ch] text-[13px] leading-relaxed text-zinc-400">
            {t.emptyState.description}
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          {list.map((preset) => {
            const isGmail = preset.id.toLowerCase() === PRESET_IDS.gmail;
            return (
              <Button
                key={preset.id}
                type="button"
                variant={isGmail ? "default" : "outline"}
                size="default"
                className="h-9 gap-2 px-3.5 text-xs font-medium"
                onClick={() => onStartCreate(preset.id)}
              >
                {isGmail ? (
                  <Plus className="size-3.5" />
                ) : (
                  <span
                    className="size-2 shrink-0 rounded-full"
                    style={{
                      backgroundColor: getProviderDotColor(preset.id, true),
                    }}
                  />
                )}
                {isGmail ? t.emptyState.addGmail : preset.name}
              </Button>
            );
          })}
        </div>

        <div className="flex items-center gap-2 text-xs text-zinc-400">
          <ShieldCheck className="size-3.5 shrink-0 text-zinc-400" />
          <span>{t.emptyState.securityNote}</span>
        </div>
      </div>
    </main>
  );
}

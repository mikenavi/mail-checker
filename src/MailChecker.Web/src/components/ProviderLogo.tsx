import { AtSign, Mail } from "lucide-react";
import { PRESET_IDS } from "@/lib/presets";
import { cn } from "@/lib/utils";

interface ProviderLogoProps {
  presetId: string | null | undefined;
  className?: string;
  disabled?: boolean;
}

// Simple provider initials drawn on a 16px grid. The tray uses the same shapes.
const initials: Record<string, string> = {
  [PRESET_IDS.gmail]: "M1 13V3h2l5 4 5-4h2v10h-2.5V6.4L8 10 3.5 6.4V13Z",
  [PRESET_IDS.yandex]: "M13 14h-2.5V4H9C7 4 6 4.7 6 6.1c0 1.2.6 1.9 2.2 3l1 .7L6 14H3l3.1-4C4.4 8.8 3.5 7.7 3.5 6c0-2.5 2-4 5.3-4H13Z",
  [PRESET_IDS.rambler]: "M3 2h5.5C11.4 2 13 3.4 13 5.9c0 1.8-1 3.1-2.7 3.6l3.5 4.5h-3.1L7.5 9.9H5.6V14H3ZM5.6 4.2v3.5h2.8c1.3 0 2-.6 2-1.8s-.7-1.7-2-1.7Z",
};

export function ProviderLogo({ presetId, className, disabled }: ProviderLogoProps) {
  const id = (presetId ?? "").trim().toLowerCase();
  const classes = cn("size-4 shrink-0 text-zinc-300", disabled && "opacity-50", className);

  if (Object.hasOwn(initials, id)) {
    return (
      <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" fill="currentColor"
        className={classes} aria-hidden="true" focusable="false">
        <path d={initials[id]} fillRule="evenodd" />
      </svg>
    );
  }

  const Icon = id === PRESET_IDS.mailru ? AtSign : Mail;
  return <Icon className={classes} aria-hidden="true" focusable="false" strokeWidth={2.25} />;
}

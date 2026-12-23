import { useI18n } from "@/lib/i18n-context";
import type { MailboxSnapshotDto } from "@/lib/types";
import { cn } from "@/lib/utils";

export function UnreadCount({ snapshot }: { snapshot?: MailboxSnapshotDto }) {
  const { t } = useI18n();
  const count = snapshot?.unreadCount ?? 0;
  if (!snapshot?.enabled || count <= 0) return null;

  return (
    <span
      className={cn(
        "shrink-0 text-right text-[13px] font-semibold tabular-nums",
        snapshot.hasError ? "text-amber-300" : "text-foreground"
      )}
    >
      <span aria-hidden="true">{count > 999 ? "999+" : count}</span>
      <span className="sr-only">
        {t.header.unreadCount(count)}
        {snapshot.hasError && ` · ${t.overview.staleUnreadTooltip}`}
      </span>
    </span>
  );
}

import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { useI18n } from "@/lib/i18n-context";
import type { MailboxEntryDto } from "@/lib/types";

interface DeleteMailboxDialogProps {
  mailbox: MailboxEntryDto | null;
  isDeleting: boolean;
  onCancel: () => void;
  onConfirm: (mailboxId: string) => void;
}

export function DeleteMailboxDialog({
  mailbox,
  isDeleting,
  onCancel,
  onConfirm,
}: DeleteMailboxDialogProps) {
  const { t } = useI18n();
  const displayName =
    mailbox?.config.displayName.trim() ||
    mailbox?.config.username.trim() ||
    t.deleteDialog.fallbackName;

  return (
    <AlertDialog
      open={mailbox !== null}
      onOpenChange={(open) => {
        if (!open && !isDeleting) {
          onCancel();
        }
      }}
    >
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{t.deleteDialog.title}</AlertDialogTitle>
          <AlertDialogDescription>
            {t.deleteDialog.description(
              displayName,
              mailbox?.config.username || undefined
            )}
          </AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel disabled={isDeleting} onClick={onCancel}>
            {t.deleteDialog.cancel}
          </AlertDialogCancel>
          <AlertDialogAction
            variant="destructive"
            disabled={isDeleting}
            onClick={(e) => {
              e.preventDefault();
              if (mailbox) {
                onConfirm(mailbox.config.id);
              }
            }}
          >
            {isDeleting ? t.deleteDialog.deleting : t.deleteDialog.confirm}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}

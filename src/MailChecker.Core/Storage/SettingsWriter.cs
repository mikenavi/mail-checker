using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;

namespace MailChecker.Core.Storage;

public sealed class SettingsWriter(ISettingsStore store, ICredentialStore credentials, IAutoStartService startup)
{
    public void Save(AppSettings current, AppSettings next, string? mailboxId = null, string? password = null)
    {
        // A mailbox edit and a global settings patch are separate commands.
        if (mailboxId != null && !string.IsNullOrEmpty(password))
        {
            var mailbox = next.Mailboxes.Single(m => m.Id == mailboxId);
            var original = current.Mailboxes.Find(m => m.Id == mailboxId);
            string? previous = null;
            if (original != null) credentials.TryGetPassword(mailboxId, out previous);
            credentials.SavePassword(mailboxId, mailbox.Username, password);
            try
            {
                store.Save(next);
            }
            catch
            {
                if (original != null && previous != null)
                    credentials.SavePassword(mailboxId, original.Username, previous);
                else
                    credentials.DeletePassword(mailboxId);
                throw;
            }
        }
        else if (current.LaunchOnStartup != next.LaunchOnStartup)
        {
            var wasEnabled = startup.IsEnabled();
            startup.SetEnabled(next.LaunchOnStartup);
            try
            {
                store.Save(next);
            }
            catch
            {
                startup.SetEnabled(wasEnabled);
                throw;
            }
        }
        else
        {
            store.Save(next);
        }
    }
}

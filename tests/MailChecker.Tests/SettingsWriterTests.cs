using MailChecker.Core.Models;
using MailChecker.Core.Storage;
using MailChecker.Tests.Fakes;
using Xunit;

namespace MailChecker.Tests;

public sealed class SettingsWriterTests
{
    private sealed class LockedStore : ISettingsStore
    {
        public string SettingsFilePath => "settings.json";
        public AppSettings Load() => new();
        public void Save(AppSettings settings) => throw new IOException("File locked");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedSaveRestoresCredentials(bool editing)
    {
        var credentials = new InMemoryCredentialStore();
        var writer = new SettingsWriter(new LockedStore(), credentials, new InMemoryAutoStartService());
        var current = new AppSettings();
        if (editing)
        {
            current.Mailboxes.Add(new MailboxConfig { Id = "a", Username = "user" });
            credentials.SavePassword("a", "user", "original");
        }
        var next = new AppSettings { Mailboxes = [new MailboxConfig { Id = "a", Username = "updated" }] };
        Assert.Throws<IOException>(() => writer.Save(current, next, "a", "replacement"));
        Assert.Equal(editing, credentials.TryGetPassword("a", out var password));
        Assert.Equal(editing ? "original" : null, password);
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private AppSettings _stored = new();

        public string SettingsFilePath => "settings.json";

        public AppSettings Load()
        {
            var copy = _stored.Clone();
            copy.Normalize();
            return copy;
        }

        public void Save(AppSettings settings)
        {
            var copy = settings.Clone();
            copy.Normalize();
            _stored = copy;
        }
    }

    [Fact]
    public void FailedSaveRestoresStartup()
    {
        var startup = new InMemoryAutoStartService();
        var writer = new SettingsWriter(new LockedStore(), new InMemoryCredentialStore(), startup);
        Assert.Throws<IOException>(() => writer.Save(new AppSettings(), new AppSettings { LaunchOnStartup = true }));
        Assert.False(startup.IsEnabled());
    }

    [Fact]
    public void Save_PersistsTrayMenuSize_AndPreservesItAcrossSubsequentGlobalUpdates()
    {
        var store = new InMemorySettingsStore();
        var writer = new SettingsWriter(store, new InMemoryCredentialStore(), new InMemoryAutoStartService());

        var current = store.Load();
        Assert.Equal(TrayMenuSizes.Small, current.TrayMenuSize);

        var withLargeMenu = current.Clone();
        withLargeMenu.TrayMenuSize = TrayMenuSizes.Large;
        writer.Save(current, withLargeMenu);

        var saved = store.Load();
        Assert.Equal(TrayMenuSizes.Large, saved.TrayMenuSize);

        var withOtherChanges = saved.Clone();
        withOtherChanges.PollIntervalSeconds = 120;
        withOtherChanges.SoundEnabled = false;
        writer.Save(saved, withOtherChanges);

        var reloaded = store.Load();
        Assert.Equal(TrayMenuSizes.Large, reloaded.TrayMenuSize);
        Assert.Equal(120, reloaded.PollIntervalSeconds);
        Assert.False(reloaded.SoundEnabled);
    }
}

using System.Globalization;
using System.Text.Json;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.WebView;
using MailChecker.Tests.Fakes;
using Xunit;

namespace MailChecker.Tests;

public sealed class SystemTimeFormatTests
{
    [Fact]
    public void FromCulture_Extracts24HourAnd12HourAndCustomOverrides()
    {
        var ru = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("ru-RU"));
        Assert.Equal("ru-RU", ru.Locale);
        Assert.True(ru.Use24Hour);
        Assert.Equal("00:46", SystemTimeFormat.FormatShortTime(new DateTimeOffset(2026, 12, 25, 0, 46, 0, TimeSpan.Zero), ru));

        var us = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal("en-US", us.Locale);
        Assert.False(us.Use24Hour);
        Assert.False(us.PadHour);
        Assert.Equal("12:46 AM", SystemTimeFormat.FormatShortTime(new DateTimeOffset(2026, 12, 25, 0, 46, 0, TimeSpan.Zero), us));

        // Simulates Windows with en-US locale + custom 24-hour ShortTimePattern override (HH:mm).
        var usCustom24 = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        usCustom24.DateTimeFormat.ShortTimePattern = "HH:mm";
        usCustom24.DateTimeFormat.LongTimePattern = "HH:mm:ss";
        var customInfo = SystemTimeFormat.FromCulture(usCustom24);
        Assert.Equal("en-US", customInfo.Locale);
        Assert.True(customInfo.Use24Hour);
        Assert.True(customInfo.PadHour);
        Assert.Equal("00:46", SystemTimeFormat.FormatShortTime(new DateTimeOffset(2026, 12, 25, 0, 46, 0, TimeSpan.Zero), customInfo));
        Assert.Equal("08:00", SystemTimeFormat.FormatMorningTime(customInfo));

        // Simulates ICU 72+ / CLDR 42+ (Ubuntu 24.04, macOS 15) narrow no-break space before AM/PM.
        var usCldrNnbsp = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        usCldrNnbsp.DateTimeFormat.ShortTimePattern = "h:mm\u202Ftt";
        var nnbspInfo = SystemTimeFormat.FromCulture(usCldrNnbsp);
        Assert.False(nnbspInfo.Use24Hour);
        Assert.False(nnbspInfo.PadHour);
        Assert.Equal("12:46 AM", SystemTimeFormat.FormatShortTime(new DateTimeOffset(2026, 12, 25, 0, 46, 0, TimeSpan.Zero), nnbspInfo));
        Assert.Equal("8:00 AM", SystemTimeFormat.FormatMorningTime(nnbspInfo));
    }

    [Theory]
    [InlineData("HH:mm", true, true)]
    [InlineData("H:mm", true, false)]
    [InlineData("H.mm", true, false)]
    [InlineData("HH 'h' mm", true, true)]
    [InlineData("H \"h\" mm", true, false)]
    [InlineData("\\h HH:mm", true, true)]
    [InlineData("h:mm tt", false, false)]
    [InlineData("hh:mm tt", false, true)]
    [InlineData("tt h:mm", false, false)]
    [InlineData("", true, true)]
    public void InspectHourPattern_IgnoresQuotedLiteralsAndEscapes(string pattern, bool expected24Hour, bool expectedPadHour)
    {
        var (use24Hour, padHour) = SystemTimeFormat.InspectHourPattern(pattern);
        Assert.Equal(expected24Hour, use24Hour);
        Assert.Equal(expectedPadHour, padHour);
    }

    [Fact]
    public void ResolveLinuxTimeCulture_PrefersLcAllThenLcTimeThenFallback()
    {
        var fallbackEnUs = CultureInfo.GetCultureInfo("en-US");

        var fromLcTime = SystemTimeFormat.ResolveLinuxTimeCulture(
            lcAll: null,
            lcTime: "ru_RU.UTF-8",
            fallback: fallbackEnUs);
        Assert.Equal("ru-RU", fromLcTime.Name);
        Assert.True(SystemTimeFormat.FromCulture(fromLcTime).Use24Hour);

        var fromLcAll = SystemTimeFormat.ResolveLinuxTimeCulture(
            lcAll: "en_GB.utf8",
            lcTime: "en_US.UTF-8",
            fallback: fallbackEnUs);
        Assert.Equal("en-GB", fromLcAll.Name);

        var fromPosixC = SystemTimeFormat.ResolveLinuxTimeCulture(
            lcAll: null,
            lcTime: "C.UTF-8",
            fallback: fallbackEnUs);
        Assert.Equal(CultureInfo.InvariantCulture, fromPosixC);
        Assert.True(SystemTimeFormat.FromCulture(fromPosixC).Use24Hour);

        var fromModifier = SystemTimeFormat.ResolveLinuxTimeCulture(
            lcAll: null,
            lcTime: "de_DE.UTF-8@euro",
            fallback: fallbackEnUs);
        Assert.Equal("de-DE", fromModifier.Name);

        var invalidFallsBack = SystemTimeFormat.ResolveLinuxTimeCulture(
            lcAll: null,
            lcTime: "not_a_real_locale_xyz",
            fallback: fallbackEnUs);
        Assert.Equal(fallbackEnUs, invalidFallsBack);
    }

    [Theory]
    [InlineData("dd.MM.yyyy", "dd.MM")]
    [InlineData("d.M.yyyy", "d.M")]
    [InlineData("M/d/yyyy", "M/d")]
    [InlineData("dd/MM/yyyy", "dd/MM")]
    [InlineData("yyyy-MM-dd", "MM-dd")]
    [InlineData("yyyy/M/d", "M/d")]
    public void DeriveMonthDayPattern_StripsYearAndPreservesOrder(string shortDatePattern, string expectedMonthDay)
    {
        Assert.Equal(expectedMonthDay, SystemTimeFormat.DeriveMonthDayPattern(shortDatePattern));
    }

    [Fact]
    public void TrayMenuPauseUntilMorning_AndFormatUntil_FollowSystemClockRegardlessOfUiLanguage()
    {
        var format24 = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("ru-RU"));
        var format12 = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal("Until 08:00", AppStrings.TrayMenuPauseUntilMorning(AppLanguages.English, format24));
        Assert.Equal("До 08:00", AppStrings.TrayMenuPauseUntilMorning(AppLanguages.Russian, format24));
        Assert.Equal("Until 8:00 AM", AppStrings.TrayMenuPauseUntilMorning(AppLanguages.English, format12));
        Assert.Equal("До 8:00 AM", AppStrings.TrayMenuPauseUntilMorning(AppLanguages.Russian, format12));

        var tz = TimeZoneInfo.CreateCustomTimeZone("TestUtc", TimeSpan.Zero, "UTC", "UTC");
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var threeDaysLater = new DateTimeOffset(2026, 12, 27, 8, 30, 0, TimeSpan.Zero);

        Assert.Equal("27.12 08:30", NotificationPauseSchedule.FormatUntil(threeDaysLater, now, AppLanguages.English, tz, format24));
        Assert.Equal("12/27 8:30 AM", NotificationPauseSchedule.FormatUntil(threeDaysLater, now, AppLanguages.Russian, tz, format12));
    }

    [Fact]
    public async Task WebViewBridge_IncludesSystemTimeFormatInBootstrap_AndPushesHostStateChangedOnRefresh()
    {
        var currentFormat = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("ru-RU"));
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);
        var outgoing = new List<string>();

        using var bridge = new WebViewBridge(
            initialSettings: new AppSettings { Language = AppLanguages.English },
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: new StubWebLauncher(),
            coordinator: coordinator,
            logger: NullAppLogger.Instance,
            onSettingsCommitted: (_, _, _) => { },
            onHideWindow: () => { },
            postJsonToUi: outgoing.Add,
            timeFormatProvider: () => currentFormat);

        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        Assert.Single(outgoing);

        using (var doc = JsonDocument.Parse(outgoing[0]))
        {
            var tf = doc.RootElement.GetProperty("payload").GetProperty("host").GetProperty("timeFormat");
            Assert.Equal("ru-RU", tf.GetProperty("locale").GetString());
            Assert.True(tf.GetProperty("use24Hour").GetBoolean());
            Assert.True(tf.GetProperty("padHour").GetBoolean());
            // .NET-only format fields stay out of the IPC JSON payload.
            Assert.False(tf.TryGetProperty("shortTimePattern", out _));
        }

        // Unchanged OS time format does not emit redundant hostStateChanged events.
        outgoing.Clear();
        bridge.RefreshSystemTimeFormat();
        Assert.Empty(outgoing);

        // Changing OS time format pushes hostStateChanged to the live WebView.
        currentFormat = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("en-US"));
        bridge.RefreshSystemTimeFormat();
        Assert.Single(outgoing);

        using (var evt = JsonDocument.Parse(outgoing[0]))
        {
            Assert.Equal("hostStateChanged", evt.RootElement.GetProperty("type").GetString());
            var tf = evt.RootElement.GetProperty("payload").GetProperty("timeFormat");
            Assert.Equal("en-US", tf.GetProperty("locale").GetString());
            Assert.False(tf.GetProperty("use24Hour").GetBoolean());
            Assert.False(tf.GetProperty("padHour").GetBoolean());
        }
    }

    private sealed class StubWebLauncher : IWebLauncher
    {
        public bool TryOpen(string? url, out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }
    }
}

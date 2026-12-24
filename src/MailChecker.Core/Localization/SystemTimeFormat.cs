using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using MailChecker.Core.Services;

namespace MailChecker.Core.Localization;

/// <summary>
/// Snapshot of the operating system's regional time/date formatting preferences.
/// Sent to the embedded WebView (which on Windows/WebView2 otherwise follows UI language
/// instead of Windows Regional Format / custom short-time overrides) and used by native hosts.
/// </summary>
public sealed record SystemTimeFormatInfo(
    string Locale,
    bool Use24Hour,
    bool PadHour,
    [property: JsonIgnore] string ShortTimePattern = "HH:mm",
    [property: JsonIgnore] string LongTimePattern = "HH:mm:ss",
    [property: JsonIgnore] string ShortDatePattern = "dd.MM.yyyy",
    [property: JsonIgnore] string TimeSeparator = ":",
    [property: JsonIgnore] string DateSeparator = ".",
    [property: JsonIgnore] string AmDesignator = "AM",
    [property: JsonIgnore] string PmDesignator = "PM");

/// <summary>
/// Reads and formats time using the OS regional settings rather than the app's UI language.
/// - Windows: <see cref="CultureInfo.CurrentCulture"/> reflects Windows Regional Format and
///   per-user Control Panel short/long time overrides (e.g. en-US UI with ru-RU or custom HH:mm).
/// - macOS: <see cref="CultureInfo.CurrentCulture"/> reflects macOS locale and 24-hour preference.
/// - Linux: honors POSIX <c>LC_ALL</c> then <c>LC_TIME</c> before falling back to
///   <see cref="CultureInfo.CurrentCulture"/> (since .NET on Linux ignores <c>LC_TIME</c>).
/// </summary>
public static class SystemTimeFormat
{
    public static SystemTimeFormatInfo GetCurrent() =>
        FromCulture(ResolveCurrentCulture());

    public static void RefreshSystemCache()
    {
        try
        {
            CultureInfo.CurrentCulture.ClearCachedData();
        }
        catch
        {
            // Best-effort refresh when OS regional settings change at runtime.
        }
    }

    public static CultureInfo ResolveCurrentCulture()
    {
        if (OperatingSystem.IsLinux())
        {
            return ResolveLinuxTimeCulture(
                Environment.GetEnvironmentVariable("LC_ALL"),
                Environment.GetEnvironmentVariable("LC_TIME"),
                CultureInfo.CurrentCulture);
        }

        return CultureInfo.CurrentCulture;
    }

    public static CultureInfo ResolveLinuxTimeCulture(
        string? lcAll,
        string? lcTime,
        CultureInfo fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);

        if (TryParsePosixLocale(lcAll, out var allCulture))
        {
            return allCulture!;
        }

        if (TryParsePosixLocale(lcTime, out var timeCulture))
        {
            return timeCulture!;
        }

        return fallback;
    }

    public static bool TryParsePosixLocale(string? posixLocale, out CultureInfo? culture)
    {
        culture = null;
        if (string.IsNullOrWhiteSpace(posixLocale))
        {
            return false;
        }

        var trimmed = posixLocale.Trim();
        var withoutEncoding = trimmed.Split('.', 2)[0];
        var baseName = withoutEncoding.Split('@', 2)[0].Trim();
        if (string.IsNullOrEmpty(baseName))
        {
            return false;
        }

        if (string.Equals(baseName, "C", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(baseName, "POSIX", StringComparison.OrdinalIgnoreCase))
        {
            culture = CultureInfo.InvariantCulture;
            return true;
        }

        var parts = baseName.Split('_');
        if (parts.Length is < 1 or > 3 || parts.Any(static p => p.Length == 0))
        {
            return false;
        }

        var bcp47 = string.Join('-', parts);
        try
        {
            var candidate = CultureInfo.GetCultureInfo(bcp47, predefinedOnly: true);
            if (candidate.LCID == CultureInfo.InvariantCulture.LCID &&
                !string.IsNullOrEmpty(candidate.Name))
            {
                return false;
            }

            culture = candidate;
            return true;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }

    public static SystemTimeFormatInfo FromCulture(CultureInfo? culture)
    {
        var effective = culture ?? CultureInfo.InvariantCulture;
        var dtf = effective.DateTimeFormat;
        var shortTime = string.IsNullOrWhiteSpace(dtf.ShortTimePattern) ? "HH:mm" : dtf.ShortTimePattern;
        var longTime = string.IsNullOrWhiteSpace(dtf.LongTimePattern) ? "HH:mm:ss" : dtf.LongTimePattern;
        var shortDate = string.IsNullOrWhiteSpace(dtf.ShortDatePattern) ? "dd.MM.yyyy" : dtf.ShortDatePattern;

        var (use24Hour, padHour) = InspectHourPattern(shortTime);

        return new SystemTimeFormatInfo(
            Locale: effective.Name,
            Use24Hour: use24Hour,
            PadHour: padHour,
            ShortTimePattern: shortTime,
            LongTimePattern: longTime,
            ShortDatePattern: shortDate,
            TimeSeparator: string.IsNullOrEmpty(dtf.TimeSeparator) ? ":" : dtf.TimeSeparator,
            DateSeparator: string.IsNullOrEmpty(dtf.DateSeparator) ? "." : dtf.DateSeparator,
            AmDesignator: dtf.AMDesignator ?? string.Empty,
            PmDesignator: dtf.PMDesignator ?? string.Empty);
    }

    /// <summary>
    /// Inspects a .NET custom time pattern outside quoted literals and backslash escapes
    /// to determine whether it uses 24-hour ('H') or 12-hour ('h') clocks and zero-padded hours.
    /// </summary>
    public static (bool Use24Hour, bool PadHour) InspectHourPattern(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return (true, true);
        }

        var inSingleQuote = false;
        var inDoubleQuote = false;
        var escaped = false;

        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (ch == '\\' && !inSingleQuote && !inDoubleQuote)
            {
                escaped = true;
                continue;
            }

            if (ch == '\'' && !inDoubleQuote)
            {
                inSingleQuote = !inSingleQuote;
                continue;
            }

            if (ch == '"' && !inSingleQuote)
            {
                inDoubleQuote = !inDoubleQuote;
                continue;
            }

            if (inSingleQuote || inDoubleQuote)
            {
                continue;
            }

            if (ch == 'H' || ch == 'h')
            {
                var count = 1;
                while (i + count < pattern.Length && pattern[i + count] == ch)
                {
                    count++;
                }

                return (Use24Hour: ch == 'H', PadHour: count >= 2);
            }
        }

        return (true, true);
    }

    public static string FormatShortTime(DateTimeOffset localTime, SystemTimeFormatInfo? format = null)
    {
        var effective = format ?? GetCurrent();
        var dtf = BuildDateTimeFormatInfo(effective);
        return NormalizeSpace(localTime.ToString(effective.ShortTimePattern, dtf));
    }

    public static string FormatMorningTime(SystemTimeFormatInfo? format = null)
    {
        var sample = new DateTimeOffset(2000, 1, 1, NotificationPauseSchedule.MorningResumeHour, 0, 0, TimeSpan.Zero);
        return FormatShortTime(sample, format);
    }

    public static string FormatShortMonthDay(DateTimeOffset localTime, SystemTimeFormatInfo? format = null)
    {
        var effective = format ?? GetCurrent();
        var dtf = BuildDateTimeFormatInfo(effective);
        var pattern = DeriveMonthDayPattern(effective.ShortDatePattern);
        return NormalizeSpace(localTime.ToString(pattern, dtf));
    }

    private static string NormalizeSpace(string value) =>
        value.Replace('\u202F', ' ').Replace('\u00A0', ' ');

    public static string DeriveMonthDayPattern(string? shortDatePattern)
    {
        if (string.IsNullOrWhiteSpace(shortDatePattern))
        {
            return "dd.MM";
        }

        // Remove year tokens (y, yy, yyyy) and any immediately adjacent separator while keeping
        // the regional day/month order and separator (e.g. dd.MM.yyyy -> dd.MM, M/d/yyyy -> M/d,
        // yyyy-MM-dd -> MM-dd, dd/MM/yyyy -> dd/MM).
        var tokens = new List<(string Text, bool IsField, char FieldKind)>();
        var inSingle = false;
        var inDouble = false;
        var escaped = false;
        var literal = new StringBuilder();

        void FlushLiteral()
        {
            if (literal.Length > 0)
            {
                tokens.Add((literal.ToString(), false, '\0'));
                literal.Clear();
            }
        }

        for (var i = 0; i < shortDatePattern.Length; i++)
        {
            var ch = shortDatePattern[i];
            if (escaped)
            {
                literal.Append('\\').Append(ch);
                escaped = false;
                continue;
            }

            if (ch == '\\' && !inSingle && !inDouble)
            {
                escaped = true;
                continue;
            }

            if (ch == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                literal.Append(ch);
                continue;
            }

            if (ch == '"' && !inSingle)
            {
                inDouble = !inDouble;
                literal.Append(ch);
                continue;
            }

            if (!inSingle && !inDouble && (ch == 'y' || ch == 'M' || ch == 'd' || ch == 'g'))
            {
                FlushLiteral();
                var start = i;
                while (i + 1 < shortDatePattern.Length && shortDatePattern[i + 1] == ch)
                {
                    i++;
                }

                tokens.Add((shortDatePattern.Substring(start, i - start + 1), true, ch));
            }
            else
            {
                literal.Append(ch);
            }
        }

        FlushLiteral();

        var firstKept = tokens.FindIndex(t => t.IsField && (t.FieldKind == 'd' || t.FieldKind == 'M'));
        var lastKept = tokens.FindLastIndex(t => t.IsField && (t.FieldKind == 'd' || t.FieldKind == 'M'));
        if (firstKept < 0 || lastKept < firstKept)
        {
            return "dd.MM";
        }

        var result = new StringBuilder();
        for (var i = firstKept; i <= lastKept; i++)
        {
            var token = tokens[i];
            if (token.IsField && token.FieldKind != 'd' && token.FieldKind != 'M')
            {
                continue;
            }

            result.Append(token.Text);
        }

        var built = result.ToString().Trim();
        return string.IsNullOrEmpty(built) ? "dd.MM" : built;
    }

    private static DateTimeFormatInfo BuildDateTimeFormatInfo(SystemTimeFormatInfo info)
    {
        DateTimeFormatInfo dtf;
        if (!string.IsNullOrWhiteSpace(info.Locale))
        {
            try
            {
                dtf = (DateTimeFormatInfo)CultureInfo.GetCultureInfo(info.Locale).DateTimeFormat.Clone();
            }
            catch (CultureNotFoundException)
            {
                dtf = (DateTimeFormatInfo)CultureInfo.InvariantCulture.DateTimeFormat.Clone();
            }
        }
        else
        {
            dtf = (DateTimeFormatInfo)CultureInfo.InvariantCulture.DateTimeFormat.Clone();
        }

        dtf.ShortTimePattern = info.ShortTimePattern;
        dtf.LongTimePattern = info.LongTimePattern;
        dtf.ShortDatePattern = info.ShortDatePattern;
        dtf.TimeSeparator = info.TimeSeparator;
        dtf.DateSeparator = info.DateSeparator;
        dtf.AMDesignator = info.AmDesignator;
        dtf.PMDesignator = info.PmDesignator;
        return dtf;
    }
}

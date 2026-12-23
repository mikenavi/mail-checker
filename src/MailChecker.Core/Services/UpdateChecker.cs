using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MailChecker.Core.Localization;

namespace MailChecker.Core.Services;

public enum UpdateCheckStatus
{
    UpToDate = 0,
    UpdateAvailable = 1,
    NoStableRelease = 2,
    RateLimited = 3,
    Timeout = 4,
    NetworkError = 5,
    InvalidResponse = 6
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    DateTimeOffset? PublishedAtUtc,
    DateTimeOffset CheckedAtUtc,
    string Message);

public interface IUpdateChecker
{
    string CurrentVersion { get; }

    Task<UpdateCheckResult> CheckForUpdatesAsync(
        string? language,
        CancellationToken cancellationToken);
}

public static class AppVersionInfo
{
    public static string GetCurrentVersion(Assembly? assembly = null)
    {
        var target = assembly ?? typeof(AppVersionInfo).Assembly;
        var informational = target
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            var clean = (plusIndex >= 0 ? informational[..plusIndex] : informational).Trim();
            if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean[1..];
            }

            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean;
            }
        }

        var v = target.GetName().Version;
        if (v is not null)
        {
            var patch = v.Build >= 0 ? v.Build : 0;
            return $"{v.Major}.{v.Minor}.{patch}";
        }

        return "0.0.0";
    }
}

public readonly record struct SemanticVersion(
    int Major,
    int Minor,
    int Patch,
    string? Prerelease) : IComparable<SemanticVersion>
{
    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    public string NormalizedString =>
        IsPrerelease
            ? $"{Major}.{Minor}.{Patch}-{Prerelease}"
            : $"{Major}.{Minor}.{Patch}";

    public static bool TryParse(string? raw, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var span = raw.Trim();
        if (span.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            span = span[1..];
        }

        if (span.Length == 0 || span.Length > 64)
        {
            return false;
        }

        var plusIndex = span.IndexOf('+');
        if (plusIndex >= 0)
        {
            span = span[..plusIndex];
        }

        string? prerelease = null;
        var dashIndex = span.IndexOf('-');
        if (dashIndex >= 0)
        {
            prerelease = span[(dashIndex + 1)..];
            span = span[..dashIndex];
            if (string.IsNullOrWhiteSpace(prerelease))
            {
                return false;
            }
        }

        var parts = span.Split('.');
        if (parts.Length is < 2 or > 3)
        {
            return false;
        }

        if (!TryParsePart(parts[0], out var major) ||
            !TryParsePart(parts[1], out var minor))
        {
            return false;
        }

        var patch = 0;
        if (parts.Length == 3 && !TryParsePart(parts[2], out patch))
        {
            return false;
        }

        version = new SemanticVersion(major, minor, patch, prerelease);
        return true;
    }

    public int CompareTo(SemanticVersion other)
    {
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        if (!IsPrerelease && !other.IsPrerelease) return 0;
        if (!IsPrerelease && other.IsPrerelease) return 1;
        if (IsPrerelease && !other.IsPrerelease) return -1;

        return ComparePrerelease(Prerelease!, other.Prerelease!);
    }

    private static bool TryParsePart(string part, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(part) || (part.Length > 1 && part[0] == '0'))
        {
            return false;
        }

        foreach (var ch in part)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static int ComparePrerelease(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        var count = Math.Min(leftParts.Length, rightParts.Length);

        for (var i = 0; i < count; i++)
        {
            var lp = leftParts[i];
            var rp = rightParts[i];
            var lNum = int.TryParse(lp, NumberStyles.None, CultureInfo.InvariantCulture, out var lv);
            var rNum = int.TryParse(rp, NumberStyles.None, CultureInfo.InvariantCulture, out var rv);

            int cmp;
            if (lNum && rNum)
            {
                cmp = lv.CompareTo(rv);
            }
            else if (lNum != rNum)
            {
                cmp = lNum ? -1 : 1;
            }
            else
            {
                cmp = string.CompareOrdinal(lp, rp);
            }

            if (cmp != 0)
            {
                return cmp;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }
}

/// <summary>
/// Strictly validates links pointing to public GitHub Releases of mikenavi/mail-checker.
/// Prevents opening untrusted hosts, non-HTTPS schemes, credentials in URLs, or path traversal.
/// </summary>
public static class TrustedReleaseUrlValidator
{
    public const string RepositoryOwner = "mikenavi";
    public const string RepositoryName = "mail-checker";
    public const string ReleasesBaseUrl = "https://github.com/mikenavi/mail-checker/releases";
    public const string LatestReleasePageUrl = "https://github.com/mikenavi/mail-checker/releases/latest";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/mikenavi/mail-checker/releases/latest";

    private const string RequiredPathPrefix = "/mikenavi/mail-checker/releases";

    public static bool TryValidate(
        string? rawUrl,
        out Uri? validatedUri,
        out string? errorMessage,
        string? language = null)
    {
        validatedUri = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorMessage = AppStrings.UntrustedReleaseUrl(language);
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.Contains('\\', StringComparison.Ordinal) ||
            trimmed.Contains('\0', StringComparison.Ordinal))
        {
            errorMessage = AppStrings.UntrustedReleaseUrl(language);
            return false;
        }

        // Uri normalizes dot segments before exposing AbsolutePath.
        if (Uri.UnescapeDataString(trimmed).Split('/').Any(segment => segment is "." or "..") ||
            !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            errorMessage = AppStrings.UntrustedReleaseUrl(language);
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            errorMessage = AppStrings.UntrustedReleaseUrl(language);
            return false;
        }

        string decodedPath;
        try
        {
            decodedPath = Uri.UnescapeDataString(uri.AbsolutePath);
        }
        catch
        {
            errorMessage = AppStrings.UntrustedReleaseUrl(language);
            return false;
        }

        if (decodedPath.Contains('\\', StringComparison.Ordinal) ||
            decodedPath.Contains('\0', StringComparison.Ordinal))
        {
            errorMessage = AppStrings.UntrustedReleaseUrl(language);
            return false;
        }

        var normalizedPath = decodedPath.TrimEnd('/');
        var segments = normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Accept:
        // - /mikenavi/mail-checker/releases
        // - /mikenavi/mail-checker/releases/latest
        // - /mikenavi/mail-checker/releases/tag/<tag>
        if (segments.Length < 3 ||
            !string.Equals(segments[0], RepositoryOwner, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(segments[1], RepositoryName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(segments[2], "releases", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = AppStrings.UntrustedReleaseUrl(language);
            return false;
        }

        if (segments.Length == 3)
        {
            validatedUri = new Uri(ReleasesBaseUrl, UriKind.Absolute);
            return true;
        }

        if (segments.Length == 4 && string.Equals(segments[3], "latest", StringComparison.OrdinalIgnoreCase))
        {
            validatedUri = new Uri(LatestReleasePageUrl, UriKind.Absolute);
            return true;
        }

        if (segments.Length == 5 &&
            string.Equals(segments[3], "tag", StringComparison.OrdinalIgnoreCase) &&
            IsSafeTagSegment(segments[4]))
        {
            validatedUri = new Uri(
                $"https://github.com{RequiredPathPrefix}/tag/{Uri.EscapeDataString(segments[4])}",
                UriKind.Absolute);
            return true;
        }

        errorMessage = AppStrings.UntrustedReleaseUrl(language);
        return false;
    }

    private static bool IsSafeTagSegment(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 64)
        {
            return false;
        }

        foreach (var ch in tag)
        {
            var ok = (ch is >= 'a' and <= 'z') ||
                     (ch is >= 'A' and <= 'Z') ||
                     (ch is >= '0' and <= '9') ||
                     ch is '.' or '-' or '_' or '+';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Manual GitHub Releases update checker for mikenavi/mail-checker.
/// Sends zero account or mailbox data, never downloads or installs binaries automatically,
/// and validates release links strictly via TrustedReleaseUrlValidator.
/// </summary>
public sealed class GitHubReleaseUpdateChecker : IUpdateChecker, IDisposable
{
    public const int MaxResponseBytes = 512 * 1024;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly TimeSpan _timeout;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _endpointUrl;

    public string CurrentVersion { get; }

    public GitHubReleaseUpdateChecker(
        HttpMessageHandler? handler = null,
        string? currentVersion = null,
        TimeSpan? timeout = null,
        Func<DateTimeOffset>? clock = null,
        string? endpointUrl = null)
    {
        CurrentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? AppVersionInfo.GetCurrentVersion()
            : currentVersion.Trim().TrimStart('v', 'V');
        _timeout = timeout > TimeSpan.Zero ? timeout.Value : DefaultTimeout;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _endpointUrl = string.IsNullOrWhiteSpace(endpointUrl)
            ? TrustedReleaseUrlValidator.LatestReleaseApiUrl
            : endpointUrl;

        _httpClient = handler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            })
            : new HttpClient(handler, disposeHandler: false);
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _ownsHttpClient = true;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string? language,
        CancellationToken cancellationToken)
    {
        var checkedAtUtc = _clock().ToUniversalTime();
        using var timeoutCts = new CancellationTokenSource(_timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _endpointUrl);
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("MailChecker", SanitizeUserAgentVersion(CurrentVersion)));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                linkedCts.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NoStableRelease,
                    CurrentVersion,
                    LatestVersion: null,
                    ReleaseUrl: TrustedReleaseUrlValidator.ReleasesBaseUrl,
                    PublishedAtUtc: null,
                    CheckedAtUtc: checkedAtUtc,
                    Message: AppStrings.UpdateErrorNoStableRelease(language));
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.RateLimited,
                    CurrentVersion,
                    LatestVersion: null,
                    ReleaseUrl: TrustedReleaseUrlValidator.LatestReleasePageUrl,
                    PublishedAtUtc: null,
                    CheckedAtUtc: checkedAtUtc,
                    Message: AppStrings.UpdateErrorRateLimited(language));
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.NetworkError,
                    CurrentVersion,
                    LatestVersion: null,
                    ReleaseUrl: null,
                    PublishedAtUtc: null,
                    CheckedAtUtc: checkedAtUtc,
                    Message: AppStrings.UpdateErrorNetwork(language));
            }

            var json = await ReadBoundedResponseStringAsync(response.Content, linkedCts.Token).ConfigureAwait(false);
            if (json is null)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.InvalidResponse,
                    CurrentVersion,
                    LatestVersion: null,
                    ReleaseUrl: null,
                    PublishedAtUtc: null,
                    CheckedAtUtc: checkedAtUtc,
                    Message: AppStrings.UpdateErrorInvalidResponse(language));
            }

            return ParseReleasePayload(json, checkedAtUtc, language);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Timeout,
                CurrentVersion,
                LatestVersion: null,
                ReleaseUrl: null,
                PublishedAtUtc: null,
                CheckedAtUtc: checkedAtUtc,
                Message: AppStrings.UpdateErrorTimeout(language));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.NetworkError,
                CurrentVersion,
                LatestVersion: null,
                ReleaseUrl: null,
                PublishedAtUtc: null,
                CheckedAtUtc: checkedAtUtc,
                Message: AppStrings.UpdateErrorNetwork(language));
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.InvalidResponse,
                CurrentVersion,
                LatestVersion: null,
                ReleaseUrl: null,
                PublishedAtUtc: null,
                CheckedAtUtc: checkedAtUtc,
                Message: AppStrings.UpdateErrorInvalidResponse(language));
        }
        catch
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.NetworkError,
                CurrentVersion,
                LatestVersion: null,
                ReleaseUrl: null,
                PublishedAtUtc: null,
                CheckedAtUtc: checkedAtUtc,
                Message: AppStrings.UpdateErrorNetwork(language));
        }
    }

    private UpdateCheckResult ParseReleasePayload(string json, DateTimeOffset checkedAtUtc, string? language)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return InvalidResponse(checkedAtUtc, language);
        }

        if (TryGetBool(root, "draft", out var isDraft) && isDraft)
        {
            return NoStableRelease(checkedAtUtc, language);
        }

        if (TryGetBool(root, "prerelease", out var isPrerelease) && isPrerelease)
        {
            return NoStableRelease(checkedAtUtc, language);
        }

        var tagName = TryGetString(root, "tag_name");
        if (!SemanticVersion.TryParse(tagName, out var latestVersion) || latestVersion.IsPrerelease)
        {
            return InvalidResponse(checkedAtUtc, language);
        }

        var rawHtmlUrl = TryGetString(root, "html_url");
        if (!TrustedReleaseUrlValidator.TryValidate(rawHtmlUrl, out var validatedUrl, out _, language) ||
            validatedUrl is null)
        {
            return InvalidResponse(checkedAtUtc, language);
        }

        DateTimeOffset? publishedAtUtc = null;
        var publishedRaw = TryGetString(root, "published_at");
        if (!string.IsNullOrWhiteSpace(publishedRaw) &&
            DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedDate))
        {
            publishedAtUtc = parsedDate;
        }

        var hasCurrentSemVer = SemanticVersion.TryParse(CurrentVersion, out var currentSemVer);
        var updateAvailable = hasCurrentSemVer
            ? latestVersion.CompareTo(currentSemVer) > 0
            : !string.Equals(latestVersion.NormalizedString, CurrentVersion, StringComparison.OrdinalIgnoreCase);

        if (updateAvailable)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                CurrentVersion,
                LatestVersion: latestVersion.NormalizedString,
                ReleaseUrl: validatedUrl.AbsoluteUri,
                PublishedAtUtc: publishedAtUtc,
                CheckedAtUtc: checkedAtUtc,
                Message: AppStrings.UpdateStatusAvailable(latestVersion.NormalizedString, language));
        }

        return new UpdateCheckResult(
            UpdateCheckStatus.UpToDate,
            CurrentVersion,
            LatestVersion: latestVersion.NormalizedString,
            ReleaseUrl: validatedUrl.AbsoluteUri,
            PublishedAtUtc: publishedAtUtc,
            CheckedAtUtc: checkedAtUtc,
            Message: AppStrings.UpdateStatusUpToDate(CurrentVersion, language));
    }

    private UpdateCheckResult NoStableRelease(DateTimeOffset checkedAtUtc, string? language) =>
        new(
            UpdateCheckStatus.NoStableRelease,
            CurrentVersion,
            LatestVersion: null,
            ReleaseUrl: TrustedReleaseUrlValidator.ReleasesBaseUrl,
            PublishedAtUtc: null,
            CheckedAtUtc: checkedAtUtc,
            Message: AppStrings.UpdateErrorNoStableRelease(language));

    private UpdateCheckResult InvalidResponse(DateTimeOffset checkedAtUtc, string? language) =>
        new(
            UpdateCheckStatus.InvalidResponse,
            CurrentVersion,
            LatestVersion: null,
            ReleaseUrl: null,
            PublishedAtUtc: null,
            CheckedAtUtc: checkedAtUtc,
            Message: AppStrings.UpdateErrorInvalidResponse(language));

    private static async Task<string?> ReadBoundedResponseStringAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength is > MaxResponseBytes)
        {
            return null;
        }

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxResponseBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool TryGetBool(JsonElement obj, string name, out bool value)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = prop.GetBoolean();
            return true;
        }

        value = false;
        return false;
    }

    private static string SanitizeUserAgentVersion(string version)
    {
        var sb = new StringBuilder(version.Length);
        foreach (var ch in version)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : "1.0.0";
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}

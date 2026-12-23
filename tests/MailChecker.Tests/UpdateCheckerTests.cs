using System.Net;
using System.Text;
using MailChecker.Core.Localization;
using MailChecker.Core.Services;
using Xunit;

namespace MailChecker.Tests;

public sealed class UpdateCheckerTests
{
    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastRequest = request;
            return handler(request, cancellationToken);
        }
    }

    [Theory]
    [InlineData("1.2.0", "1.3.0", -1)]
    [InlineData("v1.2.0", "1.2.0", 0)]
    [InlineData("1.10.0", "1.2.9", 1)]
    [InlineData("1.2.0-rc.1", "1.2.0", -1)]
    [InlineData("1.2.0", "1.2.0-beta.2", 1)]
    [InlineData("2.0", "2.0.0", 0)]
    public void SemanticVersion_ParsesAndComparesVersions(string leftRaw, string rightRaw, int expectedSign)
    {
        Assert.True(SemanticVersion.TryParse(leftRaw, out var left));
        Assert.True(SemanticVersion.TryParse(rightRaw, out var right));
        Assert.Equal(expectedSign, Math.Sign(left.CompareTo(right)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-version")]
    [InlineData("01.2.0")]
    [InlineData("1.2.0-")]
    [InlineData("1")]
    [InlineData("1.2.3.4")]
    public void SemanticVersion_RejectsInvalidStrings(string? raw)
    {
        Assert.False(SemanticVersion.TryParse(raw, out _));
    }

    [Theory]
    [InlineData("https://github.com/mikenavi/mail-checker/releases", true)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/", true)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/latest", true)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0", true)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/tag/1.3.0", true)]
    [InlineData("http://github.com/mikenavi/mail-checker/releases/latest", false)]
    [InlineData("https://evil.github.com/mikenavi/mail-checker/releases/latest", false)]
    [InlineData("https://github.com.evil.test/mikenavi/mail-checker/releases/latest", false)]
    [InlineData("https://github.com/other/mail-checker/releases/latest", false)]
    [InlineData("https://github.com/mikenavi/other-repo/releases/latest", false)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/download/v1.3.0/MailChecker.exe", false)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0?redirect=evil", false)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0#frag", false)]
    [InlineData("https://user@github.com/mikenavi/mail-checker/releases/latest", false)]
    [InlineData("https://github.com:8443/mikenavi/mail-checker/releases/latest", false)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/tag/..", false)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/tag/%2e%2e", false)]
    [InlineData("https://github.com/mikenavi/mail-checker/releases/tag/v1%2f..%2f..", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    public void TrustedReleaseUrlValidator_AllowsOnlyOfficialMikenaviMailCheckerReleasePages(string url, bool expected)
    {
        var valid = TrustedReleaseUrlValidator.TryValidate(url, out var uri, out var error, AppLanguages.English);
        Assert.Equal(expected, valid);
        Assert.Equal(expected, uri is not null);
        Assert.Equal(!expected, !string.IsNullOrEmpty(error));
    }

    [Fact]
    public async Task GitHubReleaseUpdateChecker_DetectsUpdateAvailable_AndSendsNoAccountData()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        using var handler = new StubHttpMessageHandler((_, _) =>
        {
            const string payload = """
                {
                  "tag_name": "v1.3.0",
                  "html_url": "https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0",
                  "draft": false,
                  "prerelease": false,
                  "published_at": "2026-12-23T18:30:00Z"
                }
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        });

        using var checker = new GitHubReleaseUpdateChecker(
            handler: handler,
            currentVersion: "1.2.0",
            timeout: TimeSpan.FromSeconds(5),
            clock: () => fixedNow);

        var result = await checker.CheckForUpdatesAsync(AppLanguages.English, CancellationToken.None);

        Assert.Equal(1, handler.RequestCount);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.Equal(TrustedReleaseUrlValidator.LatestReleaseApiUrl, handler.LastRequest.RequestUri?.AbsoluteUri);
        Assert.Null(handler.LastRequest.Content);
        Assert.Null(handler.LastRequest.Headers.Authorization);
        Assert.Contains("MailChecker/1.2.0", handler.LastRequest.Headers.UserAgent.ToString(), StringComparison.Ordinal);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("1.2.0", result.CurrentVersion);
        Assert.Equal("1.3.0", result.LatestVersion);
        Assert.Equal("https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0", result.ReleaseUrl);
        Assert.Equal(fixedNow, result.CheckedAtUtc);
        Assert.NotNull(result.PublishedAtUtc);
    }

    [Fact]
    public async Task GitHubReleaseUpdateChecker_ReportsUpToDate_WhenLatestMatchesCurrent()
    {
        using var handler = new StubHttpMessageHandler((_, _) =>
        {
            const string payload = """
                {
                  "tag_name": "v1.2.0",
                  "html_url": "https://github.com/mikenavi/mail-checker/releases/tag/v1.2.0",
                  "draft": false,
                  "prerelease": false
                }
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        });

        using var checker = new GitHubReleaseUpdateChecker(handler: handler, currentVersion: "1.2.0");
        var result = await checker.CheckForUpdatesAsync(AppLanguages.Russian, CancellationToken.None);

        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.Equal("1.2.0", result.CurrentVersion);
        Assert.Equal("1.2.0", result.LatestVersion);
        Assert.Contains("1.2.0", result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"tag_name":"v1.3.0-rc.1","html_url":"https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0-rc.1","draft":false,"prerelease":true}""", UpdateCheckStatus.NoStableRelease)]
    [InlineData("""{"tag_name":"v1.3.0","html_url":"https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0","draft":true,"prerelease":false}""", UpdateCheckStatus.NoStableRelease)]
    [InlineData("""{"tag_name":"v1.3.0-beta.1","html_url":"https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0-beta.1","draft":false,"prerelease":false}""", UpdateCheckStatus.InvalidResponse)]
    [InlineData("""{"tag_name":"v1.3.0","html_url":"https://evil.example/releases/tag/v1.3.0","draft":false,"prerelease":false}""", UpdateCheckStatus.InvalidResponse)]
    [InlineData("""{"tag_name":"v1.3.0","html_url":"https://github.com/other/mail-checker/releases/tag/v1.3.0","draft":false,"prerelease":false}""", UpdateCheckStatus.InvalidResponse)]
    [InlineData("{ broken json", UpdateCheckStatus.InvalidResponse)]
    public async Task GitHubReleaseUpdateChecker_RejectsPrereleaseDraftUntrustedUrlAndMalformedJson(
        string payload,
        UpdateCheckStatus expectedStatus)
    {
        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            }));

        using var checker = new GitHubReleaseUpdateChecker(handler: handler, currentVersion: "1.2.0");
        var result = await checker.CheckForUpdatesAsync(AppLanguages.English, CancellationToken.None);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Null(result.LatestVersion);
        if (result.ReleaseUrl is not null)
        {
            Assert.True(TrustedReleaseUrlValidator.TryValidate(result.ReleaseUrl, out _, out _));
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, UpdateCheckStatus.NoStableRelease)]
    [InlineData(HttpStatusCode.Forbidden, UpdateCheckStatus.RateLimited)]
    [InlineData(HttpStatusCode.TooManyRequests, UpdateCheckStatus.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, UpdateCheckStatus.NetworkError)]
    public async Task GitHubReleaseUpdateChecker_MapsHttpErrorsCleanly(
        HttpStatusCode statusCode,
        UpdateCheckStatus expectedStatus)
    {
        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)));

        using var checker = new GitHubReleaseUpdateChecker(handler: handler, currentVersion: "1.2.0");
        var result = await checker.CheckForUpdatesAsync(AppLanguages.English, CancellationToken.None);

        Assert.Equal(expectedStatus, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public async Task GitHubReleaseUpdateChecker_HandlesNetworkErrorAndTimeout()
    {
        using var failingHandler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("dns failed"));
        using var failingChecker = new GitHubReleaseUpdateChecker(handler: failingHandler, currentVersion: "1.2.0");
        var netResult = await failingChecker.CheckForUpdatesAsync(AppLanguages.English, CancellationToken.None);
        Assert.Equal(UpdateCheckStatus.NetworkError, netResult.Status);

        using var slowHandler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var timeoutChecker = new GitHubReleaseUpdateChecker(
            handler: slowHandler,
            currentVersion: "1.2.0",
            timeout: TimeSpan.FromMilliseconds(50));

        var timeoutResult = await timeoutChecker.CheckForUpdatesAsync(AppLanguages.Russian, CancellationToken.None);
        Assert.Equal(UpdateCheckStatus.Timeout, timeoutResult.Status);
        Assert.Contains("время ожидания", timeoutResult.Message, StringComparison.OrdinalIgnoreCase);
    }
}

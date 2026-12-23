using MailChecker.Core.Localization;

namespace MailChecker.Core.Security;

/// <summary>
/// Проверяет пользовательские ссылки веб-почты, разрешая только безопасные схемы http/https.
/// </summary>
public static class WebUrlValidator
{
    public static bool TryValidate(string? rawUrl, out Uri? validatedUri, out string? errorMessage) =>
        TryValidate(rawUrl, out validatedUri, out errorMessage, language: null);

    public static bool TryValidate(string? rawUrl, out Uri? validatedUri, out string? errorMessage, string? language)
    {
        validatedUri = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorMessage = AppStrings.UrlNotSpecified(language);
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            errorMessage = AppStrings.UrlMustBeAbsolute(language);
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = AppStrings.UrlOnlyHttpHttps(language);
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            errorMessage = AppStrings.UrlMissingHost(language);
            return false;
        }

        validatedUri = uri;
        return true;
    }
}

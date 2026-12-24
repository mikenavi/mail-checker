using System.Reflection;

namespace MailChecker.Core.WebView;

/// <summary>
/// Serves embedded frontend assets (EmbeddedResource) over a virtual origin without starting a local HTTP server.
/// On Windows (WebView2) uses https://app.mailchecker.local; on Linux (WebKitGTK) uses mailchecker://app.mailchecker.local.
/// </summary>
public sealed class EmbeddedWebAssets
{
    public const string VirtualHostName = "app.mailchecker.local";
    public const string VirtualOrigin = "https://app.mailchecker.local";
    public const string EntryUrl = "https://app.mailchecker.local/index.html";

    public const string LinuxScheme = "mailchecker";
    public const string LinuxVirtualOrigin = "mailchecker://app.mailchecker.local";
    public const string LinuxEntryUrl = "mailchecker://app.mailchecker.local/index.html";

    public const string MacScheme = "mailchecker";
    public const string MacVirtualOrigin = "mailchecker://app.mailchecker.local";
    public const string MacEntryUrl = "mailchecker://app.mailchecker.local/index.html";

    public const string DefaultResourcePrefix = "MailChecker.App.WebDist.";
    public const string LinuxResourcePrefix = "MailChecker.Linux.WebDist.";
    public const string MacResourcePrefix = "MailChecker.Mac.WebDist.";

    public const string ContentSecurityPolicy =
        "default-src 'none'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; " +
        "font-src 'self'; " +
        "connect-src 'none'; " +
        "media-src 'none'; " +
        "object-src 'none'; " +
        "frame-src 'none'; " +
        "worker-src 'none'; " +
        "child-src 'none'; " +
        "form-action 'none'; " +
        "base-uri 'none'; " +
        "frame-ancestors 'none'";

    private readonly Assembly _assembly;
    private readonly Dictionary<string, string> _resourceMap;

    public string AllowedScheme { get; }

    public string EntryPointUrl => $"{AllowedScheme}://{VirtualHostName}/index.html";

    public EmbeddedWebAssets(
        Assembly? assembly = null,
        string resourcePrefix = DefaultResourcePrefix,
        string allowedScheme = "https")
    {
        _assembly = assembly ?? Assembly.GetEntryAssembly() ?? typeof(EmbeddedWebAssets).Assembly;
        AllowedScheme = string.IsNullOrWhiteSpace(allowedScheme) ? Uri.UriSchemeHttps : allowedScheme.Trim();

        var prefix = string.IsNullOrWhiteSpace(resourcePrefix) ? DefaultResourcePrefix : resourcePrefix;
        _resourceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var manifestName in _assembly.GetManifestResourceNames())
        {
            if (!manifestName.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var relative = manifestName[prefix.Length..]
                .Replace('\\', '/')
                .TrimStart('/');

            if (!string.IsNullOrEmpty(relative))
            {
                _resourceMap[relative] = manifestName;
            }
        }
    }

    public bool HasIndexHtml => _resourceMap.ContainsKey("index.html");

    public bool IsTrustedRequestUri(string? rawUri, out Uri? parsedUri) =>
        IsTrustedOrigin(rawUri, AllowedScheme, out parsedUri);

    public bool IsAllowedNavigationUri(string? rawUri) =>
        IsAllowedDocumentNavigation(rawUri, AllowedScheme);

    public bool IsTrustedIpcUri(string? sourceUri) =>
        IsTrustedIpcSource(sourceUri, AllowedScheme);

    public static bool IsTrustedOrigin(string? rawUri, out Uri? parsedUri) =>
        IsTrustedOrigin(rawUri, Uri.UriSchemeHttps, out parsedUri);

    public static bool IsTrustedOrigin(string? rawUri, string expectedScheme, out Uri? parsedUri)
    {
        parsedUri = null;
        if (string.IsNullOrWhiteSpace(rawUri) || string.IsNullOrWhiteSpace(expectedScheme))
        {
            return false;
        }

        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, expectedScheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, VirtualHostName, StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        parsedUri = uri;
        return true;
    }

    public static bool IsAllowedDocumentNavigation(string? rawUri, string expectedScheme = "https")
    {
        if (!IsTrustedOrigin(rawUri, expectedScheme, out var uri) || uri is null)
        {
            return false;
        }

        return string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal) ||
               string.Equals(uri.AbsolutePath, "/index.html", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTrustedIpcSource(string? sourceUri, string expectedScheme = "https")
    {
        return IsAllowedDocumentNavigation(sourceUri, expectedScheme);
    }

    public bool TryOpenAsset(Uri requestUri, out MemoryStream? contentStream, out string contentType)
    {
        contentStream = null;
        contentType = "application/octet-stream";

        if (!TryNormalizeRelativePath(requestUri.AbsolutePath, out var relativePath))
        {
            return false;
        }

        if (!_resourceMap.TryGetValue(relativePath, out var manifestName))
        {
            return false;
        }

        using var resourceStream = _assembly.GetManifestResourceStream(manifestName);
        if (resourceStream is null)
        {
            return false;
        }

        var buffer = new MemoryStream(resourceStream.CanSeek ? (int)resourceStream.Length : 0);
        resourceStream.CopyTo(buffer);
        buffer.Position = 0;

        contentStream = buffer;
        contentType = ResolveContentType(relativePath);
        return true;
    }

    public bool TryReadAssetBytes(Uri requestUri, out byte[]? bytes, out string contentType)
    {
        bytes = null;
        if (!TryOpenAsset(requestUri, out var stream, out contentType) || stream is null)
        {
            return false;
        }

        using (stream)
        {
            bytes = stream.ToArray();
            return true;
        }
    }

    public static string BuildResponseHeaders(string contentType)
    {
        return $"Content-Type: {contentType}\r\n" +
               "X-Content-Type-Options: nosniff\r\n" +
               "Cache-Control: no-store\r\n" +
               "Referrer-Policy: no-referrer\r\n" +
               $"Content-Security-Policy: {ContentSecurityPolicy}";
    }

    private static bool TryNormalizeRelativePath(string absolutePath, out string relativePath)
    {
        relativePath = string.Empty;

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(absolutePath ?? string.Empty);
        }
        catch
        {
            return false;
        }

        if (decoded.Contains('\\', StringComparison.Ordinal) ||
            decoded.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        var trimmed = decoded.TrimStart('/');
        if (string.IsNullOrEmpty(trimmed))
        {
            relativePath = "index.html";
            return true;
        }

        var segments = trimmed.Split('/');
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or "..")
            {
                return false;
            }
        }

        relativePath = string.Join('/', segments);
        return true;
    }

    private static string ResolveContentType(string relativePath)
    {
        var ext = Path.GetExtension(relativePath).ToLowerInvariant();
        return ext switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" or ".mjs" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            ".webp" => "image/webp",
            ".woff2" => "font/woff2",
            ".woff" => "font/woff",
            ".ttf" => "font/ttf",
            ".txt" => "text/plain; charset=utf-8",
            _ => "application/octet-stream"
        };
    }
}

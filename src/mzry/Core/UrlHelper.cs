using System.Net;
using System.Text.RegularExpressions;

namespace Mzry.Core;

public static partial class UrlHelper
{
    [GeneratedRegex(@"^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{1,62}(?::\d{1,5})?(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DomainRx();

    [GeneratedRegex(@"^(?:localhost|\d{1,3}(?:\.\d{1,3}){3}|\[[0-9a-f:]+\])(?::\d{1,5})?(?:[/?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalRx();

    /// <summary>Turns typed text into a URL: valid addresses navigate directly, anything else searches Google.</summary>
    public static string Resolve(string input)
    {
        var s = input.Trim();
        if (s.Length == 0) return "";
        // Opened by Windows as the default browser: a local file path (may contain spaces).
        try { if (s.Length > 3 && s[1] == ':' && System.IO.File.Exists(s)) return new Uri(System.IO.Path.GetFullPath(s)).AbsoluteUri; } catch { }
        if (!s.Contains(' '))
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out var abs) &&
                (abs.Scheme is "http" or "https" or "file" or "ftp" || s.StartsWith("about:", StringComparison.OrdinalIgnoreCase)))
            {
                // "foo:bar" can parse as absolute; only accept real schemes above.
                return abs.AbsoluteUri;
            }
            if (LocalRx().IsMatch(s)) return "http://" + s;
            if (DomainRx().IsMatch(s) && Uri.TryCreate("https://" + s, UriKind.Absolute, out var u)) return u.AbsoluteUri;
        }
        return "https://www.google.com/search?q=" + WebUtility.UrlEncode(s);
    }

    public static string DisplayHost(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        if (u.Scheme == "file") return System.IO.Path.GetFileName(u.LocalPath);
        var h = u.Host;
        if (h.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) h = h[4..];
        return string.IsNullOrEmpty(h) ? url : h;
    }

    public static string StripScheme(string url)
    {
        var i = url.IndexOf("://", StringComparison.Ordinal);
        return i >= 0 ? url[(i + 3)..] : url;
    }

    public static bool IsRecordable(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        url.StartsWith("file://", StringComparison.OrdinalIgnoreCase);

    public static bool IsBlank(string? url) => string.IsNullOrEmpty(url) || url == "about:blank";
}

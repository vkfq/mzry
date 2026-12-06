namespace Mzry.Core.AdBlock;

[Flags]
public enum ResType
{
    None = 0, Script = 1, Image = 2, Stylesheet = 4, Object = 8, Xhr = 16, Subdocument = 32, Ping = 64,
    Media = 128, Font = 256, WebSocket = 512, Other = 1024, Document = 2048,
    AllDefault = Script | Image | Stylesheet | Object | Xhr | Subdocument | Ping | Media | Font | WebSocket | Other,
}

internal sealed class Rule
{
    public required string Pattern;   // lower-cased unless MatchCase
    public bool HostAnchor, StartAnchor, EndAnchor, MatchCase, Exception, Important;
    public ResType Types = ResType.AllDefault;
    public int Party;                 // 0 any, 1 third-party only, 2 first-party only
    public string[]? IncludeDomains, ExcludeDomains;
}

/// <summary>
/// Structured Adblock-Plus–syntax network filter engine (the syntax used by EasyList / EasyPrivacy).
/// Supports: ||host anchors, | start/end anchors, ^ separators, * wildcards, @@ exceptions,
/// $script/image/stylesheet/object/xmlhttprequest/subdocument/ping/media/font/websocket/other (+ negations),
/// $third-party / $first-party, $domain=a|~b, $match-case, $important, and @@…$document page allow-listing.
/// Rules with options we cannot honour faithfully (redirect, csp, removeparam, header, …), regex rules and
/// cosmetic (##) rules are skipped rather than approximated, so legitimate sites are not broken.
/// Matching uses a token index (FNV hash of alnum runs) — no per-request allocation, no naive substring scans.
/// </summary>
public sealed class FilterEngine
{
    private readonly Dictionary<int, List<Rule>> _block = new();
    private readonly Dictionary<int, List<Rule>> _allow = new();
    private readonly List<Rule> _blockGeneric = new();
    private readonly List<Rule> _allowGeneric = new();
    private readonly List<Rule> _docAllow = new();
    public int RuleCount { get; private set; }

    public static readonly FilterEngine Empty = new();

    public void AddList(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var r = Parse(raw);
            if (r == null) continue;
            RuleCount++;
            if (r.Exception && r.Types == ResType.Document) { _docAllow.Add(r); continue; }
            var token = PickToken(r);
            var (index, generic) = r.Exception ? (_allow, _allowGeneric) : (_block, _blockGeneric);
            if (token == 0) { generic.Add(r); continue; }
            if (!index.TryGetValue(token, out var list)) index[token] = list = new List<Rule>(2);
            list.Add(r);
        }
    }

    // ------------------------------------------------------------------ parsing

    private static readonly string[] UnsupportedOptions =
    {
        "redirect", "redirect-rule", "csp", "removeparam", "rewrite", "header", "replace", "permissions", "urltransform",
        "popup", "popunder", "elemhide", "generichide", "genericblock", "specifichide", "ehide", "ghide", "shide", "cname",
        "badfilter", "empty", "mp4", "inline-script", "inline-font", "uritransform", "jsonprune", "hls", "urlskip", "to", "denyallow", "method",
        "sitekey", "webrtc", "rewrite", "strict1p", "strict3p", "all",
    };

    internal static Rule? Parse(string raw)
    {
        var line = raw.Trim();
        if (line.Length < 3 || line[0] == '!' || line[0] == '[') return null;
        if (line.Contains("##") || line.Contains("#@#") || line.Contains("#?#") || line.Contains("#$#") || line.Contains("#%#") || line.Contains("#@$#")) return null;

        bool exception = false;
        if (line.StartsWith("@@")) { exception = true; line = line[2..]; }

        if (line.StartsWith('/') && line.LastIndexOf('/') > 0 && (line.EndsWith('/') || line.Contains("/$"))) return null; // regex rule

        var r = new Rule { Pattern = "", Exception = exception };
        int dollar = line.LastIndexOf('$');
        if (dollar >= 0 && dollar < line.Length - 1)
        {
            var opts = line[(dollar + 1)..];
            line = line[..dollar];
            ResType include = ResType.None, exclude = ResType.None;
            foreach (var o0 in opts.Split(','))
            {
                var o = o0.Trim().ToLowerInvariant();
                if (o.Length == 0) continue;
                bool neg = o.StartsWith('~');
                var name = neg ? o[1..] : o;
                var eq = name.IndexOf('=');
                var key = eq >= 0 ? name[..eq] : name;
                switch (key)
                {
                    case "third-party": case "3p": r.Party = neg ? 2 : 1; continue;
                    case "first-party": case "1p": r.Party = neg ? 1 : 2; continue;
                    case "match-case": r.MatchCase = true; continue;
                    case "important": r.Important = true; continue;
                    case "domain": case "from":
                        if (eq < 0) return null;
                        var inc = new List<string>(); var exc = new List<string>();
                        foreach (var d in name[(eq + 1)..].Split('|'))
                        {
                            if (d.Length == 0) continue;
                            if (d.Contains('*') || d.StartsWith('/')) return null; // entity/regex domains: not supported
                            if (d[0] == '~') exc.Add(d[1..]); else inc.Add(d);
                        }
                        r.IncludeDomains = inc.Count > 0 ? inc.ToArray() : null;
                        r.ExcludeDomains = exc.Count > 0 ? exc.ToArray() : null;
                        continue;
                    case "document": case "doc":
                        if (!exception || neg) return null; // only page allow-listing is honoured
                        include |= ResType.Document; continue;
                }
                var t = TypeOf(key);
                if (t == ResType.None)
                {
                    if (Array.IndexOf(UnsupportedOptions, key) >= 0) return null;
                    return null; // unknown option: skip rather than guess
                }
                if (neg) exclude |= t; else include |= t;
            }
            if (include != ResType.None) r.Types = include;
            if (exclude != ResType.None) r.Types = (include == ResType.None ? ResType.AllDefault : include) & ~exclude;
            if (r.Types == ResType.None) return null;
        }

        if (line.StartsWith("||")) { r.HostAnchor = true; line = line[2..]; }
        else if (line.StartsWith('|')) { r.StartAnchor = true; line = line[1..]; }
        if (line.EndsWith('|')) { r.EndAnchor = true; line = line[..^1]; }

        // Trim redundant wildcards.
        while (line.StartsWith('*') && !r.HostAnchor) { line = line[1..]; r.StartAnchor = false; }
        while (line.EndsWith('*')) { line = line[..^1]; r.EndAnchor = false; }

        if (line.Length == 0)
        {
            // An empty pattern with options (e.g. "$script,domain=x") is too broad unless restricted by domain.
            if (r.IncludeDomains == null && r.Types != ResType.Document) return null;
        }
        if (r.Types == ResType.Document && line.Length == 0) return null;
        r.Pattern = r.MatchCase ? line : line.ToLowerInvariant();
        return r;
    }

    private static ResType TypeOf(string k) => k switch
    {
        "script" => ResType.Script,
        "image" => ResType.Image,
        "stylesheet" or "css" => ResType.Stylesheet,
        "object" or "object-subrequest" => ResType.Object,
        "xmlhttprequest" or "xhr" => ResType.Xhr,
        "subdocument" or "frame" => ResType.Subdocument,
        "ping" or "beacon" => ResType.Ping,
        "media" => ResType.Media,
        "font" => ResType.Font,
        "websocket" => ResType.WebSocket,
        "other" => ResType.Other,
        _ => ResType.None,
    };

    private static bool IsTokenChar(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '%' || (c >= 'A' && c <= 'Z');

    private static int PickToken(Rule r)
    {
        var p = r.Pattern;
        int best = 0, bestLen = 0;
        int i = 0;
        while (i < p.Length)
        {
            if (!IsTokenChar(p[i])) { i++; continue; }
            int s = i;
            while (i < p.Length && IsTokenChar(p[i])) i++;
            int len = i - s;
            bool leftOk = s == 0 ? (r.HostAnchor || r.StartAnchor) : p[s - 1] != '*';
            bool rightOk = i == p.Length ? r.EndAnchor : p[i] != '*';
            if (leftOk && rightOk && len >= 2 && len > bestLen && !IsCommonToken(p.AsSpan(s, len)))
            {
                best = Hash(p.AsSpan(s, len)); bestLen = len;
            }
        }
        return best;
    }

    private static bool IsCommonToken(ReadOnlySpan<char> t) =>
        t.Equals("http", StringComparison.OrdinalIgnoreCase) || t.Equals("https", StringComparison.OrdinalIgnoreCase) ||
        t.Equals("www", StringComparison.OrdinalIgnoreCase) || t.Equals("com", StringComparison.OrdinalIgnoreCase);

    private static int Hash(ReadOnlySpan<char> s)
    {
        unchecked
        {
            int h = (int)2166136261;
            foreach (var c in s) h = (h ^ char.ToLowerInvariant(c)) * 16777619;
            return h == 0 ? 1 : h;
        }
    }

    // ------------------------------------------------------------------ matching

    public readonly struct Request
    {
        public required string Url { get; init; }       // original
        public required string UrlLower { get; init; }
        public required string Host { get; init; }       // request host, lower
        public required string PageHost { get; init; }   // first-party (top document) host, lower
        public required ResType Type { get; init; }
        public required bool ThirdParty { get; init; }
        public required int HostStart { get; init; }
        public required int HostEnd { get; init; }
    }

    public static Request? MakeRequest(string url, string? pageUrl, ResType type)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != "http" && u.Scheme != "https" && u.Scheme != "ws" && u.Scheme != "wss") return null;
        var host = u.Host.ToLowerInvariant();
        var pageHost = pageUrl != null && Uri.TryCreate(pageUrl, UriKind.Absolute, out var pu) ? pu.Host.ToLowerInvariant() : "";
        var lower = url.ToLowerInvariant();
        int hs = lower.IndexOf("://", StringComparison.Ordinal) + 3;
        // skip userinfo if present
        int at = lower.IndexOf('@', hs);
        int slash = lower.IndexOfAny(new[] { '/', '?', '#' }, hs);
        if (at >= 0 && (slash < 0 || at < slash)) hs = at + 1;
        int he = hs + host.Length;
        if (he > lower.Length || string.CompareOrdinal(lower, hs, host, 0, host.Length) != 0) { he = hs; }
        return new Request
        {
            Url = url, UrlLower = lower, Host = host, PageHost = pageHost, Type = type,
            ThirdParty = pageHost.Length > 0 && BaseDomain(host) != BaseDomain(pageHost),
            HostStart = hs, HostEnd = he,
        };
    }

    /// <summary>Returns true when the request should be blocked.</summary>
    public bool ShouldBlock(in Request req)
    {
        if (RuleCount == 0) return false;
        if (req.PageHost.Length > 0)
        {
            foreach (var d in _docAllow)
                if (DomainOk(d, req.PageHost) && MatchesPageRule(d, req.PageHost)) return false;
        }

        Rule? hit = FindMatch(_block, _blockGeneric, req);
        if (hit == null) return false;
        if (hit.Important) return true;
        return FindMatch(_allow, _allowGeneric, req) == null;
    }

    private static bool MatchesPageRule(Rule r, string pageHost)
    {
        // @@||site.com^$document — compare against the page host.
        var url = "https://" + pageHost + "/";
        return MatchPattern(r, url, url, 8, 8 + pageHost.Length);
    }

    private static Rule? FindMatch(Dictionary<int, List<Rule>> index, List<Rule> generic, in Request req)
    {
        var s = req.UrlLower;
        int i = 0;
        while (i < s.Length)
        {
            if (!IsTokenChar(s[i])) { i++; continue; }
            int st = i;
            while (i < s.Length && IsTokenChar(s[i])) i++;
            if (index.TryGetValue(Hash(s.AsSpan(st, i - st)), out var list))
            {
                foreach (var r in list) if (Matches(r, req)) return r;
            }
        }
        foreach (var r in generic) if (Matches(r, req)) return r;
        return null;
    }

    private static bool Matches(Rule r, in Request req)
    {
        if ((r.Types & req.Type) == 0) return false;
        if (r.Party == 1 && !req.ThirdParty) return false;
        if (r.Party == 2 && req.ThirdParty) return false;
        if (!DomainOk(r, req.PageHost)) return false;
        return MatchPattern(r, r.MatchCase ? req.Url : req.UrlLower, req.UrlLower, req.HostStart, req.HostEnd);
    }

    private static bool DomainOk(Rule r, string pageHost)
    {
        if (r.ExcludeDomains != null)
            foreach (var d in r.ExcludeDomains) if (HostMatches(pageHost, d)) return false;
        if (r.IncludeDomains != null)
        {
            foreach (var d in r.IncludeDomains) if (HostMatches(pageHost, d)) return true;
            return false;
        }
        return true;
    }

    private static bool HostMatches(string host, string domain) =>
        host.Length > 0 && (host == domain || (host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal) && host[host.Length - domain.Length - 1] == '.'));

    private static bool MatchPattern(Rule r, string text, string lower, int hostStart, int hostEnd)
    {
        var p = r.Pattern;
        if (p.Length == 0) return true;
        if (r.HostAnchor)
        {
            // Pattern must start at the beginning of the host or right after a '.' inside the host.
            if (Glob(p, text, hostStart, r.EndAnchor)) return true;
            for (int i = hostStart; i < hostEnd; i++)
                if (lower[i] == '.' && Glob(p, text, i + 1, r.EndAnchor)) return true;
            return false;
        }
        if (r.StartAnchor) return Glob(p, text, 0, r.EndAnchor);

        // Unanchored: jump to occurrences of the first literal run, then glob from there.
        int firstLen = 0;
        while (firstLen < p.Length && p[firstLen] != '*' && p[firstLen] != '^') firstLen++;
        if (firstLen == 0)
        {
            for (int i = 0; i <= text.Length; i++) if (Glob(p, text, i, r.EndAnchor)) return true;
            return false;
        }
        var lit = p.AsSpan(0, firstLen);
        int from = 0;
        while (from <= text.Length - firstLen)
        {
            int idx = text.AsSpan(from).IndexOf(lit, StringComparison.Ordinal);
            if (idx < 0) return false;
            if (Glob(p, text, from + idx, r.EndAnchor)) return true;
            from += idx + 1;
        }
        return false;
    }

    private static bool IsSeparator(char c) =>
        !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.' || c == '%');

    /// <summary>Wildcard matcher: '*' = any run, '^' = separator char or end of URL. Linear-ish backtracking.</summary>
    private static bool Glob(string p, string s, int si, bool endAnchor)
    {
        int pi = 0, starP = -1, starS = -1;
        while (true)
        {
            if (pi == p.Length)
            {
                if (!endAnchor || si == s.Length) return true;
                if (starP < 0 || starS >= s.Length) return false;
                pi = starP + 1; si = ++starS; continue;
            }
            if (si == s.Length)
            {
                for (int k = pi; k < p.Length; k++) if (p[k] != '*' && p[k] != '^') return false;
                return true;
            }
            char pc = p[pi];
            if (pc == '*') { starP = pi++; starS = si; continue; }
            if (pc == '^' ? IsSeparator(s[si]) : pc == s[si]) { pi++; si++; continue; }
            if (starP >= 0 && starS < s.Length) { pi = starP + 1; si = ++starS; continue; }
            return false;
        }
    }

    private static readonly HashSet<string> SecondLevel = new(StringComparer.Ordinal)
    {
        "co", "com", "net", "org", "gov", "edu", "ac", "or", "ne", "go", "gob", "nic", "mil", "blogspot", "github", "herokuapp", "vercel", "netlify", "pages",
    };

    /// <summary>Approximate registrable domain (no bundled Public Suffix List, to stay small).</summary>
    public static string BaseDomain(string host)
    {
        if (host.Length == 0 || char.IsDigit(host[^1]) || host.Contains(':')) return host;
        int last = host.LastIndexOf('.');
        if (last <= 0) return host;
        int prev = host.LastIndexOf('.', last - 1);
        if (prev < 0) return host;
        var sld = host.AsSpan(prev + 1, last - prev - 1).ToString();
        var tld = host[(last + 1)..];
        if (tld.Length == 2 && SecondLevel.Contains(sld) || (sld == "github" || sld == "vercel" || sld == "netlify") && tld is "io" or "app")
        {
            int prev2 = host.LastIndexOf('.', prev - 1);
            return prev2 < 0 ? host : host[(prev2 + 1)..];
        }
        return host[(prev + 1)..];
    }
}

using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;

namespace Mzry.Core.AdBlock;

/// <summary>
/// Loads EasyList + EasyPrivacy. Lists are refreshed ONLY at launch (conditional GET with ETag /
/// Last-Modified — no background service, no timers). The cached copy on disk is loaded first so
/// blocking is active immediately; if the network fetch fails or the machine is offline, the last
/// cached lists simply stay in effect.
///
/// Licensing: EasyList / EasyPrivacy are dual-licensed GPLv3 / CC BY-SA 3.0 by The EasyList authors
/// (https://easylist.to). mzry does not bundle or redistribute them; each install downloads them
/// directly from easylist.to.
/// </summary>
public static class FilterListService
{
    private static readonly (string name, string url)[] Lists =
    {
        ("easylist", "https://easylist.to/easylist/easylist.txt"),
        ("easyprivacy", "https://easylist.to/easylist/easyprivacy.txt"),
    };

    private static volatile FilterEngine _engine = FilterEngine.Empty;
    public static FilterEngine Engine => _engine;
    public static event Action? EngineChanged;
    public static bool Loaded { get; private set; }

    public static void StartAtLaunch()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var sw = Stopwatch.StartNew();
                Build(); // cached lists first
                Log($"cache load {sw.ElapsedMilliseconds} ms, {_engine.RuleCount} rules");
                bool changed = false;
                using var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
                { Timeout = TimeSpan.FromSeconds(20) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("mzry-filter-fetch/1.0");
                foreach (var (name, url) in Lists)
                {
                    try { changed |= await Fetch(http, name, url); }
                    catch (Exception ex) { Log($"{name} fetch failed: {ex.Message} (using cache)"); }
                }
                if (changed) { Build(); Log($"rebuilt {_engine.RuleCount} rules in {sw.ElapsedMilliseconds} ms total"); }
            }
            catch (Exception ex) { Log("filter init error: " + ex.Message); }
            finally { Loaded = true; EngineChanged?.Invoke(); }
        });
    }

    private static string CachePath(string name) => Path.Combine(AppData.FiltersDir, name + ".txt");

    private static async Task<bool> Fetch(HttpClient http, string name, string url)
    {
        var (etag, lastMod) = AppData.GetFilterMeta(name);
        var path = CachePath(name);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (File.Exists(path))
        {
            if (etag != null) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
            if (lastMod != null) req.Headers.TryAddWithoutValidation("If-Modified-Since", lastMod);
        }
        using var resp = await http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.NotModified) { Log($"{name}: not modified"); return false; }
        resp.EnsureSuccessStatusCode();
        var text = await resp.Content.ReadAsStringAsync();
        if (!text.TrimStart().StartsWith("[Adblock", StringComparison.OrdinalIgnoreCase) && !text.Contains("! Title:"))
            throw new InvalidDataException("unexpected list format");
        var tmp = path + ".tmp";
        await File.WriteAllTextAsync(tmp, text);
        File.Move(tmp, path, true);
        var newEtag = resp.Headers.ETag?.ToString();
        var newLm = resp.Content.Headers.LastModified?.ToString("R");
        AppData.SetFilterMeta(name, url, newEtag, newLm, text.Count(c => c == '\n'));
        Log($"{name}: downloaded {text.Length / 1024} KiB");
        return true;
    }

    private static void Build()
    {
        var e = new FilterEngine();
        foreach (var (name, _) in Lists)
        {
            var p = CachePath(name);
            if (File.Exists(p)) e.AddList(File.ReadLines(p));
        }
        _engine = e;
        EngineChanged?.Invoke();
    }

    private static void Log(string s) => Debug.WriteLine("[filters] " + s);
}

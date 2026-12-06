using System.Diagnostics;
using Mzry.Core.AdBlock;

// Verifies the network filter engine against the real cached EasyList + EasyPrivacy.
var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mzry", "filters");
var sw = Stopwatch.StartNew();
var e = new FilterEngine();
foreach (var f in new[] { "easylist.txt", "easyprivacy.txt" }) e.AddList(File.ReadLines(Path.Combine(dir, f)));
Console.WriteLine($"parsed {e.RuleCount} rules in {sw.ElapsedMilliseconds} ms, managed heap {GC.GetTotalMemory(true) / 1048576.0:0.0} MB");

var cases = new (string url, string page, ResType type, bool block)[]
{
    ("https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", "https://example.com/", ResType.Script, true),
    ("https://securepubads.g.doubleclick.net/tag/js/gpt.js", "https://news.example.org/a", ResType.Script, true),
    ("https://www.google-analytics.com/analytics.js", "https://example.com/", ResType.Script, true),
    ("https://www.googletagmanager.com/gtag/js?id=G-XXXX", "https://example.com/", ResType.Script, true),
    ("https://connect.facebook.net/en_US/fbevents.js", "https://shop.example.com/", ResType.Script, true),
    ("https://static.ads-twitter.com/uwt.js", "https://example.com/", ResType.Script, true),
    ("https://cdn.taboola.com/libtrc/site/loader.js", "https://example.com/", ResType.Script, true),
    ("https://bat.bing.com/bat.js", "https://example.com/", ResType.Script, true),
    // legitimate resources must load
    ("https://www.google.com/search?q=ads", "https://www.google.com/", ResType.Xhr, false),
    ("https://en.wikipedia.org/w/load.php?modules=site", "https://en.wikipedia.org/wiki/Cat", ResType.Script, false),
    ("https://upload.wikimedia.org/wikipedia/commons/a/a1/Cat.jpg", "https://en.wikipedia.org/wiki/Cat", ResType.Image, false),
    ("https://github.githubassets.com/assets/app.js", "https://github.com/", ResType.Script, false),
    ("https://fonts.gstatic.com/s/inter/v12/x.woff2", "https://example.com/", ResType.Font, false),
    ("https://www.youtube.com/s/player/abc/player_ias.vflset/en_US/base.js", "https://www.youtube.com/watch?v=x", ResType.Script, false),
    ("https://cdn.jsdelivr.net/npm/react@18/umd/react.production.min.js", "https://example.com/", ResType.Script, false),
    ("https://example.com/uploads/header.png", "https://example.com/", ResType.Image, false),
};
int fail = 0;
foreach (var c in cases)
{
    var r = FilterEngine.MakeRequest(c.url, c.page, c.type)!.Value;
    var got = e.ShouldBlock(r);
    if (got != c.block) fail++;
    Console.WriteLine($"{(got == c.block ? "ok  " : "FAIL")} {(got ? "BLOCK" : "allow")}  {c.url}");
}
// throughput: 200k matches
var reqs = cases.Select(c => FilterEngine.MakeRequest(c.url, c.page, c.type)!.Value).ToArray();
sw.Restart();
int n = 0;
for (int i = 0; i < 200_000; i++) if (e.ShouldBlock(reqs[i % reqs.Length])) n++;
Console.WriteLine($"200000 matches in {sw.ElapsedMilliseconds} ms ({sw.Elapsed.TotalMicroseconds / 200000:0.00} us/request)");
Console.WriteLine(fail == 0 ? "ALL PASS" : $"{fail} FAILED");
return fail == 0 ? 0 : 1;

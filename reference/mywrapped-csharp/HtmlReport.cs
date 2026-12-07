using System.Globalization;
using System.Net;
using System.Text;

namespace MyWrapped;

public static class HtmlReport
{
    static readonly CultureInfo C = CultureInfo.GetCultureInfo("en-US");
    static string E(string s) => WebUtility.HtmlEncode(s);

    public static string Render(YearReport r)
    {
        var sb = new StringBuilder();
        var who = string.IsNullOrWhiteSpace(r.Name) ? "Your" : E(r.Name!.Trim()) + "'s";
        var lifetime = r.Mode == "lifetime";

        string period = lifetime
            ? $"All-time iTunes plays as of {r.EndDate.ToString("MMMM d, yyyy", C)}"
            : $"Plays from {r.BaselineDate!.Value.ToString("MMM d, yyyy", C)} to {r.EndDate.ToString("MMM d, yyyy", C)}";

        sb.Append($$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{{who}} {{r.Year}} Wrapped</title>
<style>
  :root { --bg:#0d0d12; --card:#17171f; --line:#26262f; --text:#f4f4f6; --muted:#9a9aa8;
          --green:#1ed760; --pink:#ff4f8b; --violet:#8b5cf6; --amber:#ffb020; --cyan:#22d3ee; --red:#ff5d5d; }
  * { box-sizing:border-box; }
  body { margin:0; background:var(--bg); color:var(--text);
         font:15px/1.45 "Segoe UI", system-ui, -apple-system, Roboto, sans-serif; }
  .wrap { max-width:980px; margin:0 auto; padding:28px 20px 60px; }
  .hero { border-radius:22px; padding:40px 32px; margin-bottom:22px;
          background: radial-gradient(circle at 15% 20%, #ff4f8b 0, transparent 45%),
                      radial-gradient(circle at 85% 30%, #8b5cf6 0, transparent 50%),
                      radial-gradient(circle at 50% 100%, #1ed760 0, transparent 55%), #1b1030; }
  .hero h1 { margin:0; font-size:clamp(34px,6vw,60px); line-height:1.02; letter-spacing:-1.5px; font-weight:800; }
  .hero .period { margin-top:10px; font-size:16px; opacity:.9; }
  .badge { display:inline-block; margin-top:14px; padding:4px 10px; border-radius:999px; font-size:12px;
           font-weight:700; letter-spacing:.4px; text-transform:uppercase; background:rgba(0,0,0,.35); }
  .stats { display:grid; grid-template-columns:repeat(auto-fit,minmax(170px,1fr)); gap:12px; margin-bottom:22px; }
  .stat { background:var(--card); border:1px solid var(--line); border-radius:16px; padding:18px; }
  .stat .v { font-size:30px; font-weight:800; letter-spacing:-.5px; }
  .stat .l { color:var(--muted); font-size:13px; }
  .stat .d { font-size:12px; margin-top:4px; font-weight:600; }
  .grid { display:grid; grid-template-columns:repeat(auto-fit,minmax(440px,1fr)); gap:16px; align-items:start; }
  @media (max-width:520px){ .grid { grid-template-columns:1fr; } }
  .card { background:var(--card); border:1px solid var(--line); border-radius:18px; padding:20px 20px 12px; }
  .card h2 { margin:0 0 4px; font-size:20px; }
  .card .sub { color:var(--muted); font-size:13px; margin-bottom:12px; }
  ol { list-style:none; margin:0; padding:0; }
  li { display:grid; grid-template-columns:34px 1fr auto; gap:10px; align-items:center; padding:9px 0;
       border-top:1px solid var(--line); }
  li:first-child { border-top:none; }
  .rk { font-size:20px; font-weight:800; color:var(--muted); text-align:center; }
  li:first-child .rk { color:var(--accent); font-size:26px; }
  .t { font-weight:650; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
  .s { color:var(--muted); font-size:13px; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }
  .bar { height:4px; border-radius:2px; background:var(--accent); margin-top:6px; opacity:.85; }
  .n { text-align:right; font-variant-numeric:tabular-nums; }
  .n b { display:block; font-size:16px; }
  .n span { color:var(--muted); font-size:12px; }
  .chg { display:inline-block; font-size:11px; font-weight:700; padding:1px 6px; border-radius:6px; margin-left:6px;
         vertical-align:2px; }
  .up { color:var(--green); background:rgba(30,215,96,.12); }
  .down { color:var(--red); background:rgba(255,93,93,.12); }
  .same { color:var(--muted); background:rgba(255,255,255,.06); }
  .new { color:var(--amber); background:rgba(255,176,32,.14); }
  .notes { color:var(--muted); font-size:13px; margin:22px 4px 0; }
  .notes p { margin:6px 0; }
  .min { min-width:0; }
</style>
</head>
<body><div class="wrap">
<section class="hero">
  <h1>{{who}}<br>{{r.Year}} Wrapped</h1>
  <div class="period">{{E(period)}}</div>
  <span class="badge">{{(lifetime ? "All-time baseline" : "Year in review")}}</span>
</section>
""");

        // ---- stat tiles ----
        sb.Append("<section class=\"stats\">");
        Stat(sb, r.TotalMinutes.ToString("N0", C), $"minutes listened (about {(r.TotalMinutes / 60).ToString("N0", C)} hours)", Delta(r.TotalMinutes, r.PrevTotalMinutes, r));
        Stat(sb, r.TotalPlays.ToString("N0", C), "plays", Delta(r.TotalPlays, r.PrevTotalPlays, r));
        Stat(sb, r.UniqueSongs.ToString("N0", C), "different songs", "");
        Stat(sb, r.UniqueArtists.ToString("N0", C), "different artists", "");
        sb.Append("</section>");

        // ---- lists ----
        sb.Append("<section class=\"grid\">");
        var cmp = r.HasPrevious ? $"Arrows compare with your {r.Year - 1} ranking." : "";
        List(sb, "Top Songs", cmp, r.TopSongs, 10, "--pink", r.HasPrevious);
        List(sb, "Top Artists", cmp, r.TopArtists, 10, "--green", r.HasPrevious);
        List(sb, "Top Albums", cmp, r.TopAlbums, 10, "--violet", r.HasPrevious);
        List(sb, "Top Genres", cmp, r.TopGenres, 5, "--amber", r.HasPrevious);
        if (lifetime && r.OnRotation.Count > 0)
            List(sb, $"On Rotation in {r.Year}", $"Songs you played in {r.Year}, ranked by all-time plays", r.OnRotation, 10, "--cyan", false);
        if (!lifetime && r.NewArtists.Count > 0)
            List(sb, "New Discoveries", "Artists you'd never played before this year", r.NewArtists, 10, "--cyan", false);
        if (r.NewAdditions.Count > 0)
            List(sb, $"Best New Additions of {r.Year}", $"Songs added to your library in {r.Year}", r.NewAdditions, 10, "--amber", false);
        sb.Append("</section>");

        // ---- notes ----
        sb.Append("<section class=\"notes\">");
        foreach (var n in r.Notes) sb.Append($"<p>{E(n)}</p>");
        sb.Append($"<p>{r.LibrarySongs.ToString("N0", C)} songs in library · Generated {E(r.GeneratedLocal.ToString("MMM d, yyyy h:mm tt", C))} · {E(r.LibraryPath)}</p>");
        sb.Append("</section></div></body></html>");
        return sb.ToString();
    }

    static void Stat(StringBuilder sb, string value, string label, string delta) =>
        sb.Append($"<div class=\"stat\"><div class=\"v\">{value}</div><div class=\"l\">{label}</div>{delta}</div>");

    static string Delta(double now, double? prev, YearReport r)
    {
        // Only meaningful when last year was also a real one-year window.
        if (prev is null || prev <= 0 || r.PreviousMode != "year" || r.Mode != "year") return "";
        var pct = (now - prev.Value) / prev.Value * 100;
        var cls = pct >= 0 ? "up" : "down";
        return $"<div class=\"d {cls}\" style=\"background:none\">{(pct >= 0 ? "▲" : "▼")} {Math.Abs(pct):N0}% vs {r.Year - 1}</div>";
    }

    static void List(StringBuilder sb, string title, string sub, List<RankedItem> items, int show, string accent, bool compare)
    {
        if (items.Count == 0) return;
        var top = items.Take(show).ToList();
        var max = Math.Max(1, top.Max(i => i.Plays));

        sb.Append($"<div class=\"card\" style=\"--accent:var({accent})\"><h2>{E(title)}</h2>");
        sb.Append($"<div class=\"sub\">{E(sub)}</div><ol>");
        foreach (var i in top)
        {
            var width = Math.Max(3, (int)Math.Round(100.0 * i.Plays / max));
            var chg = compare ? Change(i) : "";
            sb.Append($"""
<li><div class="rk">{i.Rank}</div>
<div class="min"><div class="t">{E(i.Title)}{chg}</div><div class="s">{E(i.Subtitle)}</div><div class="bar" style="width:{width}%"></div></div>
<div class="n"><b>{i.Plays.ToString("N0", C)}</b><span>{(i.Plays == 1 ? "play" : "plays")} · {Math.Round(i.Minutes).ToString("N0", C)} min</span></div></li>
""");
        }
        sb.Append("</ol></div>");
    }

    static string Change(RankedItem i)
    {
        if (i.IsNew) return "<span class=\"chg new\" title=\"Not in last year's top 50\">NEW</span>";
        if (i.PrevRank is not int p) return "";
        if (p == i.Rank) return "<span class=\"chg same\">=</span>";
        return p > i.Rank
            ? $"<span class=\"chg up\" title=\"#{p} last year\">▲{p - i.Rank}</span>"
            : $"<span class=\"chg down\" title=\"#{p} last year\">▼{i.Rank - p}</span>";
    }
}

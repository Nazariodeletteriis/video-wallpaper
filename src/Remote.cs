// Rete per "Scarica da sito": solo HttpWebRequest + Regex sull'HTML, nessuna dipendenza. Niente WPF qui: si prova da console.
// Fiducia: si scaricano solo .mp4 in https da *.desktophut.com; le scene di Wallpaper Engine (.zip) non si scaricano mai; nulla di scaricato viene eseguito.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// Un wallpaper del sito (card o pagina singola). I setter di stato si usano solo dal thread UI.
class Wall : INotifyPropertyChanged
{
    public string Title { get; set; }
    public string Res { get; set; }      // "3840x2160", "Scene", o vuoto
    public string Page { get; set; }     // pagina del wallpaper (null = link diretto al video)
    public string Img { get; set; }      // miniatura (.webp)
    public string Download { get; set; } // link .mp4, risolto dalla pagina al momento del download
    public bool Scene { get; set; }      // scena Wallpaper Engine: non riproducibile
    object thumb; string status = ""; bool can = true;
    public object Thumb { get { return thumb; } set { thumb = value; Changed("Thumb"); } }
    public string Status { get { return status; } set { status = value; Changed("Status"); } }
    public bool Can { get { return can; } set { can = value; Changed("Can"); } } // false = pulsanti disabilitati
    public void Set(string s, bool c) { Status = s; Can = c; }
    public event PropertyChangedEventHandler PropertyChanged;
    void Changed(string n) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(n)); }
}

class Found { public bool List; public List<Wall> Items = new List<Wall>(); }

class Refused : Exception { public Refused(string m) : base(m) { } } // rifiuto deciso da noi (non un guasto di rete)

static class Remote
{
    public const string SceneMsg = "Non supportato (scena Wallpaper Engine)";
    public const string PartTag = ".vwdl.part"; // file in arrivo: non e' un video della libreria
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;
    const int MaxHtml = 5 * 1024 * 1024;
    const string UA = "VideoWallpaper/1.0";
    public static Func<string, string> Clean = s => s; // CleanName della Libreria

    static Remote() { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } // TLS 1.2 (non di default su .NET 4.0)

    public static bool TryWeb(string s, out Uri u)
    {
        return Uri.TryCreate((s ?? "").Trim(), UriKind.Absolute, out u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
    }
    static bool IsHut(Uri u) { string h = u.Host.ToLowerInvariant(); return h == "desktophut.com" || h.EndsWith(".desktophut.com"); }
    public static bool IsMedia(Uri u) { return u.Scheme == Uri.UriSchemeHttps && IsHut(u) && u.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase); }

    static HttpWebRequest Open(Uri u, bool text)
    {
        var r = (HttpWebRequest)WebRequest.Create(u);
        r.UserAgent = UA; r.Timeout = 30000; r.ReadWriteTimeout = 30000;
        if (text) r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        return r;
    }

    static byte[] Bytes(Uri u, int max, CancellationToken ct)
    {
        var rq = Open(u, true);
        using (ct.Register(rq.Abort))
        using (var rs = (HttpWebResponse)rq.GetResponse())
        using (var st = rs.GetResponseStream())
        {
            if (rs.ContentLength > max) throw new Refused("La risposta del sito e' troppo grande.");
            var ms = new MemoryStream(); var buf = new byte[16384]; int n;
            while ((n = st.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > max) throw new Refused("La risposta del sito e' troppo grande."); }
            return ms.ToArray();
        }
    }

    public static byte[] Thumb(string url, CancellationToken ct)
    {
        Uri u;
        if (url == null || !TryWeb(url, out u) || u.Scheme != Uri.UriSchemeHttps || !IsHut(u)) return null;
        return Bytes(u, 3 * 1024 * 1024, ct);
    }

    // ?page=N (sostituisce un eventuale page= gia' presente, tiene gli altri parametri)
    public static Uri PageUrl(Uri u, int page)
    {
        if (page <= 1) return u;
        string s = u.GetLeftPart(UriPartial.Query); int q = s.IndexOf('?');
        var parts = q < 0 ? new List<string>() : s.Substring(q + 1).Split('&').Where(p => p.Length > 0 && !p.StartsWith("page=", StringComparison.OrdinalIgnoreCase)).ToList();
        parts.Add("page=" + page);
        return new Uri((q < 0 ? s : s.Substring(0, q)) + "?" + string.Join("&", parts));
    }

    static string Attr(string tag, string name)
    {
        var m = Regex.Match(tag, "(?<![\\w-])" + name + "=\"([^\"]*)\"");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;
    }

    static string Pretty(string n) { return Clean(n).Replace('-', ' ').Replace('_', ' '); }

    // Elenco, pagina singola o link diretto. page = pagina dell'elenco (1 = quella indicata).
    public static Found Fetch(string input, int page, CancellationToken ct)
    {
        Uri u;
        if (!TryWeb(input, out u)) throw new Refused("Indirizzo non valido: deve iniziare con http:// o https://");
        var f = new Found();
        string ext = Path.GetExtension(u.AbsolutePath).ToLowerInvariant();
        if (ext == ".zip") throw new Refused(SceneMsg + ".");
        if (ext == ".mp4")
        {
            if (!IsMedia(u)) throw new Refused("Per sicurezza scarico solo video .mp4 in https da desktophut.com.");
            f.Items.Add(new Wall { Title = Pretty(Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(u.AbsolutePath))), Download = u.AbsoluteUri });
            return f;
        }
        string html = Encoding.UTF8.GetString(Bytes(PageUrl(u, page), MaxHtml, ct));
        if (html.Contains("id=\"primaryDownloadBtn\"") || Regex.IsMatch(html, "/files/[^\"'\\s]*\\.zip"))
        {
            var w = new Wall { Page = u.AbsoluteUri, Res = "" };
            var t = Regex.Match(html, "<meta property=\"og:title\" content=\"([^\"]*)\"");
            string title = t.Success ? WebUtility.HtmlDecode(t.Groups[1].Value) : Path.GetFileName(u.AbsolutePath);
            w.Title = Regex.Split(title, " [–|-] ")[0].Trim();
            var im = Regex.Match(html, "<meta property=\"og:image\" content=\"([^\"]*)\"");
            if (im.Success) w.Img = WebUtility.HtmlDecode(im.Groups[1].Value);
            Link(html, u, w);
            if (w.Scene) w.Res = "Scene";
            f.Items.Add(w);
            return f;
        }
        f.List = true;
        var seen = new HashSet<string>();
        foreach (Match m in Regex.Matches(html, "(<a\\s[^>]*class=\"[^\"]*wallpaper-card[^\"]*\"[^>]*>)(.*?)</a>", RegexOptions.Singleline))
        {
            string tag = m.Groups[1].Value, body = m.Groups[2].Value, href = Attr(tag, "href"); Uri pg;
            if (href == null || !Uri.TryCreate(u, href, out pg) || !TryWeb(pg.AbsoluteUri, out pg) || !IsHut(pg) || !seen.Add(pg.AbsoluteUri)) continue;
            string title = Attr(tag, "aria-label") ?? Regex.Replace(Attr(tag, "title") ?? "", "^Download | live wallpaper \\(.*$", "");
            var img = Regex.Match(body, "<img\\s[^>]*src=\"([^\"]+)\"");
            var res = Regex.Match(body, "class=\"badge-res\"[^>]*>\\s*([^<]*?)\\s*<");
            Uri iu;
            string r = res.Success ? WebUtility.HtmlDecode(res.Groups[1].Value) : "";
            f.Items.Add(new Wall
            {
                Page = pg.AbsoluteUri, Title = title.Trim().Length > 0 ? title.Trim() : Pretty(Path.GetFileName(pg.AbsolutePath)), Res = r,
                Img = img.Success && Uri.TryCreate(u, WebUtility.HtmlDecode(img.Groups[1].Value), out iu) ? iu.AbsoluteUri : null,
                Scene = r.Equals("Scene", StringComparison.OrdinalIgnoreCase)
            });
        }
        return f;
    }

    // Dalla pagina singola: link .mp4 (primaryDownloadBtn) oppure .zip = scena.
    static void Link(string html, Uri page, Wall w)
    {
        var m = Regex.Match(html, "<a\\s[^>]*id=\"primaryDownloadBtn\"[^>]*>");
        string href = m.Success ? Attr(m.Value, "href") : null; Uri hu;
        if (href == null)
        {
            if (Regex.IsMatch(html, "/files/[^\"'\\s]*\\.zip")) { w.Scene = true; return; }
            throw new Refused("Non trovo il link di download in questa pagina.");
        }
        if (!Uri.TryCreate(page, href, out hu)) throw new Refused("Il link di download non e' valido.");
        if (hu.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { w.Scene = true; return; }
        if (!IsMedia(hu)) throw new Refused("Il link di download non e' un video .mp4 di desktophut.com.");
        w.Download = hu.AbsoluteUri;
    }

    // Link .mp4 del wallpaper (scarica la pagina se serve). Scena = rifiuto.
    public static string Resolve(Wall w, CancellationToken ct)
    {
        if (w.Download == null && !w.Scene) Link(Encoding.UTF8.GetString(Bytes(new Uri(w.Page), MaxHtml, ct)), new Uri(w.Page), w);
        if (w.Scene) throw new Refused(SceneMsg + ".");
        return w.Download;
    }

    // Nome finale senza estensione: ID e parole inutili tolti da CleanName, caratteri non validi rimossi (niente path traversal).
    public static string FinalName(string url)
    {
        string n = Clean(Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(new Uri(url).AbsolutePath)));
        n = new string(n.Where(c => Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0).ToArray()).Trim().TrimEnd('.', ' ');
        if (n.Length > 120) n = n.Substring(0, 120).TrimEnd('.', ' ');
        return n.Length == 0 ? "wallpaper" : n;
    }

    // Scarica in <nome>.mp4.vwdl.part e rinomina a fine corsa. Ritorna il percorso finale. Su errore o annullo il .part sparisce.
    public static string Download(Uri media, string dir, string name, Action<long, long> progress, CancellationToken ct)
    {
        if (!IsMedia(media)) throw new Refused("Link di download non consentito.");
        string tmp = Path.Combine(dir, name + ".mp4" + PartTag);
        try
        {
            var rq = Open(media, false);
            using (ct.Register(rq.Abort))
            using (var rs = (HttpWebResponse)rq.GetResponse())
            {
                if (rs.ResponseUri.Scheme != Uri.UriSchemeHttps || !IsHut(rs.ResponseUri)) throw new Refused("Il sito ha reindirizzato altrove: scarico annullato.");
                string type = (rs.ContentType ?? "").ToLowerInvariant();
                if (!type.StartsWith("video/") && !type.StartsWith("application/octet-stream")) throw new Refused("Il sito non ha restituito un video (" + type + ").");
                long total = rs.ContentLength, got = 0;
                if (total > MaxBytes) throw new Refused("Il file supera 2 GB: non lo scarico.");
                var sw = Stopwatch.StartNew();
                progress(0, total);
                using (var st = rs.GetResponseStream())
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buf = new byte[81920]; int n;
                    while ((n = st.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        got += n;
                        if (got > MaxBytes) throw new Refused("Il file supera 2 GB: interrotto.");
                        fs.Write(buf, 0, n);
                        if (sw.ElapsedMilliseconds >= 120) { sw.Restart(); progress(got, total); }
                    }
                }
                if (got == 0 || (total > 0 && got != total)) throw new IOException("Download incompleto: riprova.");
                progress(got, total);
            }
            string fin = Path.Combine(dir, name + ".mp4");
            for (int i = 2; File.Exists(fin); i++) fin = Path.Combine(dir, name + " (" + i + ").mp4");
            File.Move(tmp, fin);
            return fin;
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    public static string Explain(Exception ex)
    {
        var we = ex as WebException;
        if (we != null)
        {
            switch (we.Status)
            {
                case WebExceptionStatus.Timeout: return "Il sito non risponde (tempo scaduto).";
                case WebExceptionStatus.NameResolutionFailure:
                case WebExceptionStatus.ConnectFailure: return "Non riesco a collegarmi al sito: controlla la connessione.";
                case WebExceptionStatus.SecureChannelFailure:
                case WebExceptionStatus.TrustFailure: return "Connessione sicura non riuscita.";
                case WebExceptionStatus.RequestCanceled: return "Operazione annullata.";
                case WebExceptionStatus.ProtocolError:
                    var r = we.Response as HttpWebResponse;
                    return "Il sito ha risposto con errore " + (r == null ? "" : ((int)r.StatusCode).ToString()) + ".";
            }
            return "Errore di rete: " + we.Message;
        }
        return ex.Message;
    }
}

// "Scarica da sito": modal con campo URL, griglia di card, coda di download (uno alla volta). La rete sta in Remote.cs.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

static partial class Library
{
    const string SiteHome = "https://www.desktophut.com/";

    class Job { public Wall W; public bool Apply; }

    static readonly ObservableCollection<Wall> walls = new ObservableCollection<Wall>();
    static readonly Queue<Job> jobs = new Queue<Job>();
    static CancellationTokenSource netCts = new CancellationTokenSource(), dlCts; // netCts: elenco e miniature; dlCts: il download in corso
    static bool dlBusy, siteLoading;
    static int sitePage;
    static string siteBase;
    static FrameworkElement siteModal, siteDl;
    static TextBox siteUrl;
    static Button siteGo, siteMore;
    static TextBlock siteMsg, siteDlText;
    static ProgressBar siteBar;

    static void InitSite()
    {
        Remote.Clean = CleanName;
        siteModal = Get<FrameworkElement>("siteModal"); siteDl = Get<FrameworkElement>("siteDl");
        siteUrl = Get<TextBox>("siteUrl"); siteGo = Get<Button>("siteGo"); siteMore = Get<Button>("siteMore");
        siteMsg = Get<TextBlock>("siteMsg"); siteDlText = Get<TextBlock>("siteDlText"); siteBar = Get<ProgressBar>("siteBar");
        var items = Get<ItemsControl>("siteItems");
        items.ItemsSource = walls;
        Get<Button>("pickSite").Click += (s, e) => { CloseImportModal(); OpenSite(); };
        siteGo.Click += (s, e) => SiteLoad(false);
        siteMore.Click += (s, e) => SiteLoad(true);
        siteUrl.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; SiteLoad(false); } };
        Get<Button>("siteClose").Click += (s, e) => CloseSite();
        Get<Button>("siteCancel").Click += (s, e) => CancelDownloads();
        items.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) => // i due pulsanti di ogni card (DataTemplate: niente handler da XAML)
        {
            var b = e.OriginalSource as Button;
            var w = b == null ? null : b.DataContext as Wall;
            string id = b == null ? null : System.Windows.Automation.AutomationProperties.GetAutomationId(b);
            if (w == null || (id != "get" && id != "apply")) return;
            e.Handled = true;
            Enqueue(w, id == "apply");
        }));
        win.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && siteModal.Visibility == Visibility.Visible) { CloseSite(); e.Handled = true; } };
        win.Closed += (s, e) => { netCts.Cancel(); CancelDownloads(); walls.Clear(); siteLoading = false; };
    }

    static void OpenSite()
    {
        foreach (var x in new[] { libView, monView, setView, hdr }) x.IsEnabled = false;
        if (siteUrl.Text.Length == 0) siteUrl.Text = SiteHome;
        siteModal.Visibility = Visibility.Visible;
        ModalIn(siteModal, "siteCard");
        siteUrl.Focus();
        siteUrl.CaretIndex = siteUrl.Text.Length;
    }

    static void CloseSite() // i download in corso continuano: si rivedono riaprendo il pannello
    {
        siteModal.Visibility = Visibility.Collapsed;
        foreach (var x in new[] { libView, monView, setView, hdr }) x.IsEnabled = true;
        importBtn.Focus();
    }

    static void SiteLoad(bool more)
    {
        if (siteLoading) return;
        Uri u;
        if (!Remote.TryWeb(siteUrl.Text, out u)) { siteMsg.Text = "Scrivi un indirizzo che inizi con http:// o https://"; return; }
        if (more) sitePage++;
        else { netCts.Cancel(); netCts = new CancellationTokenSource(); walls.Clear(); siteBase = siteUrl.Text.Trim(); sitePage = 1; siteMore.Visibility = Visibility.Collapsed; }
        var ct = netCts.Token; string b = siteBase; int pg = sitePage;
        siteLoading = true; siteGo.IsEnabled = false; siteMore.IsEnabled = false;
        siteMsg.Text = "Carico...";
        Task.Factory.StartNew(() => Remote.Fetch(b, pg, ct), ct).ContinueWith(t =>
        {
            if (win == null || ct.IsCancellationRequested) return;
            siteLoading = false; siteGo.IsEnabled = true; siteMore.IsEnabled = true;
            if (t.IsFaulted) { siteMsg.Text = Remote.Explain(t.Exception.GetBaseException()); if (more) sitePage--; return; }
            var known = new HashSet<string>(walls.Select(x => x.Page ?? x.Download));
            var add = t.Result.Items.Where(x => known.Add(x.Page ?? x.Download)).ToList();
            foreach (var w in add) { Mark(w); walls.Add(w); }
            siteMore.Visibility = t.Result.List && add.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            siteMsg.Text = add.Count == 0
                ? (more ? "Non ci sono altri risultati." : "Nessun wallpaper trovato in questa pagina. Il sito supportato è desktophut.com.")
                : walls.Count + " wallpaper";
            LoadThumbs(add, ct);
            if (!t.Result.List && add.Count == 1 && add[0].Page == null) Enqueue(add[0], false); // link diretto: si scarica subito
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // Stato iniziale della card: scena (non riproducibile), gia' in libreria, oppure scaricabile.
    static void Mark(Wall w)
    {
        if (w.Scene) { w.Set(Remote.SceneMsg, false); return; }
        string key = w.Img ?? w.Download;
        if (key != null && Existing(Dir, Remote.FinalName(key)) != null) w.Set("Già in libreria", false);
    }

    static string Existing(string dir, string name)
    {
        return Exts.Select(x => System.IO.Path.Combine(dir, name + x)).FirstOrDefault(File.Exists);
    }

    // Miniature in memoria (.webp: serve l'estensione WebP di Windows). Se non si decodificano la card resta col solo titolo.
    static void LoadThumbs(List<Wall> items, CancellationToken ct)
    {
        var ui = win.Dispatcher;
        Task.Factory.StartNew(() =>
        {
            try
            {
                Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, w =>
                {
                    try
                    {
                        var data = Remote.Thumb(w.Img, ct);
                        if (data == null) return;
                        var bi = new BitmapImage();
                        bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.StreamSource = new MemoryStream(data); bi.EndInit(); bi.Freeze();
                        ui.BeginInvoke(new Action(() => w.Thumb = bi));
                    }
                    catch { }
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    // ---- coda di download: uno alla volta ----

    static void Enqueue(Wall w, bool apply)
    {
        w.Set("In coda", false);
        jobs.Enqueue(new Job { W = w, Apply = apply });
        NextJob();
    }

    static void NextJob()
    {
        if (dlBusy || jobs.Count == 0 || win == null) return;
        dlBusy = true;
        var j = jobs.Dequeue();
        var ct = (dlCts = new CancellationTokenSource()).Token;
        string dir = Dir;
        var ui = win.Dispatcher;
        siteDl.Visibility = Visibility.Visible;
        siteBar.IsIndeterminate = true;
        siteDlText.Text = j.W.Title;
        j.W.Set("Scarico...", false);
        Task.Factory.StartNew(() =>
        {
            string url = Remote.Resolve(j.W, ct), name = Remote.FinalName(url);
            string have = Existing(dir, name);
            if (have != null) return Tuple.Create(have, true);
            Directory.CreateDirectory(dir);
            return Tuple.Create(Remote.Download(new Uri(url), dir, name, (got, total) => ui.BeginInvoke(new Action(() => Progress(j.W, got, total))), ct), false);
        }).ContinueWith(t =>
        {
            dlBusy = false;
            if (win == null) return;
            var w = j.W;
            if (t.IsFaulted)
            {
                var ex = t.Exception.GetBaseException();
                if (ct.IsCancellationRequested) w.Set("Annullato", true);
                else if (w.Scene) w.Set(Remote.SceneMsg, false);
                else w.Set("Non riuscito: " + Remote.Explain(ex), true);
            }
            else
            {
                w.Set(t.Result.Item2 ? "Già in libreria" : "Scaricato", false);
                AddDownloaded(t.Result.Item1, j.Apply);
            }
            if (jobs.Count == 0) siteDl.Visibility = Visibility.Collapsed;
            NextJob();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    static void Progress(Wall w, long got, long total)
    {
        if (win == null || !dlBusy) return;
        siteBar.IsIndeterminate = total <= 0;
        siteBar.Maximum = Math.Max(1, total); siteBar.Value = got;
        siteDlText.Text = w.Title + "  " + Mb(got) + (total > 0 ? " / " + Mb(total) : "");
        if (total > 0) w.Status = "Scarico " + (int)(100.0 * got / total) + "%";
    }

    static void CancelDownloads()
    {
        foreach (var j in jobs) j.W.Set("Annullato", true);
        jobs.Clear();
        if (dlCts != null) dlCts.Cancel();
    }

    // Aggiunge la clip alla Libreria senza toccare la selezione (salvo "Scarica e applica": allora diventa quella scelta e attiva).
    static void AddDownloaded(string path, bool apply)
    {
        if (!string.Equals(System.IO.Path.GetDirectoryName(path), System.IO.Path.GetFullPath(Dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return; // cartella cambiata nel frattempo
        var c = clips.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        if (c == null) { AddClip(path); listing = Listing(); c = clips.Last(); }
        if (apply || Sel == null) { list.SelectedItem = c; list.ScrollIntoView(c); } // senza selezione (libreria vuota) la prima clip diventa quella scelta
        if (apply) { App.SetVideo(path); App.Tick(null, null); }
        Refresh();
    }
}

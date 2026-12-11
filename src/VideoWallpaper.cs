// Video Wallpaper, motore MVP: mp4 in loop dietro le icone, icona nel tray, pausa automatica.
// Compilazione: build.sh (csc.exe di .NET Framework 4, gia' presente in ogni Windows 10/11).
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;
using Wpf = System.Windows;

static class N
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
    [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, UIntPtr w, IntPtr l, uint f, uint t, out UIntPtr r);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint st, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    public const uint WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, SS_BLACKRECT = 4;
    public const uint WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    public const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
}

static class App
{
    // VW_HOME: cartella dati alternativa (prove su una copia isolata, senza toccare istanza e registro dell'utente)
    internal static readonly string TestHome = Environment.GetEnvironmentVariable("VW_HOME");
    internal static readonly string Dir = TestHome ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VideoWallpaper");
    static readonly string CfgFile = Path.Combine(Dir, "layout.txt"), OldCfgFile = Path.Combine(Dir, "video.txt");
    static readonly string StateFile = Path.Combine(Dir, "state.txt"); // stato leggibile: serve anche ai test
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string SettingsKey = @"Software\VideoWallpaper"; // BatteryPause = "0" | "1" (Span: vecchia impostazione, letta solo per migrare)

    sealed class Surface // un host + superficie WPF + video, su un monitor (o sull'intero desktop virtuale in "span")
    {
        public string Dev, Path;
        public System.Drawing.Rectangle Bounds;
        public IntPtr Host;
        public HwndSource Src;
        public MediaElement Media;
        public bool Playing;
    }

    static IntPtr progman;
    static readonly System.Collections.Generic.List<Surface> surfaces = new System.Collections.Generic.List<Surface>();
    static readonly bool ModernShell = Environment.OSVersion.Version.Build >= 26100; // 24H2+: WorkerW dentro Progman
    static string lastState = "", failWhy = "", attachedSig = "";
    // Layout: "span" = un video esteso sull'intero desktop, "dup" = lo stesso video su ogni monitor, "per" = un video (o nessuno) per monitor
    static string mode = "span", single, fit = "fill"; // fit: "fill" riempie e taglia, "fit" mostra tutto con bande nere, "stretch" deforma
    static readonly System.Collections.Generic.Dictionary<string, string> perMon = new System.Collections.Generic.Dictionary<string, string>();
    static bool attached, manualPause, locked, batteryPause = true;
    static WF.NotifyIcon tray;
    static WF.ToolStripMenuItem pauseItem;

    static void WriteState(string s)
    {
        if (s == lastState) return;
        lastState = s;
        File.WriteAllText(StateFile, s);
    }

    // ---- aggancio al desktop -------------------------------------------------

    static IntPtr FindChildWorker(IntPtr parent) // 24H2+: WorkerW figlio di Progman, il piu' grande
    {
        IntPtr best = IntPtr.Zero; long area = -1;
        for (IntPtr w = N.FindWindowEx(parent, IntPtr.Zero, "WorkerW", null); w != IntPtr.Zero; w = N.FindWindowEx(parent, w, "WorkerW", null))
        {
            N.RECT r; N.GetWindowRect(w, out r);
            long a = (long)(r.R - r.L) * (r.B - r.T);
            if (a > area) { area = a; best = w; }
        }
        return best;
    }

    static IntPtr FindClassicWorker() // pre-24H2: WorkerW fratello, dopo quello con SHELLDLL_DefView
    {
        IntPtr found = IntPtr.Zero;
        N.EnumWindows((h, l) =>
        {
            if (N.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                found = N.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // Cosa mostrare ora: una Surface per ogni area con un video.
    static System.Collections.Generic.List<Surface> Plan()
    {
        var l = new System.Collections.Generic.List<Surface>();
        if (mode == "span") { if (single != null) l.Add(new Surface { Bounds = WF.SystemInformation.VirtualScreen, Path = single }); return l; }
        foreach (var m in WF.Screen.AllScreens)
        {
            string p = single;
            if (mode == "per" && !perMon.TryGetValue(m.DeviceName, out p)) p = null;
            if (p != null) l.Add(new Surface { Dev = m.DeviceName, Bounds = m.Bounds, Path = p });
        }
        return l;
    }

    static string Sig(System.Collections.Generic.List<Surface> plan) { return string.Join("|", plan.Select(s => s.Dev + s.Bounds)); } // geometria, non i video: cambiare video non riaggancia

    static bool Attach(System.Collections.Generic.List<Surface> plan)
    {
        progman = N.FindWindow("Progman", null);
        if (progman == IntPtr.Zero) { failWhy = "Progman assente"; return false; }
        UIntPtr res;
        N.SendMessageTimeout(progman, 0x052C, new UIntPtr(0xD), new IntPtr(1), 0, 1000, out res);
        Thread.Sleep(300);

        bool modern = ModernShell; // scelta per versione, non per tentativo: se il WorkerW non c'e' ancora, si riprova al Tick
        IntPtr worker = modern ? FindChildWorker(progman) : FindClassicWorker();
        if (worker == IntPtr.Zero) { failWhy = (modern ? "WorkerW figlio di Progman" : "WorkerW classico") + " non trovato"; return false; }
        IntPtr defView = N.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        IntPtr parent = modern ? progman : worker;
        N.RECT pr; N.GetWindowRect(parent, out pr);
        // 24H2: subito sotto SHELLDLL_DefView (icone sopra, WorkerW di sistema sotto).
        IntPtr after = (modern && defView != IntPtr.Zero) ? defView : IntPtr.Zero;

        foreach (var s in plan)
        {
            int x = s.Bounds.Left - pr.L, y = s.Bounds.Top - pr.T, w = s.Bounds.Width, h = s.Bounds.Height;
            // Host Win32 layered fin dalla creazione (su una Window WPF il bit LAYERED non si applica);
            // dentro, la superficie WPF come figlia normale.
            s.Host = N.CreateWindowEx(N.WS_EX_LAYERED | N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE, "Static", "",
                N.WS_CHILD | N.WS_VISIBLE | N.SS_BLACKRECT, x, y, w, h, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            surfaces.Add(s); // subito in lista: se qualcosa fallisce, Detach pulisce anche questa
            if (s.Host == IntPtr.Zero) { failWhy = "CreateWindowEx fallita, errore " + Marshal.GetLastWin32Error(); Detach(); return false; }
            N.SetLayeredWindowAttributes(s.Host, 0, 255, 2);
            s.Src = new HwndSource(new HwndSourceParameters("VideoWallpaper", w, h) { ParentWindow = s.Host, WindowStyle = (int)(N.WS_CHILD | N.WS_VISIBLE) });
            var surf = s;
            s.Media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Volume = 0, Stretch = FitStretch(), Source = new Uri(s.Path) };
            s.Media.MediaEnded += (o, e) => { surf.Media.Position = TimeSpan.Zero; if (surf.Playing) surf.Media.Play(); };
            s.Media.MediaFailed += (o, e) =>
            {
                tray.ShowBalloonTip(5000, "Video Wallpaper", "Impossibile riprodurre il video. Prova un mp4 H.264.", WF.ToolTipIcon.Warning);
                Forget(surf.Path); // il Tick stacca l'host e torna lo sfondo normale
            };
            s.Src.RootVisual = new Border { Background = Brushes.Black, Child = s.Media };
            N.SetWindowPos(s.Host, after, x, y, w, h, N.SWP_NOACTIVATE | N.SWP_SHOWWINDOW);
        }
        attachedSig = Sig(plan);
        attached = true;
        return true;
    }

    static void Detach()
    {
        attached = false;
        foreach (var s in surfaces)
        {
            // Se Explorer e' morto, Windows ha gia' distrutto host e superficie WPF: niente da fare su Src.
            if (s.Src != null && !s.Src.IsDisposed) { s.Src.RootVisual = null; s.Src.Dispose(); }
            if (s.Host != IntPtr.Zero) N.DestroyWindow(s.Host);
        }
        surfaces.Clear();
    }

    // ---- pausa automatica ----------------------------------------------------

    static WF.Screen CoveredScreen() // il monitor su cui la finestra in primo piano e' massimizzata o a schermo intero
    {
        IntPtr f = N.GetForegroundWindow();
        if (f == IntPtr.Zero || N.IsIconic(f)) return null;
        var cn = new StringBuilder(64); N.GetClassName(f, cn, 64);
        string c = cn.ToString();
        if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return null;
        N.RECT r; N.GetWindowRect(f, out r);
        var sc = WF.Screen.FromHandle(f);
        var wa = sc.WorkingArea;
        return r.L <= wa.Left && r.T <= wa.Top && r.R >= wa.Right && r.B >= wa.Bottom ? sc : null;
    }

    static string PauseReason() // motivi che fermano tutti i monitor
    {
        if (manualPause) return "manuale";
        if (locked) return "schermo bloccato";
        if (batteryPause && WF.SystemInformation.PowerStatus.PowerLineStatus == WF.PowerLineStatus.Offline) return "a batteria";
        return null;
    }

    internal static void Tick(object s, EventArgs e)
    {
        // Senza video non si copre lo sfondo vero con un rettangolo nero.
        var plan = Plan();
        if (plan.Count == 0) { if (attached) Detach(); WriteState("nessun video"); return; }
        if (attached && (Sig(plan) != attachedSig || N.FindWindow("Progman", null) != progman || !N.IsWindow(surfaces[0].Host))) Detach(); // monitor cambiati o Explorer riavviato
        if (!attached && !Attach(plan)) { WriteState("non agganciato: " + failWhy); return; }

        for (int i = 0; i < surfaces.Count; i++) // stessa geometria, video diverso: si cambia solo la sorgente
            if (surfaces[i].Path != plan[i].Path) { surfaces[i].Path = plan[i].Path; surfaces[i].Playing = false; surfaces[i].Media.Source = new Uri(plan[i].Path); }

        foreach (var sf in surfaces) if (sf.Media.Stretch != FitStretch()) sf.Media.Stretch = FitStretch();

        string why = PauseReason();
        var cov = CoveredScreen();
        bool any = false;
        foreach (var sf in surfaces)
        {
            // in "span" l'unico video si ferma solo se la finestra copre il monitor principale
            bool covered = cov != null && (sf.Dev == null ? cov.Primary : cov.DeviceName == sf.Dev);
            bool want = why == null && !covered;
            if (want != sf.Playing) { sf.Playing = want; if (want) sf.Media.Play(); else sf.Media.Pause(); }
            any |= want;
        }
        WriteState(any ? "in riproduzione" : "in pausa: " + (why ?? "finestra a schermo intero"));
    }

    // ---- layout e configurazione ---------------------------------------------

    internal static string Fit { get { return fit; } }
    internal static string Mode { get { return mode; } }
    internal static string State { get { return lastState; } }
    internal static System.Collections.Generic.IEnumerable<string> ActivePaths { get { return mode == "per" ? perMon.Values.Distinct() : (single == null ? Enumerable.Empty<string>() : new[] { single }); } }
    internal static bool IsActive(string path) { return ActivePaths.Contains(path, StringComparer.OrdinalIgnoreCase); }
    internal static string MonitorPath(string dev) { string p; return perMon.TryGetValue(dev, out p) ? p : null; }

    static Stretch FitStretch() { return fit == "fit" ? Stretch.Uniform : fit == "stretch" ? Stretch.Fill : Stretch.UniformToFill; }

    static void Save() { WriteCfg(); Tick(null, null); }

    static void WriteCfg()
    {
        var l = new System.Collections.Generic.List<string> { "mode=" + mode, "fit=" + fit };
        if (single != null) l.Add("video=" + single);
        foreach (var kv in perMon) l.Add("monitor:" + kv.Key + "=" + kv.Value);
        File.WriteAllLines(CfgFile, l.ToArray());
    }

    static void Load()
    {
        if (File.Exists(CfgFile))
            foreach (var line in File.ReadAllLines(CfgFile))
            {
                int i = line.IndexOf('='); if (i < 0) continue;
                string k = line.Substring(0, i), v = line.Substring(i + 1).Trim();
                if (k == "fit" && (v == "fill" || v == "fit" || v == "stretch")) fit = v;
                else if (k == "mode" && (v == "span" || v == "dup" || v == "per")) mode = v;
                else if (k == "video" && File.Exists(v)) single = v;
                else if (k.StartsWith("monitor:") && File.Exists(v)) perMon[k.Substring(8)] = v;
            }
        else if (File.Exists(OldCfgFile)) // migrazione dalla versione precedente: video.txt + impostazione Span
        {
            string v = File.ReadAllText(OldCfgFile).Trim();
            if (File.Exists(v)) single = v;
            using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey)) if (k != null && (k.GetValue("Span") as string) == "0") mode = "dup";
            WriteCfg(); File.Delete(OldCfgFile); // un solo file di configurazione
        }
    }

    internal static void SetVideo(string path) // span/dup: il video di tutti; in "per" passa a span
    {
        single = path;
        if (mode == "per") mode = "span";
        Save();
    }

    // Applica in blocco la bozza della scheda Monitor: un solo salvataggio, un solo Tick (niente stati intermedi a schermo).
    internal static void SetLayout(string m, string video, System.Collections.Generic.Dictionary<string, string> per, string f)
    {
        fit = f;
        if (per != null) { perMon.Clear(); foreach (var kv in per) perMon[kv.Key] = kv.Value; }
        if (video != null) single = video;
        if (m != "per" && single == null) single = perMon.Values.FirstOrDefault();
        mode = m;
        Save();
    }

    internal static void SetMonitor(string dev, string path) // null = nessun video su quel monitor
    {
        if (path == null) perMon.Remove(dev); else perMon[dev] = path;
        Save();
    }

    internal static void Forget(string path) // togli un video da ovunque (rimosso dalla libreria o non riproducibile)
    {
        if (string.Equals(single, path, StringComparison.OrdinalIgnoreCase)) single = null;
        foreach (var k in perMon.Where(kv => string.Equals(kv.Value, path, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList()) perMon.Remove(k);
        Save();
    }

    internal static void Renamed(string old, string nw) // il file e' stato rinominato su disco: la configurazione lo segue
    {
        bool ch = false;
        if (string.Equals(single, old, StringComparison.OrdinalIgnoreCase)) { single = nw; ch = true; }
        foreach (var k in perMon.Where(kv => string.Equals(kv.Value, old, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList()) { perMon[k] = nw; ch = true; }
        if (ch) Save();
    }

    internal static void StopWallpaper() // "Ferma sfondo": resta fermo anche al riavvio (layout senza video)
    {
        single = null;
        perMon.Clear();
        Save(); // Tick: stacca gli host e torna lo sfondo normale
    }

    static string PickVideo()
    {
        using (var d = new WF.OpenFileDialog { Title = "Scegli il video per lo sfondo", Filter = "Video|*.mp4;*.m4v;*.mov;*.wmv;*.avi|Tutti i file|*.*" })
            return d.ShowDialog() == WF.DialogResult.OK ? d.FileName : null;
    }

    static void BuildTray()
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Libreria", null, (s, e) => Library.Show());
        menu.Items.Add("Scegli video...", null, (s, e) => { var p = PickVideo(); if (p != null) SetVideo(p); });
        pauseItem = new WF.ToolStripMenuItem("Pausa");
        pauseItem.Click += (s, e) => { manualPause = !manualPause; pauseItem.Text = manualPause ? "Riprendi" : "Pausa"; Tick(null, null); };
        menu.Items.Add(pauseItem);
        if (WF.SystemInformation.PowerStatus.BatteryChargeStatus != WF.BatteryChargeStatus.NoSystemBattery) // solo portatili
        {
            var bat = new WF.ToolStripMenuItem("Pausa quando va a batteria") { CheckOnClick = true, Checked = batteryPause };
            bat.Click += (s, e) =>
            {
                batteryPause = bat.Checked;
                using (var k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue("BatteryPause", batteryPause ? "1" : "0");
                Tick(null, null);
            };
            menu.Items.Add(bat);
        }
        var auto = new WF.ToolStripMenuItem("Avvia con Windows") { CheckOnClick = true };
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) auto.Checked = k != null && k.GetValue("VideoWallpaper") != null;
        auto.Click += (s, e) =>
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (auto.Checked) k.SetValue("VideoWallpaper", "\"" + WF.Application.ExecutablePath + "\"");
                else k.DeleteValue("VideoWallpaper", false);
        };
        menu.Items.Add(auto);
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Esci", null, (s, e) => Quit());
        tray = new WF.NotifyIcon { Icon = Library.AppIcon(WF.SystemInformation.SmallIconSize), Text = "Video Wallpaper", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (s, e) => Library.Show();
    }

    static void Quit()
    {
        Detach();
        tray.Visible = false;
        tray.Dispose();
        Wpf.Application.Current.Shutdown();
    }

    [STAThread]
    static void Main()
    {
        bool first;
        var mutex = new Mutex(true, TestHome == null ? "VideoWallpaper.Single" : "VideoWallpaper.Single.Test", out first);
        if (!first) return;
        N.SetProcessDPIAware();
        Directory.CreateDirectory(Dir);
        AppDomain.CurrentDomain.UnhandledException += (o, e) => File.WriteAllText(StateFile, "errore: " + e.ExceptionObject);
        var app = new Wpf.Application { ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown };

        using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey)) { batteryPause = k == null || (k.GetValue("BatteryPause") as string) != "0"; }
        BuildTray();
        SystemEvents.SessionSwitch += (s, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
        };

        Load();
        if (Plan().Count == 0) Library.Show(); // primo avvio o sfondo fermato: si sceglie dalla libreria

        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += Tick;
        t.Start();
        Tick(null, null);
        app.Run();
        GC.KeepAlive(mutex);
    }
}

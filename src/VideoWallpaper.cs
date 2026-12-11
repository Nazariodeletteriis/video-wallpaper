// Video Wallpaper, motore MVP: mp4 in loop dietro le icone, icona nel tray, pausa automatica.
// Compilazione: build.sh (csc.exe di .NET Framework 4, gia' presente in ogni Windows 10/11).
using System;
using System.IO;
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
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VideoWallpaper");
    static readonly string CfgFile = Path.Combine(Dir, "video.txt");
    static readonly string StateFile = Path.Combine(Dir, "state.txt"); // stato leggibile: serve anche ai test
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string SettingsKey = @"Software\VideoWallpaper"; // BatteryPause = "0" | "1"

    static IntPtr progman, host;
    static HwndSource src;
    static MediaElement media;
    static readonly Border root = new Border { Background = Brushes.Black };
    static volatile bool displayChanged; // il gestore SystemEvents non e' sul thread UI: segnala soltanto
    static readonly bool ModernShell = Environment.OSVersion.Version.Build >= 26100; // 24H2+: WorkerW dentro Progman
    static string videoPath, lastState = "", failWhy = "";
    static bool attached, manualPause, locked, playing, batteryPause = true;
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

    static bool Attach()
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

        var scr = WF.Screen.PrimaryScreen.Bounds;
        N.RECT pr; N.GetWindowRect(parent, out pr);
        int x = scr.Left - pr.L, y = scr.Top - pr.T;

        // Host Win32 layered fin dalla creazione (su una Window WPF il bit LAYERED non si applica);
        // dentro, la superficie WPF come figlia normale.
        host = N.CreateWindowEx(N.WS_EX_LAYERED | N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE, "Static", "",
            N.WS_CHILD | N.WS_VISIBLE | N.SS_BLACKRECT, x, y, scr.Width, scr.Height, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (host == IntPtr.Zero) { failWhy = "CreateWindowEx fallita, errore " + Marshal.GetLastWin32Error(); return false; }
        N.SetLayeredWindowAttributes(host, 0, 255, 2);
        src = new HwndSource(new HwndSourceParameters("VideoWallpaper", scr.Width, scr.Height)
        {
            ParentWindow = host,
            WindowStyle = (int)(N.WS_CHILD | N.WS_VISIBLE)
        });
        src.RootVisual = root;

        // 24H2: subito sotto SHELLDLL_DefView (icone sopra, WorkerW di sistema sotto).
        IntPtr after = (modern && defView != IntPtr.Zero) ? defView : IntPtr.Zero;
        N.SetWindowPos(host, after, x, y, scr.Width, scr.Height, N.SWP_NOACTIVATE | N.SWP_SHOWWINDOW);
        attached = true;
        if (videoPath != null) { if (playing) media.Play(); else media.Pause(); }
        return true;
    }

    static void Detach()
    {
        attached = false;
        // Se Explorer e' morto, Windows ha gia' distrutto host e superficie WPF: niente da fare su src.
        if (src != null && !src.IsDisposed) { src.RootVisual = null; src.Dispose(); }
        src = null;
        if (host != IntPtr.Zero) { N.DestroyWindow(host); host = IntPtr.Zero; }
    }

    // ---- pausa automatica ----------------------------------------------------

    static bool ForegroundCoversDesktop()
    {
        IntPtr f = N.GetForegroundWindow();
        if (f == IntPtr.Zero || N.IsIconic(f)) return false;
        var cn = new StringBuilder(64); N.GetClassName(f, cn, 64);
        string c = cn.ToString();
        if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd") return false;
        N.RECT r; N.GetWindowRect(f, out r);
        var wa = WF.Screen.PrimaryScreen.WorkingArea; // finestra massimizzata o a schermo intero
        return r.L <= wa.Left && r.T <= wa.Top && r.R >= wa.Right && r.B >= wa.Bottom;
    }

    static string PauseReason()
    {
        if (manualPause) return "manuale";
        if (locked) return "schermo bloccato";
        if (batteryPause && WF.SystemInformation.PowerStatus.PowerLineStatus == WF.PowerLineStatus.Offline) return "a batteria";
        if (ForegroundCoversDesktop()) return "finestra a schermo intero";
        return null;
    }

    static void Tick(object s, EventArgs e)
    {
        // Senza video non si copre lo sfondo vero con un rettangolo nero.
        if (videoPath == null) { if (attached) Detach(); WriteState("nessun video"); return; }
        if (displayChanged) { displayChanged = false; Detach(); }
        if (attached && (N.FindWindow("Progman", null) != progman || !N.IsWindow(host))) Detach(); // Explorer riavviato
        if (!attached && !Attach()) { WriteState("non agganciato: " + failWhy); return; }

        string why = PauseReason();
        bool want = why == null;
        if (want != playing) { playing = want; if (want) media.Play(); else media.Pause(); }
        WriteState(want ? "in riproduzione" : "in pausa: " + why);
    }

    // ---- video, tray ---------------------------------------------------------

    static void SetVideo(string path)
    {
        videoPath = path;
        File.WriteAllText(CfgFile, path);
        media.Source = new Uri(path);
        playing = true;
        media.Play();
    }

    static string PickVideo()
    {
        using (var d = new WF.OpenFileDialog { Title = "Scegli il video per lo sfondo", Filter = "Video|*.mp4;*.m4v;*.mov;*.wmv;*.avi|Tutti i file|*.*" })
            return d.ShowDialog() == WF.DialogResult.OK ? d.FileName : null;
    }

    static void BuildTray()
    {
        var menu = new WF.ContextMenuStrip();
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
        tray = new WF.NotifyIcon { Icon = System.Drawing.SystemIcons.Application, Text = "Video Wallpaper", ContextMenuStrip = menu, Visible = true };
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
        var mutex = new Mutex(true, "VideoWallpaper.Single", out first);
        if (!first) return;
        N.SetProcessDPIAware();
        Directory.CreateDirectory(Dir);
        AppDomain.CurrentDomain.UnhandledException += (o, e) => File.WriteAllText(StateFile, "errore: " + e.ExceptionObject);
        var app = new Wpf.Application { ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown };

        media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Volume = 0, Stretch = Stretch.UniformToFill };
        media.MediaEnded += (s, e) => { media.Position = TimeSpan.Zero; if (playing) media.Play(); };
        media.MediaFailed += (s, e) =>
        {
            videoPath = null; // il Tick stacca l'host e torna lo sfondo normale
            tray.ShowBalloonTip(5000, "Video Wallpaper", "Impossibile riprodurre il video. Prova un mp4 H.264.", WF.ToolTipIcon.Warning);
        };

        root.Child = media;
        using (var k = Registry.CurrentUser.OpenSubKey(SettingsKey)) batteryPause = k == null || (k.GetValue("BatteryPause") as string) != "0";
        BuildTray();
        SystemEvents.DisplaySettingsChanged += (s, e) => displayChanged = true;
        SystemEvents.SessionSwitch += (s, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
            else if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
        };

        string saved = File.Exists(CfgFile) ? File.ReadAllText(CfgFile).Trim() : null;
        string v = (saved != null && File.Exists(saved)) ? saved : PickVideo();
        if (v != null) SetVideo(v);

        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += Tick;
        t.Start();
        Tick(null, null);
        app.Run();
        GC.KeepAlive(mutex);
    }
}

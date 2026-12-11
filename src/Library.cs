// Finestra "Libreria": UI in XAML caricato a runtime (csc non compila .xaml), logica in codice.
// Perche' XAML a runtime e non UI in codice: stili e ControlTemplate (focus ring, hover, selezione)
// sono dichiarativi e leggibili; costruirli con FrameworkElementFactory sarebbe 3x piu' lungo.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WF = System.Windows.Forms;

namespace VW
{
    // Raggio d'angolo = meta' dell'altezza (+ offset da ConverterParameter): pillole vere a qualsiasi altezza. Pubblica: la risolve il parser XAML.
    public class HalfConv : System.Windows.Data.IValueConverter
    {
        public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c)
        {
            double h = v is double ? (double)v : 0;
            double off = p == null ? 0 : double.Parse((string)p, System.Globalization.CultureInfo.InvariantCulture);
            return new CornerRadius(Math.Max(0, h / 2 + off));
        }
        public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) { throw new NotSupportedException(); }
    }
}

public class Clip : INotifyPropertyChanged
{
    public string Path { get; set; }
    public string Name { get; set; } // nome da mostrare (senza estensione, '-' e '_' come spazi)
    public string Size { get; set; } // peso, es. "38 MB"
    ImageSource thumb;
    public ImageSource Thumb
    {
        get { return thumb; }
        set { thumb = value; var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs("Thumb")); }
    }
    bool active;
    public bool Active // true = e' lo sfondo in uso: mostra il badge "In uso" sulla card
    {
        get { return active; }
        set { if (active == value) return; active = value; var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs("Active")); }
    }
    public event PropertyChangedEventHandler PropertyChanged;
    public override string ToString() { return Active ? Name + ", in uso" : Name; } // nome letto dagli screen reader
}

static partial class Library
{
    static readonly string DefaultDir = System.IO.Path.Combine(App.Dir, "library");
    static readonly string ThumbDir = System.IO.Path.Combine(App.Dir, "thumbs");
    static string Dir = SavedDir(); // cartella dei video: scelta dall'utente (registro) o quella interna

    static string SavedDir()
    {
        if (App.TestHome != null) return DefaultDir; // copia di prova: mai la cartella dell'utente
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\VideoWallpaper"))
        { var d = k == null ? null : k.GetValue("LibraryDir") as string; return d != null && Directory.Exists(d) ? d : DefaultDir; }
    }
    static readonly string[] Exts = { ".mp4", ".m4v", ".mov", ".wmv", ".avi" };

    static readonly ObservableCollection<Clip> clips = new ObservableCollection<Clip>();
    static readonly Queue<Clip> pending = new Queue<Clip>();
    static bool busy;

    static Window win;
    static ListBox list;
    static Image previewImg;
    static MediaElement previewMedia;
    static Button playBtn, applyBtn, stopBtn, importBtn, maxBtn, optBtn, delBtn;
    static TextBlock nameText, statusText, countText, selText, dirText, monSelText, optMsg;
    static ListBox optList;
    static FrameworkElement importModal, hdr;
    static Canvas monPrev;
    static Mon[] screens = new Mon[0];

    // Monitor come li mostra l'app. Reali: ordinati per DeviceName (\\.\DISPLAYn, come li numera Windows), non per posizione.
    class Mon
    {
        public string Dev; public System.Drawing.Rectangle Bounds; public bool Primary; public int Num;
        public string Orient { get { return Bounds.Height > Bounds.Width ? "Verticale" : "Orizzontale"; } }
        public string Label { get { return "Schermo " + Num + " \u00B7 " + Bounds.Width + "\u00D7" + Bounds.Height + " \u00B7 " + Orient; } }
    }

    static Mon[] MonList()
    {
        var fake = App.TestHome == null ? null : Environment.GetEnvironmentVariable("VW_FAKE_SCREENS"); // solo copia di prova: es. "1920x1080,1080x1920", geometrie finte per l'interfaccia
        if (!string.IsNullOrEmpty(fake))
        {
            int x = 0, i = 0;
            return fake.Split(',').Select(t =>
            {
                var wh = t.Split('x'); int w = int.Parse(wh[0]), h = int.Parse(wh[1]); i++;
                var m = new Mon { Dev = "\\\\.\\DISPLAY" + i, Bounds = new System.Drawing.Rectangle(x, 0, w, h), Primary = i == 1, Num = i };
                x += w;
                return m;
            }).ToArray();
        }
        var l = WF.Screen.AllScreens.Select(sc =>
        {
            var d = System.Text.RegularExpressions.Regex.Match(sc.DeviceName ?? "", @"(\d+)\s*$");
            return new Mon { Dev = sc.DeviceName, Bounds = sc.Bounds, Primary = sc.Primary, Num = d.Success ? int.Parse(d.Groups[1].Value) : 0 };
        }).OrderBy(m => m.Num).ThenBy(m => m.Bounds.Left).ToArray();
        if (l.Any(m => m.Num <= 0) || l.Select(m => m.Num).Distinct().Count() != l.Length) for (int i = 0; i < l.Length; i++) l[i].Num = i + 1; // nome non numerato: ordine della lista
        return l;
    }

    // Bozza della scheda Monitor: le scelte restano qui finche' non si preme Applica.
    static string draftMode = "span";
    static string draftFit = "fill";
    static readonly Dictionary<string, string> draftPer = new Dictionary<string, string>();
    static bool touched; // false = la bozza segue lo stato reale
    static Button monApply, monCancel;
    static TextBlock monPending;
    static FrameworkElement libView, monView, setView;
    static FrameworkElement emptyText;
    static System.Windows.Shapes.Ellipse statusDot;
    static bool previewPlaying;

    // selettore modalita' multi-monitor (visibile solo con >1 schermo)
    static FrameworkElement monRow, modeBox;
    static RadioButton segSpan, segDup, segPer;
    static readonly string[] FitIds = { "fill", "fit", "stretch" };
    static RadioButton[] segFits;
    static ListBox monClips;
    static TextBlock fitHint, monHint;
    static Button monAll;
    static string focusDev; // monitor da rifocalizzare dopo il ridisegno dell'anteprima
    static bool syncing; // Refresh imposta i RadioButton: Checked non deve richiamare SetMode

    const string ImportLabel = "+  Importa video";
    static readonly Duration Fast = new Duration(TimeSpan.FromMilliseconds(220));
    static readonly Duration TabFade = new Duration(TimeSpan.FromMilliseconds(160));
        static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };

    // Icona dell'app: risorsa incorporata app.ico (la stessa del file exe). Il costruttore sceglie la misura piu' vicina a sz.
    public static System.Drawing.Icon AppIcon(System.Drawing.Size sz)
    {
        using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            return new System.Drawing.Icon(s, sz);
    }

    static ImageSource WindowIcon()
    {
        using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
        {
            var f = new IconBitmapDecoder(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.OrderBy(x => Math.Abs(x.PixelWidth - 48)).First();
            f.Freeze();
            return f;
        }
    }

    // Entrata delle card: dissolvenza + salita di 8px, ease-out 220ms, scaglionata (max 8 card). Spenta se Windows ha le animazioni disattivate.
    static void CardIn(object sender, RoutedEventArgs e)
    {
        var c = sender as ListBoxItem;
        if (c == null || list == null || ItemsControl.ItemsControlFromItemContainer(c) != list || !SystemParameters.ClientAreaAnimation) return;
        var tt = new TranslateTransform(0, 8);
        c.RenderTransform = tt;
        c.Opacity = 0;
        var delay = TimeSpan.FromMilliseconds(35 * Math.Min(8, Math.Max(0, list.ItemContainerGenerator.IndexFromContainer(c))));
        c.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Fast) { BeginTime = delay, EasingFunction = EaseOut });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, Fast) { BeginTime = delay, EasingFunction = EaseOut });
    }

    static void WheelSideways(ListBox lb) // la fila scorre in orizzontale: la rotella la sposta
    {
        lb.PreviewMouseWheel += (s, e) =>
        {
            var sv = ((Decorator)VisualTreeHelper.GetChild(lb, 0)).Child as ScrollViewer;
            if (sv == null) return;
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
    }

    static Clip Sel { get { return list.SelectedItem as Clip; } }
    static T Get<T>(string n) where T : class { return (T)win.FindName(n); }

    public static void Show()
    {
        if (win != null)
        {
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
            return;
        }
        EventManager.RegisterClassHandler(typeof(ListBoxItem), FrameworkElement.LoadedEvent, new RoutedEventHandler(CardIn));
        win = (Window)XamlReader.Parse(Xaml);
        win.Icon = WindowIcon();
        list = Get<ListBox>("list"); previewImg = Get<Image>("previewImg"); previewMedia = Get<MediaElement>("previewMedia");
        playBtn = Get<Button>("playBtn"); applyBtn = Get<Button>("applyBtn"); stopBtn = Get<Button>("stopBtn");
        importBtn = Get<Button>("importBtn"); optBtn = Get<Button>("optBtn"); delBtn = Get<Button>("delBtn"); maxBtn = Get<Button>("maxBtn");
        nameText = Get<TextBlock>("nameText"); statusText = Get<TextBlock>("statusText"); emptyText = Get<FrameworkElement>("emptyText"); countText = Get<TextBlock>("countText");
        statusDot = Get<System.Windows.Shapes.Ellipse>("statusDot");
        optList = Get<ListBox>("optList"); optMsg = Get<TextBlock>("optMsg"); importModal = Get<FrameworkElement>("importModal"); hdr = Get<FrameworkElement>("hdr"); monPrev = Get<Canvas>("monPrev");
        selText = Get<TextBlock>("selText"); dirText = Get<TextBlock>("dirText"); monSelText = Get<TextBlock>("monSelText");
        libView = Get<FrameworkElement>("libView"); monView = Get<FrameworkElement>("monView"); setView = Get<FrameworkElement>("setView");

        list.ItemsSource = clips;
        optList.ItemsSource = clips;
        BuildMonitors();
        Get<Button>("minBtn").Click += (s, e) => win.WindowState = WindowState.Minimized;
        maxBtn.Click += (s, e) => win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        Get<Button>("closeBtn").Click += (s, e) => win.Close();
        importBtn.Click += (s, e) => OpenImportModal();
        Get<Button>("pickFiles").Click += (s, e) => { CloseImportModal(); ImportFiles(); };
        Get<Button>("pickFolder").Click += (s, e) => { CloseImportModal(); ImportFolder(); };
        Get<Button>("modalCancel").Click += (s, e) => CloseImportModal();
        InitSite();
        win.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape && importModal.Visibility == Visibility.Visible) { CloseImportModal(); e.Handled = true; } };
        Get<Button>("folderBtn").Click += (s, e) => ChooseFolder();
        foreach (var t in new[] { Tuple.Create("navLib", libView), Tuple.Create("navMon", monView), Tuple.Create("navSet", setView) })
        {
            var v = t.Item2;
            Get<RadioButton>(t.Item1).Checked += (s, e) => ShowTab(v);
        }
        Get<Button>("monSelBtn").Click += (s, e) => Get<RadioButton>("navMon").IsChecked = true;
        WheelSideways(list);
        win.Activated += (s, e) => { if (Directory.Exists(Dir) && Listing() != listing) Load(); }; // video aggiunti o tolti a mano nella cartella
        optBtn.Click += (s, e) => Optimize();
        delBtn.Click += (s, e) => Remove(Sel);
        list.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Delete) Remove(Sel); };
        list.AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) => // la "x" di ogni card (DataTemplate: niente handler da XAML)
        {
            var b = e.OriginalSource as Button;
            if (b == null || !(b.Tag is string) || (string)b.Tag != "del") return;
            e.Handled = true;
            Remove(b.DataContext as Clip);
        }));
        optList.SelectionChanged += (s, e) => Refresh();
        playBtn.Click += (s, e) => { if (previewPlaying) StopPreview(); else StartPreview(); };
        applyBtn.Click += (s, e) => { if (Sel != null) { App.SetVideo(Sel.Path); App.Tick(null, null); Refresh(); } };
        stopBtn.Click += (s, e) => { App.StopWallpaper(); Refresh(); };
        list.SelectionChanged += (s, e) =>
        {
            if (monClips != null && list.SelectedItem != null) { monClips.SelectedItem = list.SelectedItem; monClips.ScrollIntoView(list.SelectedItem); } // stessa selezione nella fila della scheda Monitor
            StopPreview(); UpdatePreview(); Refresh(); DrawMonPreview();
        };
        previewMedia.MediaEnded += (s, e) => { previewMedia.Position = TimeSpan.Zero; previewMedia.Play(); };
        previewMedia.MediaFailed += (s, e) => StopPreview();
        win.StateChanged += (s, e) =>
        {
            bool max = win.WindowState == WindowState.Maximized;
            maxBtn.Content = max ? "" : "";
            AutomationName(maxBtn, max ? "Ripristina" : "Ingrandisci");
        };

        win.SourceInitialized += (s, e) => // WindowStyle=None massimizza sopra la taskbar: si limita all'area di lavoro del monitor
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(win).Handle).AddHook(WorkAreaHook);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; // stato reale del motore (pausa, errore video)
        timer.Tick += (s, e) => Refresh();
        timer.Start();
        win.Closed += (s, e) => { timer.Stop(); StopPreview(); win = null; };

        Load();
        win.Show();
    }

    static void BuildMonitors()
    {
        var scr = screens = MonList();
        monRow = Get<FrameworkElement>("monRow"); modeBox = Get<FrameworkElement>("modeBox");
        if (scr.Length < 2) { Get<FrameworkElement>("monChev").Visibility = Visibility.Collapsed; return; } // un solo monitor: resta la riga statica
        monRow.Visibility = Visibility.Collapsed;
        modeBox.Visibility = Visibility.Visible;

        segSpan = Get<RadioButton>("segSpan"); segDup = Get<RadioButton>("segDup"); segPer = Get<RadioButton>("segPer");
        foreach (var kv in new[] { Tuple.Create(segSpan, "span"), Tuple.Create(segDup, "dup"), Tuple.Create(segPer, "per") })
        {
            string m = kv.Item2;
            kv.Item1.Checked += (s, e) => { if (!syncing) DraftMode(m); };
        }
        segFits = new[] { Get<RadioButton>("fitFill"), Get<RadioButton>("fitFit"), Get<RadioButton>("fitStretch") };
        for (int i = 0; i < segFits.Length; i++)
        {
            string f = FitIds[i];
            segFits[i].Checked += (s, e) => { if (!syncing) { touched = true; draftFit = f; Refresh(); DrawMonPreview(); } };
        }
        fitHint = Get<TextBlock>("fitHint"); monHint = Get<TextBlock>("monHint");
        monApply = Get<Button>("monApply"); monCancel = Get<Button>("monCancel"); monPending = Get<TextBlock>("monPending");
        monApply.Click += (s, e) =>
        {
            bool per = draftMode == "per";
            App.SetLayout(draftMode, per || Sel == null ? null : Sel.Path, per ? draftPer : null, draftFit);
            touched = false; Refresh(); DrawMonPreview();
        };
        monCancel.Click += (s, e) => { touched = false; Refresh(); DrawMonPreview(); };
        Get<Button>("monIdent").Click += (s, e) => Identify();

        // fila di miniature: stessa selezione della Libreria; si assegna cliccando un monitor o trascinando la miniatura
        monClips = Get<ListBox>("monClips");
        monClips.ItemsSource = clips;
        WheelSideways(monClips);
        monClips.SelectionChanged += (s, e) => { if (monClips.SelectedItem != null) list.SelectedItem = monClips.SelectedItem; };
        Point dragFrom = new Point(); Clip dragClip = null;
        monClips.PreviewMouseLeftButtonDown += (s, e) =>
        {
            dragFrom = e.GetPosition(null);
            var it = e.OriginalSource is DependencyObject ? ItemsControl.ContainerFromElement(monClips, (DependencyObject)e.OriginalSource) as ListBoxItem : null;
            dragClip = it == null ? null : it.DataContext as Clip;
        };
        monClips.PreviewMouseMove += (s, e) =>
        {
            if (dragClip == null || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) { dragClip = null; return; }
            var d = e.GetPosition(null) - dragFrom;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var c = dragClip; dragClip = null;
            DragDrop.DoDragDrop(monClips, new DataObject("vwclip", c.Path), DragDropEffects.Copy);
        };
        monAll = Get<Button>("monAll");
        monAll.Click += (s, e) => { if (Sel != null) { touched = true; foreach (var m in screens) draftPer[m.Dev] = Sel.Path; Refresh(); DrawMonPreview(); } };
    }

    static void Assign(string dev, string path) // path null = nessun video su quel monitor
    {
        touched = true; focusDev = dev;
        if (path == null) draftPer.Remove(dev); else draftPer[dev] = path;
        Refresh(); DrawMonPreview();
    }

    static bool SamePath(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

    static bool Pending()
    {
        if (draftMode != App.Mode || draftFit != App.Fit) return true;
        if (draftMode == "per") return screens.Any(s => { string d; draftPer.TryGetValue(s.Dev, out d); return !SamePath(d, App.MonitorPath(s.Dev)); });
        return Sel != null && !App.IsActive(Sel.Path); // l'anteprima mostra il video selezionato: e' quello che Applica rende effettivo
    }

    static void SyncDraft()
    {
        if (touched && !Pending()) touched = false; // tornata uguale allo stato reale: lo segue di nuovo
        if (!touched)
        {
            draftMode = App.Mode; draftFit = App.Fit; draftPer.Clear();
            foreach (var s in screens) { var p = App.MonitorPath(s.Dev); if (p != null) draftPer[s.Dev] = p; }
        }
        else foreach (var k in draftPer.Where(kv => !clips.Any(c => SamePath(c.Path, kv.Value))).Select(kv => kv.Key).ToList()) draftPer.Remove(k); // video tolto dalla libreria
    }

    static void DraftMode(string m)
    {
        touched = true; draftMode = m;
        if (m == "per" && draftPer.Count == 0) // non lascia i monitor vuoti
        {
            string seed = App.ActivePaths.FirstOrDefault() ?? (Sel == null ? null : Sel.Path);
            if (seed != null) foreach (var s in screens) draftPer[s.Dev] = seed;
        }
        Refresh(); DrawMonPreview();
    }

    // Numero grande su ogni monitor per ~2 secondi: finestra senza bordo, trasparente, topmost, non attivabile e che lascia passare i clic.
    static readonly List<Window> idWins = new List<Window>();
    static DispatcherTimer idTimer;
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

    static void CloseIdentify()
    {
        if (idTimer != null) idTimer.Stop();
        foreach (var w in idWins) w.Close();
        idWins.Clear();
    }

    static void Identify()
    {
        CloseIdentify();
        foreach (var m in screens)
        {
            var mon = m;
            var g = new Grid();
            for (int i = 0; i < 3; i++) { g.ColumnDefinitions.Add(new ColumnDefinition()); g.RowDefinitions.Add(new RowDefinition()); }
            var card = new Border
            {
                Width = 220, Height = 220, CornerRadius = new CornerRadius(36), BorderThickness = new Thickness(3), BorderBrush = (Brush)win.FindResource("Accent"),
                Background = (Brush)new BrushConverter().ConvertFromString("#F20A0D12"),
                Child = new TextBlock { Text = mon.Num.ToString(), FontSize = 130, FontWeight = FontWeights.SemiBold, Foreground = (Brush)win.FindResource("Fg"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var vb = new Viewbox { Child = card, Stretch = Stretch.Uniform }; // un terzo del monitor, a qualsiasi risoluzione e orientamento
            Grid.SetColumn(vb, 1); Grid.SetRow(vb, 1);
            g.Children.Add(vb);
            var w = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Topmost = true, ResizeMode = ResizeMode.NoResize, Focusable = false, Content = g, Width = 100, Height = 100 };
            w.SourceInitialized += (s, e) =>
            {
                var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | (int)(N.WS_EX_TOOLWINDOW | N.WS_EX_NOACTIVATE) | 0x20); // 0x20 = WS_EX_TRANSPARENT: clic passano oltre
                N.SetWindowPos(h, new IntPtr(-1), mon.Bounds.Left, mon.Bounds.Top, mon.Bounds.Width, mon.Bounds.Height, N.SWP_NOACTIVATE); // pixel reali del monitor (HWND_TOPMOST)
            };
            idWins.Add(w);
            w.Show();
        }
        idTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        idTimer.Tick += (s, e) => CloseIdentify();
        idTimer.Start();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct MINMAXINFO { public int rx, ry, maxW, maxH, maxX, maxY, minTW, minTH, maxTW, maxTH; }

    static IntPtr WorkAreaHook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != 0x0024) return IntPtr.Zero; // WM_GETMINMAXINFO
        var scr = WF.Screen.FromHandle(hwnd);
        var wa = scr.WorkingArea;
        var mm = (MINMAXINFO)System.Runtime.InteropServices.Marshal.PtrToStructure(l, typeof(MINMAXINFO));
        mm.maxX = wa.Left - scr.Bounds.Left; mm.maxY = wa.Top - scr.Bounds.Top;
        mm.maxW = wa.Width; mm.maxH = wa.Height;
        System.Runtime.InteropServices.Marshal.StructureToPtr(mm, l, false);
        handled = true;
        return IntPtr.Zero;
    }

    static void AutomationName(DependencyObject o, string n) { System.Windows.Automation.AutomationProperties.SetName(o, n); }

    // ---- dati ---------------------------------------------------------------

    static string HdPath(Clip c) { return ThumbPath(c).Replace(".png", "-2k.jpg"); } // fotogramma grande per lo sfondo dell'anteprima (la miniatura da 640 px sgranava)

    static string ThumbPath(Clip c) // nome + hash del percorso: due cartelle con lo stesso nome file non si scambiano la miniatura
    {
        return System.IO.Path.Combine(ThumbDir, System.IO.Path.GetFileNameWithoutExtension(c.Path) + "-" + (c.Path.ToLowerInvariant().GetHashCode() & 0xFFFFFF).ToString("x6") + ".png");
    }

    static string Listing() { return string.Join("|", Directory.GetFiles(Dir).Where(f => Exts.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()) && !f.Contains(TmpTag)).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)); }

    // Cambio scheda: dissolvenza breve (ease-out 160ms, solo opacita'), spenta se Windows ha le animazioni disattivate.
    static void ShowTab(FrameworkElement v)
    {
        foreach (var x in new[] { libView, monView, setView }) x.Visibility = x == v ? Visibility.Visible : Visibility.Collapsed;
        if (v != libView) StopPreview();
        if (v == monView) DrawMonPreview();
        var veil = Get<UIElement>("tabVeil"); // fuori dalla Libreria il fotogramma si scurisce: i testi restano leggibili
        double to = v == libView ? 0 : 1;
        if (SystemParameters.ClientAreaAnimation) veil.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TabFade) { EasingFunction = EaseOut });
        else { veil.BeginAnimation(UIElement.OpacityProperty, null); veil.Opacity = to; }
        if (SystemParameters.ClientAreaAnimation) v.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TabFade) { EasingFunction = EaseOut });
    }

    static void ChooseFolder()
    {
        using (var d = new WF.FolderBrowserDialog { Description = "Scegli la cartella con i tuoi video: la Libreria li mostra tutti.", SelectedPath = Dir })
        {
            if (d.ShowDialog() != WF.DialogResult.OK) return;
            Dir = d.SelectedPath;
        }
        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\VideoWallpaper")) k.SetValue("LibraryDir", Dir);
        StopPreview();
        Load();
    }

    static void AddClip(string path)
    {
        var c = new Clip { Path = path, Name = Pretty(System.IO.Path.GetFileNameWithoutExtension(path)), Size = Mb(new FileInfo(path).Length) };
        string t = ThumbPath(c);
        if (File.Exists(t)) c.Thumb = LoadImage(t);
        else { pending.Enqueue(c); Pump(); }
        clips.Add(c);
    }

    static string listing = "";

    static void Load()
    {
        Directory.CreateDirectory(Dir);
        Directory.CreateDirectory(ThumbDir);
        string keepOpt = optList.SelectedItem is Clip ? ((Clip)optList.SelectedItem).Path : null;
        if (!optBusy) foreach (var t in Directory.GetFiles(Dir, "*" + TmpTag + "*")) try { File.Delete(t); } catch { } // avanzi di un'ottimizzazione interrotta
        if (!dlBusy) foreach (var t in Directory.GetFiles(Dir, "*" + Remote.PartTag)) try { File.Delete(t); } catch { } // avanzi di un download interrotto
        RenameAll();
        clips.Clear();
        listing = Listing();
        foreach (var f in listing.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)) AddClip(f);
        var keep = new HashSet<string>(clips.SelectMany(c => new[] { ThumbPath(c), HdPath(c) }), StringComparer.OrdinalIgnoreCase);
        foreach (var t in Directory.GetFiles(ThumbDir)) if (!keep.Contains(t)) try { File.Delete(t); } catch { } // miniature di video spariti
        countText.ToolTip = Dir;
        dirText.Text = Dir;
        list.SelectedItem = clips.FirstOrDefault(c => App.IsActive(c.Path)) ?? clips.FirstOrDefault();
        optList.SelectedItem = clips.FirstOrDefault(c => string.Equals(c.Path, keepOpt, StringComparison.OrdinalIgnoreCase)) ?? list.SelectedItem;
        UpdatePreview();
        Refresh();
        DrawMonPreview();
    }

    // ---- nomi: "kgtMwdAyTU-zenitsu-thunder-breathing-live-wallpaper" -> "zenitsu-thunder-breathing" ----

    const string TmpTag = ".vwtmp"; // file temporaneo dell'ottimizzatore: non e' un video della libreria
    static readonly string[] Junk = { "live", "wallpaper", "wallpapers", "animated", "4k", "1080p", "60fps", "hd", "free", "download", "mp4", "engine" };

    static string Pretty(string n) { return n.Replace('-', ' ').Replace('_', ' '); }

    static string Mb(long bytes) { return (bytes / 1048576.0).ToString(bytes >= 10 * 1048576L ? "0" : "0.0") + " MB"; }

    // Prefisso ID casuale: 8-12 caratteri alfanumerici con maiuscole e minuscole e (cifre oppure almeno 4 cambi di maiuscola), cosi' "NightCity" resta una parola.
    static bool LooksLikeId(string t)
    {
        if (t.Length < 8 || t.Length > 12 || !t.All(ch => ch < 128 && char.IsLetterOrDigit(ch))) return false;
        if (!t.Any(char.IsLower) || !t.Any(char.IsUpper)) return false;
        int flips = 0;
        for (int i = 1; i < t.Length; i++) if (char.IsLetter(t[i]) && char.IsLetter(t[i - 1]) && char.IsUpper(t[i]) != char.IsUpper(t[i - 1])) flips++;
        return t.Any(char.IsDigit) || flips >= 4;
    }

    internal static string CleanName(string name)
    {
        var tok = System.Text.RegularExpressions.Regex.Split(name, "[-_ ]+").Where(x => x.Length > 0).ToList();
        int n0 = tok.Count;
        if (tok.Count > 1 && LooksLikeId(tok[0])) tok.RemoveAt(0);
        tok = tok.Where(x => !Junk.Contains(x.ToLowerInvariant())).ToList();
        if (tok.Count == 0 || tok.Count == n0) return name; // tutto scartato, o niente da togliere: si tiene l'originale com'e'
        char sep = new[] { '-', '_', ' ' }.OrderByDescending(ch => name.Count(x => x == ch)).First(); // il separatore piu' usato
        return string.Join(name.IndexOfAny(new[] { '-', '_', ' ' }) < 0 ? "-" : sep.ToString(), tok);
    }

    // Rinomina su disco i video con nome sporco. File in uso o errori: salta in silenzio, riprova al prossimo Load.
    static void RenameAll()
    {
        foreach (var f in Directory.GetFiles(Dir).Where(x => Exts.Contains(System.IO.Path.GetExtension(x).ToLowerInvariant()) && !x.Contains(TmpTag)))
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(f), ext = System.IO.Path.GetExtension(f), clean = CleanName(name);
            if (clean == name) continue;
            string dst = System.IO.Path.Combine(Dir, clean + ext);
            for (int i = 2; File.Exists(dst); i++) dst = System.IO.Path.Combine(Dir, clean + " (" + i + ")" + ext);
            try { File.Move(f, dst); } catch { continue; }
            App.Renamed(f, dst);
        }
    }

    // Modal di scelta: sta sopra la scheda (non una finestra), il resto e' disabilitato finche' e' aperto.
    static void OpenImportModal()
    {
        if (importBtn.IsEnabled == false) return;
        foreach (var x in new[] { libView, monView, setView, hdr }) x.IsEnabled = false;
        importModal.Visibility = Visibility.Visible;
        ModalIn(importModal, "modalCard");
        Get<Button>("pickFiles").Focus();
    }

    // Entrata del modal: dissolvenza + scala 0.96 -> 1, ease-out 160ms (spenta se Windows ha le animazioni disattivate).
    static void ModalIn(FrameworkElement modal, string cardName)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var card = (UIElement)modal.FindName(cardName);
        card.RenderTransform = new ScaleTransform(0.96, 0.96);
        card.RenderTransformOrigin = new Point(0.5, 0.5);
        var d = new Duration(TimeSpan.FromMilliseconds(160));
        modal.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = EaseOut });
        card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = EaseOut });
        card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = EaseOut });
    }

    static void CloseImportModal()
    {
        importModal.Visibility = Visibility.Collapsed;
        foreach (var x in new[] { libView, monView, setView, hdr }) x.IsEnabled = true;
        importBtn.Focus();
    }

    static void ImportFiles()
    {
        string[] files;
        using (var d = new WF.OpenFileDialog { Title = "Importa video nella cartella dei video", Multiselect = true, Filter = "Video|" + string.Join(";", Exts.Select(x => "*" + x)) + "|Tutti i file|*.*" })
        {
            if (d.ShowDialog() != WF.DialogResult.OK) return;
            files = d.FileNames;
        }
        CopyAll(files);
    }

    static void ImportFolder() // solo il primo livello della cartella scelta
    {
        string[] files;
        using (var d = new WF.FolderBrowserDialog { Description = "Scegli la cartella: importo tutti i video che contiene (non le sottocartelle)." })
        {
            if (d.ShowDialog() != WF.DialogResult.OK) return;
            files = Directory.GetFiles(d.SelectedPath).Where(f => Exts.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        if (files.Length == 0) { MessageBox.Show(win, "In questa cartella non ci sono video supportati (" + string.Join(", ", Exts) + ").", "Video Wallpaper", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        CopyAll(files);
    }

    static void CopyAll(string[] files)
    {
        int n = files.Length;
        importBtn.IsEnabled = false;
        importBtn.Content = "Importazione 0/" + n + "...";
        Directory.CreateDirectory(Dir);
        var ui = win.Dispatcher;
        Task.Factory.StartNew(() => // copia fuori dal thread UI: i video pesano centinaia di MB
        {
            var added = new List<string>(); var errs = new List<string>();
            for (int i = 0; i < n; i++)
            {
                try { added.Add(CopyIn(files[i])); } catch (Exception ex) { errs.Add(System.IO.Path.GetFileName(files[i]) + ": " + ex.Message); }
                int k = i + 1;
                ui.BeginInvoke(new Action(() => { if (win != null) importBtn.Content = "Importazione " + k + "/" + n + "..."; }));
            }
            return Tuple.Create(added, errs);
        }).ContinueWith(t =>
        {
            if (win == null) return;
            importBtn.IsEnabled = true;
            importBtn.Content = ImportLabel;
            foreach (var p in t.Result.Item1) if (!clips.Any(c => string.Equals(c.Path, p, StringComparison.OrdinalIgnoreCase))) AddClip(p);
            listing = Listing();
            if (t.Result.Item1.Count > 0) { var last = clips.First(c => string.Equals(c.Path, t.Result.Item1.Last(), StringComparison.OrdinalIgnoreCase)); list.SelectedItem = last; list.ScrollIntoView(last); }
            var errs = t.Result.Item2;
            if (errs.Count > 0)
                MessageBox.Show(win, "Importati " + t.Result.Item1.Count + " video su " + n + ". Non riusciti:\n" + string.Join("\n", errs.Take(5)) + (errs.Count > 5 ? "\n... e altri " + (errs.Count - 5) : ""),
                    "Video Wallpaper", MessageBoxButton.OK, MessageBoxImage.Warning);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    static string CopyIn(string src) // copia nella libreria con il nome ripulito
    {
        string dir = System.IO.Path.GetFullPath(Dir).TrimEnd('\\');
        if (string.Equals(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(src)), dir, StringComparison.OrdinalIgnoreCase)) return src; // e' gia' nella libreria
        string name = CleanName(System.IO.Path.GetFileNameWithoutExtension(src)), ext = System.IO.Path.GetExtension(src);
        string dst = System.IO.Path.Combine(Dir, name + ext);
        for (int i = 2; File.Exists(dst); i++) dst = System.IO.Path.Combine(Dir, name + " (" + i + ")" + ext);
        File.Copy(src, dst);
        return dst;
    }

    // ---- ottimizzatore: ffmpeg da %APPDATA%\VideoWallpaper\bin o dal PATH (nessun download) -----

    static string FindFfmpeg()
    {
        string own = System.IO.Path.Combine(App.Dir, "bin", "ffmpeg.exe");
        if (File.Exists(own)) return own;
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try { string f = System.IO.Path.Combine(d.Trim(), "ffmpeg.exe"); if (File.Exists(f)) return f; } catch { }
        }
        return null;
    }

    const string FfBase = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/";
    const string FfZip = "ffmpeg-master-latest-win64-gpl-shared.zip";

    // Primo uso: scarica ffmpeg (~90 MB, build GPL di BtbN), verifica lo SHA-256 e estrae ffmpeg.exe + DLL in bin\.
    static void DownloadFfmpeg()
    {
        if (MessageBox.Show(win, "Per ottimizzare i video serve ffmpeg, un programma gratuito.\n\nScarico ora circa 90 MB da github.com/BtbN/FFmpeg-Builds? Lo faccio una volta sola.",
            "Video Wallpaper", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SetOptBusy(true, "Scarico ffmpeg 0%");
        string tmp = System.IO.Path.Combine(App.Dir, "ffmpeg.zip");
        System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; // TLS 1.2 (non di default su .NET 4.0)
        var wc = new System.Net.WebClient();
        wc.DownloadProgressChanged += (s, e) => optBtn.Content = "Scarico ffmpeg " + e.ProgressPercentage + "%";
        wc.DownloadFileCompleted += (s, e) =>
        {
            wc.Dispose();
            if (win == null) return;
            optBtn.Content = "Installo ffmpeg...";
            if (e.Error != null) { FfmpegDone(tmp, "Download non riuscito: " + e.Error.Message); return; }
            Task.Factory.StartNew(() =>
            {
                string want = null;
                using (var w2 = new System.Net.WebClient())
                    foreach (var line in w2.DownloadString(FfBase + "checksums.sha256").Split('\n'))
                        if (line.Contains(FfZip)) want = line.Split(' ')[0].Trim().ToLowerInvariant();
                string got;
                using (var f = File.OpenRead(tmp)) got = BitConverter.ToString(System.Security.Cryptography.SHA256.Create().ComputeHash(f)).Replace("-", "").ToLowerInvariant();
                if (want == null || want != got) throw new InvalidOperationException("file scaricato non valido (controllo SHA-256 fallito)");
                string bin = System.IO.Path.Combine(App.Dir, "bin");
                Directory.CreateDirectory(bin);
                using (var z = System.IO.Compression.ZipFile.OpenRead(tmp))
                    foreach (var en in z.Entries)
                    {
                        string n = System.IO.Path.GetFileName(en.FullName);
                        if (en.FullName.Contains("/bin/") && (n == "ffmpeg.exe" || n.EndsWith(".dll"))) System.IO.Compression.ZipFileExtensions.ExtractToFile(en, System.IO.Path.Combine(bin, n), true);
                    }
            }).ContinueWith(t => FfmpegDone(tmp, t.IsFaulted ? t.Exception.GetBaseException().Message : null), TaskScheduler.FromCurrentSynchronizationContext());
        };
        wc.DownloadFileAsync(new Uri(FfBase + FfZip), tmp);
    }

    static void FfmpegDone(string tmp, string err)
    {
        try { File.Delete(tmp); } catch { }
        if (win == null) return;
        SetOptBusy(false, "Ottimizza video");
        if (err != null) MessageBox.Show(win, "Installazione di ffmpeg non riuscita.\n" + err + "\n\nRiprova più tardi, oppure metti ffmpeg.exe in:\n" + System.IO.Path.Combine(App.Dir, "bin"), "Video Wallpaper", MessageBoxButton.OK, MessageBoxImage.Warning);
        else Optimize();
    }

    static bool optBusy; // download di ffmpeg o conversione in corso: il timer di Refresh non deve riabilitare il bottone

    static void SetOptBusy(bool busy, string label)
    {
        optBusy = busy; optList.IsEnabled = !busy;
        optBtn.Content = label; optBtn.IsEnabled = !busy && optList.SelectedItem != null;
    }

    static void Optimize()
    {
        var c = optList.SelectedItem as Clip; if (c == null) return;
        string ff = FindFfmpeg();
        if (ff == null) { DownloadFfmpeg(); return; }
        if (MessageBox.Show(win, "Il video originale verr\u00e0 sostituito dalla versione leggera. Continuare?\n\n" + c.Name + " (" + c.Size + ")",
            "Video Wallpaper", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        string src = c.Path, tmp = System.IO.Path.Combine(Dir, System.IO.Path.GetFileNameWithoutExtension(src) + TmpTag + ".mp4");
        optMsg.Text = "";
        SetOptBusy(true, "Ottimizzo...");
        Task.Factory.StartNew(() =>
        {
            var psi = new System.Diagnostics.ProcessStartInfo(ff, "-y -v error -i \"" + src + "\" -vf \"scale='min(1920,iw)':-2,fps=30\" -an -c:v libx264 -preset medium -crf 23 -pix_fmt yuv420p -movflags +faststart \"" + tmp + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode == 0 ? null : err.Trim();
            }
        }).ContinueWith(t =>
        {
            if (win == null) return;
            SetOptBusy(false, "Ottimizza video");
            string err = t.IsFaulted ? t.Exception.GetBaseException().Message : t.Result;
            if (err == null && (!File.Exists(tmp) || new FileInfo(tmp).Length == 0)) err = "ffmpeg non ha prodotto nessun file.";
            if (err != null) { try { File.Delete(tmp); } catch { } MessageBox.Show(win, "Ottimizzazione non riuscita. L'originale \u00e8 intatto.\n" + err, "Video Wallpaper", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            ReplaceWith(src, tmp);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // L'originale viene sostituito solo con una versione leggera gia' completa e non vuota. Se e' lo sfondo in uso lo si stacca e lo si ripunta.
    static void ReplaceWith(string orig, string tmp)
    {
        long before = new FileInfo(orig).Length, after = new FileInfo(tmp).Length;
        bool act = App.IsActive(orig), wasSingle = App.Mode != "per";
        var devs = screens.Length > 0 ? screens.Select(x => x.Dev).ToList() : WF.Screen.AllScreens.Select(x => x.DeviceName).ToList();
        devs = devs.Where(d => string.Equals(App.MonitorPath(d), orig, StringComparison.OrdinalIgnoreCase)).ToList();
        Action<string> repoint = path =>
        {
            if (!act) return;
            if (wasSingle) App.SetVideo(path); else foreach (var d in devs) App.SetMonitor(d, path);
        };
        StopPreview();
        if (act) App.Forget(orig); // rilascia il file
        bool same = string.Equals(System.IO.Path.GetExtension(orig), ".mp4", StringComparison.OrdinalIgnoreCase);
        string fin = orig;
        if (!same) { fin = System.IO.Path.Combine(Dir, System.IO.Path.GetFileNameWithoutExtension(orig) + ".mp4"); for (int i = 2; File.Exists(fin); i++) fin = System.IO.Path.Combine(Dir, System.IO.Path.GetFileNameWithoutExtension(orig) + " (" + i + ").mp4"); }
        string err = null;
        for (int i = 0; i < 5; i++) // il decoder rilascia il file con un attimo di ritardo
        {
            try { if (same) File.Replace(tmp, orig, null); else File.Move(tmp, fin); err = null; break; }
            catch (Exception ex) { err = ex.Message; System.Threading.Thread.Sleep(150); }
        }
        if (err != null)
        {
            try { File.Delete(tmp); } catch { }
            repoint(orig);
            MessageBox.Show(win, "Non riesco a sostituire il video: \u00e8 rimasto l'originale.\n" + err, "Video Wallpaper", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string note = null;
        if (!same) // altra estensione: la versione leggera esiste, ora si toglie l'originale
        {
            string e2 = null;
            for (int i = 0; i < 5; i++) { try { File.Delete(orig); e2 = null; break; } catch (Exception ex) { e2 = ex.Message; System.Threading.Thread.Sleep(150); } }
            if (e2 != null) { note = "\nL'originale non si pu\u00f2 eliminare (" + e2 + "): ora ci sono entrambi."; }
        }
        foreach (var o in clips.Where(x => string.Equals(x.Path, orig, StringComparison.OrdinalIgnoreCase)).ToList()) try { File.Delete(ThumbPath(o)); } catch { } // la miniatura vecchia
        repoint(fin);
        Load();
        var nc = clips.FirstOrDefault(x => string.Equals(x.Path, fin, StringComparison.OrdinalIgnoreCase));
        if (nc != null) { list.SelectedItem = nc; optList.SelectedItem = nc; }
        optMsg.Text = "Fatto: da " + Mb(before) + " a " + Mb(after) + (note ?? "");
    }

    static void Remove(Clip c)
    {
        if (c == null) return;
        bool active = App.IsActive(c.Path);
        string msg = "Rimuovere \"" + c.Name + "\" dalla libreria?\nIl file verr\u00e0 eliminato dal computer." + (active ? "\n\u00c8 lo sfondo in uso: verr\u00e0 fermato." : "");
        if (MessageBox.Show(win, msg, "Video Wallpaper", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        StopPreview(); // rilascia il file
        if (active) App.Forget(c.Path);
        string err = null;
        for (int i = 0; i < 5; i++) // il decoder rilascia il file con un attimo di ritardo
        {
            try { File.Delete(c.Path); err = null; break; } catch (Exception ex) { err = ex.Message; System.Threading.Thread.Sleep(150); }
        }
        if (err != null) { MessageBox.Show(win, "Non riesco a eliminare il file.\n" + err, "Video Wallpaper", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        try { File.Delete(ThumbPath(c)); } catch { }
        int idx = clips.IndexOf(c); bool wasSel = c == Sel; bool wasOpt = c == optList.SelectedItem;
        clips.Remove(c);
        if (wasSel) list.SelectedItem = clips.Count == 0 ? null : clips[Math.Min(idx, clips.Count - 1)];
        if (wasOpt) optList.SelectedItem = list.SelectedItem;
        listing = Listing();
        UpdatePreview(); Refresh(); DrawMonPreview();
    }

    // ---- anteprima, stato -----------------------------------------------------

    static void UpdatePreview()
    {
        var c = Sel;
        nameText.Text = c != null ? c.Name : "Nessun video";
        selText.Text = c != null ? "Video selezionato: " + c.Name : "Nessun video selezionato";
        previewImg.Source = c != null ? c.Thumb : null;
        if (c != null) ShowHd(c);
        if (SystemParameters.ClientAreaAnimation) // cambio selezione: dissolvenza breve invece dello scatto
            previewImg.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.1, 1, new Duration(TimeSpan.FromMilliseconds(180))) { EasingFunction = EaseOut });
        playBtn.Visibility = c != null ? Visibility.Visible : Visibility.Collapsed;
        emptyText.Visibility = clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static readonly HashSet<string> hdBusy = new HashSet<string>();

    static void ShowHd(Clip c) // sostituisce la miniatura con il fotogramma in alta risoluzione, generandolo la prima volta
    {
        string hd = HdPath(c);
        if (File.Exists(hd)) { previewImg.Source = LoadImage(hd); return; }
        if (!hdBusy.Add(hd)) return;
        MakeThumb(c.Path, hd, 2560, ok =>
        {
            hdBusy.Remove(hd);
            if (ok && win != null && c == Sel) previewImg.Source = LoadImage(hd);
        });
    }

    static void StartPreview()
    {
        if (Sel == null) return;
        previewMedia.Source = new Uri(Sel.Path);
        previewMedia.Visibility = Visibility.Visible;
        previewMedia.Play();
        previewPlaying = true;
        playBtn.Content = "";
        AutomationName(playBtn, "Metti in pausa l'anteprima");
    }

    static void StopPreview()
    {
        if (previewMedia == null) return;
        previewMedia.Stop();
        previewMedia.Source = null;
        previewMedia.Visibility = Visibility.Collapsed;
        previewPlaying = false;
        playBtn.Content = "";
        AutomationName(playBtn, "Riproduci anteprima");
    }

    static void Refresh()
    {
        var act = App.ActivePaths.ToList();
        string st = App.State ?? "";
        bool on = act.Count > 0;
        foreach (var c in clips) c.Active = App.IsActive(c.Path);
        countText.Text = clips.Count + " video";
        applyBtn.IsEnabled = delBtn.IsEnabled = Sel != null;
        optBtn.IsEnabled = optList.SelectedItem != null && !optBusy;
        stopBtn.IsEnabled = on;
        if (modeBox.Visibility == Visibility.Visible)
        {
            SyncDraft();
            string real = App.Mode;
            syncing = true;
            segSpan.IsChecked = draftMode == "span"; segDup.IsChecked = draftMode == "dup"; segPer.IsChecked = draftMode == "per";
            for (int i = 0; i < segFits.Length; i++) segFits[i].IsChecked = draftFit == FitIds[i];
            syncing = false;
            monSelText.Text = real == "span" ? "Tutti i monitor" : real == "dup" ? "Duplicato su tutti" : "Un video per schermo";
            bool per = draftMode == "per";
            monAll.Visibility = per ? Visibility.Visible : Visibility.Collapsed;
            monAll.IsEnabled = Sel != null;
            monHint.Text = per ? "Scegli un video qui sotto, poi clicca un monitor (o trascinaglielo sopra). Da tastiera: Invio o Spazio sul monitor."
                : "Anteprima con il video selezionato. Le modifiche valgono solo dopo Applica.";
            fitHint.Text = draftFit == "fit" ? "Mostra tutto il video, con bande nere dove non arriva."
                : draftFit == "stretch" ? "Riempie lo schermo senza tagliare, ma deforma l\u2019immagine."
                : draftMode == "span" ? "Con due monitor affiancati un video 16:9 viene tagliato molto: prova Adatta oppure la modalit\u00E0 Duplicato."
                : "Riempie lo schermo e taglia i bordi che non entrano.";
            applyBtn.Visibility = real == "per" ? Visibility.Collapsed : Visibility.Visible; // in "Per schermo" si assegna dai singoli schermi
            bool pend = Pending();
            monApply.IsEnabled = monCancel.IsEnabled = pend;
            monPending.Visibility = pend ? Visibility.Visible : Visibility.Collapsed;
        }
        string text, color;
        if (!on) { text = "Sfondo inattivo"; color = "#8A90A4"; }
        else if (st.StartsWith("in riproduzione")) { text = "Sfondo attivo: " + string.Join(", ", act.Select(System.IO.Path.GetFileNameWithoutExtension)); color = "#4ADE80"; }
        else if (st.StartsWith("in pausa")) { text = "Sfondo " + st; color = "#FBBF24"; }
        else { text = "Sfondo in avvio"; color = "#FBBF24"; }
        statusText.Text = text;
        statusDot.Fill = (Brush)new BrushConverter().ConvertFromString(color);
    }

    // ---- anteprima monitor: i monitor reali in scala, col fotogramma che vedrebbero nella modalita' scelta ----

    static void DrawMonPreview()
    {
        if (monPrev == null || screens.Length < 2) return;
        monPrev.Children.Clear();
        var vs = screens.Select(x => x.Bounds).Aggregate(System.Drawing.Rectangle.Union); // desktop virtuale (anche con monitor finti)
        double W = monPrev.Width, H = monPrev.Height, pad = 10;
        double k = Math.Min((W - 2 * pad) / vs.Width, (H - 2 * pad) / vs.Height);
        double ox = (W - vs.Width * k) / 2, oy = (H - vs.Height * k) / 2;
        bool per = draftMode == "per", span = draftMode == "span";
        var stretch = draftFit == "fit" ? Stretch.Uniform : draftFit == "stretch" ? Stretch.Fill : Stretch.UniformToFill; // come App.FitStretch: ritaglio, bande, deformazione
        var conv = new BrushConverter();
        var scrim = (Brush)conv.ConvertFromString("#CC0A0D12");
        var accent = (Brush)win.FindResource("Accent");
        Button focus = null;
        foreach (var sc in screens)
        {
            var mon = sc; var b = mon.Bounds;
            double w = b.Width * k, h = b.Height * k, left = ox + (b.Left - vs.Left) * k, top = oy + (b.Top - vs.Top) * k;
            string path = null;
            if (per) draftPer.TryGetValue(mon.Dev, out path);
            var clip = per ? (path == null ? null : clips.FirstOrDefault(x => SamePath(x.Path, path))) : Sel;

            var content = new Grid { IsHitTestVisible = false };
            var fill = new System.Windows.Shapes.Rectangle { Width = w, Height = h, RadiusX = 6, RadiusY = 6 };
            if (clip != null && clip.Thumb != null)
            {
                var ib = new ImageBrush(clip.Thumb) { Stretch = stretch };
                if (span) { ib.ViewportUnits = BrushMappingMode.Absolute; ib.Viewport = new Rect((vs.Left - b.Left) * k, (vs.Top - b.Top) * k, vs.Width * k, vs.Height * k); } // un'unica immagine sull'intero desktop, ritagliata sui monitor
                fill.Fill = ib;
            }
            content.Children.Add(fill);
            var badge = new StackPanel { Orientation = Orientation.Horizontal };
            badge.Children.Add(new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = scrim, Child = new TextBlock { Text = mon.Num.ToString(), FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
            badge.Children.Add(new TextBlock { Text = mon.Orient, FontSize = 12, Margin = new Thickness(6, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = scrim, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6), Child = badge });
            if (per)
                content.Children.Add(new TextBlock
                {
                    Text = clip == null ? "Nessuno" : clip.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = (Brush)win.FindResource(clip == null ? "Muted" : "Fg"), VerticalAlignment = VerticalAlignment.Bottom, Background = scrim, Padding = new Thickness(8, 5, 8, 6)
                });
            var drop = new Border { CornerRadius = new CornerRadius(6), BorderBrush = accent, BorderThickness = new Thickness(3), Background = (Brush)conv.ConvertFromString("#3338E1FF"), Visibility = Visibility.Collapsed };
            content.Children.Add(drop);

            string name = "Schermo " + mon.Num + ", " + mon.Orient.ToLowerInvariant() + (mon.Primary ? ", principale" : "") + (per ? ", video: " + (clip == null ? "nessuno" : clip.Name) : "");
            var tile = new Button
            {
                Style = (Style)win.FindResource("MonTile"), Width = w, Height = h, Content = content, Focusable = per, Tag = mon.Dev,
                Cursor = per ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow, ToolTip = mon.Label
            };
            AutomationName(tile, name);
            if (per)
            {
                tile.Click += (s, e) => { if (Sel != null) Assign(mon.Dev, Sel.Path); };
                tile.AllowDrop = true;
                DragEventHandler over = (s, e) => { bool ok = e.Data.GetDataPresent("vwclip"); e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None; drop.Visibility = ok ? Visibility.Visible : Visibility.Collapsed; e.Handled = true; };
                tile.DragEnter += over; tile.DragOver += over;
                tile.DragLeave += (s, e) => drop.Visibility = Visibility.Collapsed;
                tile.Drop += (s, e) =>
                {
                    drop.Visibility = Visibility.Collapsed;
                    var p = e.Data.GetData("vwclip") as string;
                    e.Handled = true;
                    if (p != null) win.Dispatcher.BeginInvoke(new Action(() => Assign(mon.Dev, p))); // il ridisegno avviene fuori dall'evento di drop
                };
                if (mon.Dev == focusDev) focus = tile;
            }
            Canvas.SetLeft(tile, left); Canvas.SetTop(tile, top);
            monPrev.Children.Add(tile);
            if (per && clip != null)
            {
                var x = new Button { Style = (Style)win.FindResource("CardX"), Opacity = 1, ToolTip = "Nessun video su questo schermo" };
                AutomationName(x, "Togli il video da Schermo " + mon.Num);
                x.Click += (s, e) => Assign(mon.Dev, null);
                Canvas.SetLeft(x, left + w - 34); Canvas.SetTop(x, top - 2);
                monPrev.Children.Add(x);
            }
        }
        if (focus != null) focus.Focus();
        focusDev = null;
    }

    // ---- miniature: primo frame con MediaPlayer, nessuna dipendenza -------------------

    static BitmapImage LoadImage(string path)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad; // non tiene il file aperto
        b.UriSource = new Uri(path);
        b.EndInit();
        b.Freeze();
        return b;
    }

    static void Pump()
    {
        if (busy || pending.Count == 0) return;
        busy = true;
        var c = pending.Dequeue();
        MakeThumb(c.Path, ThumbPath(c), 640, ok =>
        {
            if (ok) { c.Thumb = LoadImage(ThumbPath(c)); if (c == Sel) previewImg.Source = c.Thumb; DrawMonPreview(); } // la miniatura può arrivare dopo la selezione
            busy = false;
            Pump();
        });
    }

    static void MakeThumb(string video, string png, int maxW, Action<bool> done)
    {
        var p = new MediaPlayer { Volume = 0, ScrubbingEnabled = true };
        var guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        bool fin = false;
        Action<bool> end = ok => { if (fin) return; fin = true; guard.Stop(); p.Close(); done(ok); };
        guard.Tick += (s, e) => end(false);
        guard.Start();
        p.MediaFailed += (s, e) => end(false);
        p.MediaOpened += (s, e) =>
        {
            int w = p.NaturalVideoWidth, h = p.NaturalVideoHeight;
            if (w == 0 || h == 0) { end(false); return; }
            double secs = p.NaturalDuration.HasTimeSpan ? Math.Min(1.0, p.NaturalDuration.TimeSpan.TotalSeconds / 2) : 0;
            p.Position = TimeSpan.FromSeconds(secs);
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; // il frame va decodificato prima del render
            wait.Tick += (a, b) =>
            {
                wait.Stop();
                try
                {
                    int tw = Math.Min(maxW, w), th = Math.Max(1, (int)Math.Round((double)tw * h / w)); // mai oltre la risoluzione del video
                    var dv = new DrawingVisual();
                    using (var dc = dv.RenderOpen()) dc.DrawVideo(p, new Rect(0, 0, tw, th));
                    var rtb = new RenderTargetBitmap(tw, th, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(dv);
                    BitmapEncoder enc = png.EndsWith(".jpg") ? (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 90 } : new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(rtb));
                    using (var fs = File.Create(png)) enc.Save(fs);
                    end(true);
                }
                catch { end(false); }
            };
            wait.Start();
        };
        p.Open(new Uri(video));
        p.Play(); // senza Play il MediaPlayer non decodifica il frame
        p.Pause();
    }

    // ---- XAML -----------------------------------------------------------------

    const string Xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        xmlns:vw='clr-namespace:VW;assembly=VideoWallpaper'
        xmlns:shellns='clr-namespace:System.Windows.Shell;assembly=PresentationFramework'
        Title='Video Wallpaper - Libreria' Width='1180' Height='740' MinWidth='960' MinHeight='660'
        WindowStyle='None' ResizeMode='CanResize' WindowStartupLocation='CenterScreen'
        FontFamily='Segoe UI Variable Text, Segoe UI' FontSize='15' Foreground='#F4F6FA' Background='#07090D'
        UseLayoutRounding='True' SnapsToDevicePixels='True'>
  <shellns:WindowChrome.WindowChrome>
    <shellns:WindowChrome CaptionHeight='72' ResizeBorderThickness='6' GlassFrameThickness='0' CornerRadius='0'/>
  </shellns:WindowChrome.WindowChrome>
  <Window.Resources>
    <SolidColorBrush x:Key='Muted' Color='#B3B9C9'/>
    <SolidColorBrush x:Key='Accent' Color='#38E1FF'/>
    <SolidColorBrush x:Key='Line' Color='#26FFFFFF'/>
    <SolidColorBrush x:Key='Fg' Color='#F4F6FA'/>
    <FontFamily x:Key='Icons'>Segoe MDL2 Assets</FontFamily>
    <FontFamily x:Key='Display'>Segoe UI Variable Display, Segoe UI</FontFamily>
    <BooleanToVisibilityConverter x:Key='B2V'/>
    <vw:HalfConv x:Key='Half'/>

    <!-- Bottoni titlebar. Tag = colore hover. -->
    <Style x:Key='CapBtn' TargetType='Button'>
      <Setter Property='Tag' Value='#33FFFFFF'/>
      <Setter Property='FontFamily' Value='{StaticResource Icons}'/>
      <Setter Property='FontSize' Value='10'/>
      <Setter Property='Foreground' Value='#F4F6FA'/>
      <Setter Property='Width' Value='46'/>
      <Setter Property='Height' Value='40'/>
      <Setter Property='shellns:WindowChrome.IsHitTestVisibleInChrome' Value='True'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Background='Transparent' BorderBrush='Transparent' BorderThickness='2'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}'/>
              </Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'>
                <Setter TargetName='bd' Property='BorderBrush' Value='#FFFFFF'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Bottone a pillola: colori da Background/BorderBrush/Foreground del singolo bottone, icona (glifo MDL2) da Tag. -->
    <Style x:Key='Pill' TargetType='Button'>
      <Setter Property='Foreground' Value='#F4F6FA'/>
      <Setter Property='Background' Value='#66101620'/>
      <Setter Property='BorderBrush' Value='#40FFFFFF'/>
      <Setter Property='BorderThickness' Value='1.5'/>
      <Setter Property='Padding' Value='26,0'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='ring' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}}' BorderThickness='2' BorderBrush='Transparent' RenderTransformOrigin='0.5,0.5'>
              <Border x:Name='bd' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}, ConverterParameter=-2}' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                      BorderThickness='{TemplateBinding BorderThickness}'>
                <Grid>
                  <Border x:Name='hv' Background='White' Opacity='0' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}, ConverterParameter=-2}' IsHitTestVisible='False'/>
                  <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center' Margin='{TemplateBinding Padding}'>
                    <TextBlock x:Name='ic' Text='{TemplateBinding Tag}' FontFamily='{StaticResource Icons}' FontSize='16' VerticalAlignment='Center' Margin='0,0,10,0'/>
                    <ContentPresenter VerticalAlignment='Center'/>
                  </StackPanel>
                </Grid>
              </Border>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='Tag' Value='{x:Null}'><Setter TargetName='ic' Property='Visibility' Value='Collapsed'/></Trigger>
              <Trigger Property='HasContent' Value='False'><Setter TargetName='ic' Property='Margin' Value='0'/></Trigger>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hv' Property='Opacity' Value='0.12'/></Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='ring' Property='RenderTransform'><Setter.Value><ScaleTransform ScaleX='0.98' ScaleY='0.98'/></Setter.Value></Setter>
              </Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
              <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/><Setter Property='Cursor' Value='Arrow'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Scheda della barra di navigazione (RadioButton: frecce = cambio scheda). -->
    <Style x:Key='Nav' TargetType='RadioButton'>
      <Setter Property='Foreground' Value='{StaticResource Muted}'/>
      <Setter Property='FontSize' Value='15'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='shellns:WindowChrome.IsHitTestVisibleInChrome' Value='True'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='RadioButton'>
            <Border x:Name='ring' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}}' BorderThickness='2' BorderBrush='Transparent'>
              <Border x:Name='bd' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}, ConverterParameter=-2}' Height='38' Padding='18,0' Background='Transparent'>
                <Grid>
                  <Border x:Name='hv' Background='White' Opacity='0' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}, ConverterParameter=-2}' IsHitTestVisible='False'/>
                  <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                </Grid>
              </Border>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hv' Property='Opacity' Value='0.08'/></Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#2F363F'/>
                <Setter Property='Foreground' Value='#FFFFFF'/>
              </Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Selettore a segmenti (RadioButton: frecce = cambio scelta). -->
    <Style x:Key='Seg' TargetType='RadioButton'>
      <Setter Property='Foreground' Value='{StaticResource Muted}'/>
      <Setter Property='FontSize' Value='14'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='RadioButton'>
            <Border x:Name='ring' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}}' BorderThickness='2' BorderBrush='Transparent'>
              <Border x:Name='bd' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}, ConverterParameter=-2}' Height='36' BorderThickness='1' BorderBrush='Transparent' Background='Transparent'>
                <Grid>
                  <Border x:Name='hv' Background='White' Opacity='0' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}, ConverterParameter=-2}' IsHitTestVisible='False'/>
                  <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                </Grid>
              </Border>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hv' Property='Opacity' Value='0.08'/></Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#0F3A45'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='#38E1FF'/>
                <Setter Property='Foreground' Value='#F4F6FA'/>
              </Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='PlayBtn' TargetType='Button'>
      <Setter Property='FontFamily' Value='{StaticResource Icons}'/>
      <Setter Property='FontSize' Value='26'/>
      <Setter Property='Foreground' Value='White'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Grid Width='76' Height='76'>
              <Ellipse x:Name='el' Fill='#8C0A0D12' Stroke='#66FFFFFF' StrokeThickness='1.5'/>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='el' Property='Fill' Value='#D90A0D12'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='el' Property='Stroke' Value='#FFFFFF'/><Setter TargetName='el' Property='StrokeThickness' Value='3'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Card della fila: il container disegna solo cornice (selezione ciano, anello di focus); miniatura e nome stanno nel DataTemplate. -->
    <Style x:Key='CardItem' TargetType='ListBoxItem'>
      <Setter Property='Margin' Value='0,0,16,0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ListBoxItem'>
            <Grid Background='Transparent'>
              <ContentPresenter/>
              <Border x:Name='frame' Height='112' VerticalAlignment='Top' CornerRadius='14' BorderThickness='2' BorderBrush='#26FFFFFF' IsHitTestVisible='False'/>
              <Border x:Name='ring' Height='122' VerticalAlignment='Top' Margin='-5,-5,-5,0' CornerRadius='19' BorderThickness='2' BorderBrush='Transparent' IsHitTestVisible='False'/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#66FFFFFF'/></Trigger>
              <Trigger Property='IsSelected' Value='True'>
                <Setter TargetName='frame' Property='BorderBrush' Value='#38E1FF'/>
                <Setter TargetName='frame' Property='Effect'><Setter.Value><DropShadowEffect Color='#38E1FF' BlurRadius='18' ShadowDepth='0' Opacity='0.45'/></Setter.Value></Setter>
              </Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Scrollbar sottile scura: verticale (schede) e orizzontale (fila di card). -->
    <ControlTemplate x:Key='ThumbTpl' TargetType='Thumb'>
      <Border x:Name='t' Background='#40FFFFFF' CornerRadius='4' Margin='1'/>
      <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='t' Property='Background' Value='#66FFFFFF'/></Trigger></ControlTemplate.Triggers>
    </ControlTemplate>
    <Style TargetType='ScrollBar'>
      <Setter Property='Width' Value='10'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ScrollBar'>
            <Track x:Name='PART_Track' IsDirectionReversed='True'>
              <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb Template='{StaticResource ThumbTpl}'/></Track.Thumb>
            </Track>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property='Orientation' Value='Horizontal'>
          <Setter Property='Width' Value='NaN'/>
          <Setter Property='Height' Value='10'/>
          <Setter Property='Template'>
            <Setter.Value>
              <ControlTemplate TargetType='ScrollBar'>
                <Track x:Name='PART_Track' IsDirectionReversed='False'>
                  <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageLeftCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
                  <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageRightCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
                  <Track.Thumb><Thumb Template='{StaticResource ThumbTpl}'/></Track.Thumb>
                </Track>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Trigger>
      </Style.Triggers>
    </Style>

    <!-- Monitor nell'anteprima: riquadro con il fotogramma; l'anello bianco compare col focus da tastiera. -->
    <Style x:Key='MonTile' TargetType='Button'>
      <Setter Property='Background' Value='#0A0D12'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Grid>
              <Border x:Name='bd' CornerRadius='6' Background='{TemplateBinding Background}'><ContentPresenter/></Border>
              <Border x:Name='frame' CornerRadius='6' BorderThickness='1.5' BorderBrush='#40FFFFFF' IsHitTestVisible='False'/>
              <Border x:Name='ring' Margin='-4' CornerRadius='9' BorderThickness='2' BorderBrush='Transparent' IsHitTestVisible='False'/>
            </Grid>
            <ControlTemplate.Triggers>
              <MultiTrigger><MultiTrigger.Conditions><Condition Property='IsMouseOver' Value='True'/><Condition Property='Focusable' Value='True'/></MultiTrigger.Conditions>
                <Setter TargetName='frame' Property='BorderBrush' Value='#38E1FF'/></MultiTrigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Miniatura nella fila della scheda Monitor. -->
    <Style x:Key='ChipItem' TargetType='ListBoxItem'>
      <Setter Property='Margin' Value='0,0,10,0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ListBoxItem'>
            <Grid Background='Transparent'>
              <ContentPresenter/>
              <Border x:Name='frame' Height='58' VerticalAlignment='Top' CornerRadius='9' BorderThickness='2' BorderBrush='#26FFFFFF' IsHitTestVisible='False'/>
              <Border x:Name='ring' Height='66' VerticalAlignment='Top' Margin='-4,-4,-4,0' CornerRadius='12' BorderThickness='2' BorderBrush='Transparent' IsHitTestVisible='False'/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#66FFFFFF'/></Trigger>
              <Trigger Property='IsSelected' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#38E1FF'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <DataTemplate x:Key='ChipTemplate'>
      <Grid Width='104'>
        <Grid.RowDefinitions><RowDefinition Height='58'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
        <Border CornerRadius='9' Background='#E6141824'>
          <Border CornerRadius='9'><Border.Background><ImageBrush ImageSource='{Binding Thumb}' Stretch='UniformToFill'/></Border.Background></Border>
        </Border>
        <TextBlock Grid.Row='1' Text='{Binding Name}' ToolTip='{Binding Name}' Margin='2,6,2,0' FontSize='12' Foreground='#D5D9E4' TextTrimming='CharacterEllipsis'/>
      </Grid>
    </DataTemplate>

    <!-- La x della card: invisibile ma sempre focalizzabile; appare con hover o focus tastiera sulla card. -->
    <Style x:Key='CardX' TargetType='Button'>
      <Setter Property='Opacity' Value='0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Grid Width='36' Height='36' Background='Transparent'>
              <Ellipse x:Name='bg' Width='28' Height='28' Fill='#CC0A0D12' Stroke='#40FFFFFF' StrokeThickness='1'/>
              <TextBlock Text='&#xE711;' FontFamily='{StaticResource Icons}' FontSize='11' Foreground='#F4F6FA' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bg' Property='Fill' Value='#E6C42B1C'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='bg' Property='Stroke' Value='#FFFFFF'/><Setter TargetName='bg' Property='StrokeThickness' Value='2.5'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <DataTrigger Binding='{Binding IsMouseOver, RelativeSource={RelativeSource AncestorType=ListBoxItem}}' Value='True'><Setter Property='Opacity' Value='1'/></DataTrigger>
        <DataTrigger Binding='{Binding IsKeyboardFocusWithin, RelativeSource={RelativeSource AncestorType=ListBoxItem}}' Value='True'><Setter Property='Opacity' Value='1'/></DataTrigger>
      </Style.Triggers>
    </Style>

    <!-- Scelta del modal Importa: riquadro cliccabile con titolo e descrizione. -->
    <Style x:Key='Choice' TargetType='Button'>
      <Setter Property='Foreground' Value='#F4F6FA'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Margin' Value='0,0,0,10'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='ring' CornerRadius='18' BorderThickness='2' BorderBrush='Transparent' RenderTransformOrigin='0.5,0.5'>
              <Border x:Name='bd' CornerRadius='16' Background='#66101620' BorderBrush='#40FFFFFF' BorderThickness='1.5' Padding='18,14'>
                <ContentPresenter/>
              </Border>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='#38E1FF'/></Trigger>
              <Trigger Property='IsPressed' Value='True'><Setter TargetName='ring' Property='RenderTransform'><Setter.Value><ScaleTransform ScaleX='0.98' ScaleY='0.98'/></Setter.Value></Setter></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Riga della lista video da ottimizzare. -->
    <Style x:Key='OptItem' TargetType='ListBoxItem'>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ListBoxItem'>
            <Border x:Name='ring' CornerRadius='12' BorderThickness='2' BorderBrush='Transparent'>
              <Border x:Name='bd' CornerRadius='10' BorderThickness='1' BorderBrush='Transparent' Background='Transparent' Padding='14,8'>
                <ContentPresenter/>
              </Border>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='#14FFFFFF'/></Trigger>
              <Trigger Property='IsSelected' Value='True'><Setter TargetName='bd' Property='Background' Value='#0F3A45'/><Setter TargetName='bd' Property='BorderBrush' Value='#38E1FF'/></Trigger>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <DataTemplate x:Key='OptTemplate'>
      <Grid>
        <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
        <TextBlock Text='{Binding Name}' FontSize='15' TextTrimming='CharacterEllipsis'/>
        <TextBlock Grid.Column='1' Text='{Binding Size}' Margin='16,0,0,0' FontSize='14' Foreground='{StaticResource Muted}'/>
      </Grid>
    </DataTemplate>

    <DataTemplate x:Key='CardTemplate'>
      <Grid Width='184'>
        <Grid.RowDefinitions><RowDefinition Height='112'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
        <Border CornerRadius='14' Background='#E6141824'>
          <Grid>
            <TextBlock Text='&#xE714;' FontFamily='{StaticResource Icons}' FontSize='30' Foreground='#4A5170' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            <Border CornerRadius='14'>
              <Border.Background><ImageBrush ImageSource='{Binding Thumb}' Stretch='UniformToFill'/></Border.Background>
            </Border>
            <Border Visibility='{Binding Active, Converter={StaticResource B2V}}' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='10,10,0,0'
                    Width='24' Height='24' CornerRadius='12' Background='#38E1FF'>
              <TextBlock Text='&#xE73E;' FontFamily='{StaticResource Icons}' FontSize='12' Foreground='#04222A' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <Button Tag='del' Style='{StaticResource CardX}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,4,4,0' ToolTip='Rimuovi dalla libreria'
                    AutomationProperties.Name='{Binding Name, StringFormat={}Rimuovi {0}}'/>
          </Grid>
        </Border>
        <TextBlock Grid.Row='1' Text='{Binding Name}' ToolTip='{Binding Name}' Margin='2,10,2,0' FontSize='14' TextTrimming='CharacterEllipsis'>
          <TextBlock.Style>
            <Style TargetType='TextBlock'>
              <Setter Property='Foreground' Value='#B3B9C9'/>
              <Style.Triggers>
                <DataTrigger Binding='{Binding IsSelected, RelativeSource={RelativeSource AncestorType=ListBoxItem}}' Value='True'>
                  <Setter Property='Foreground' Value='#FFFFFF'/><Setter Property='FontWeight' Value='SemiBold'/>
                </DataTrigger>
              </Style.Triggers>
            </Style>
          </TextBlock.Style>
        </TextBlock>
      </Grid>
    </DataTemplate>

    <!-- Campo di testo a pillola (modal Scarica da sito). -->
    <Style x:Key='Field' TargetType='TextBox'>
      <Setter Property='Foreground' Value='#F4F6FA'/>
      <Setter Property='CaretBrush' Value='#38E1FF'/>
      <Setter Property='SelectionBrush' Value='#38E1FF'/>
      <Setter Property='SelectionOpacity' Value='0.5'/>
      <Setter Property='FontSize' Value='15'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='TextBox'>
            <Border x:Name='ring' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}}' BorderThickness='2' BorderBrush='Transparent'>
              <Border CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}, ConverterParameter=-2}' Background='#99101620' BorderBrush='#40FFFFFF' BorderThickness='1.5' Padding='20,0'>
                <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center' Focusable='False'/>
              </Border>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='ring' Property='BorderBrush' Value='#FFFFFF'/></Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Barra di avanzamento sottile ciano. -->
    <Style x:Key='Bar' TargetType='ProgressBar'>
      <Setter Property='Height' Value='6'/>
      <Setter Property='Foreground' Value='#38E1FF'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ProgressBar'>
            <Grid>
              <Border Background='#26FFFFFF' CornerRadius='3'/>
              <Border x:Name='PART_Track'><Border x:Name='PART_Indicator' HorizontalAlignment='Left' Background='{TemplateBinding Foreground}' CornerRadius='3'/></Border>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Card del sito: miniatura (se si decodifica), titolo, risoluzione, stato e i due pulsanti. -->
    <DataTemplate x:Key='SiteCard'>
      <StackPanel Width='250' Margin='0,0,14,18'>
        <Border Height='141' CornerRadius='14' Background='#E6141824'>
          <Grid>
            <TextBlock Text='&#xE714;' FontFamily='{StaticResource Icons}' FontSize='30' Foreground='#4A5170' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            <Border CornerRadius='14'><Border.Background><ImageBrush ImageSource='{Binding Thumb}' Stretch='UniformToFill'/></Border.Background></Border>
          </Grid>
        </Border>
        <TextBlock Text='{Binding Title}' ToolTip='{Binding Title}' Margin='2,10,2,0' FontSize='14' FontWeight='SemiBold' TextWrapping='Wrap' MaxHeight='40' TextTrimming='CharacterEllipsis'/>
        <TextBlock Text='{Binding Res}' Margin='2,2,2,0' FontSize='12.5' Foreground='{StaticResource Muted}'/>
        <TextBlock Text='{Binding Status}' ToolTip='{Binding Status}' Margin='2,4,2,0' Height='18' FontSize='13' Foreground='#7FEBFF' TextTrimming='CharacterEllipsis'/>
        <StackPanel Orientation='Horizontal' Margin='0,2,0,0'>
          <Button Style='{StaticResource Pill}' AutomationProperties.AutomationId='get' Height='34' FontSize='13' Padding='12,0' Content='Scarica' IsEnabled='{Binding Can}'
                  AutomationProperties.Name='{Binding Title, StringFormat={}Scarica {0}}'/>
          <Button Style='{StaticResource Pill}' AutomationProperties.AutomationId='apply' Height='34' FontSize='13' Padding='12,0' Margin='8,0,0,0' Content='Scarica e applica' IsEnabled='{Binding Can}'
                  Foreground='#04222A' Background='#38E1FF' BorderThickness='0' AutomationProperties.Name='{Binding Title, StringFormat={}Scarica e applica {0}}'/>
        </StackPanel>
      </StackPanel>
    </DataTemplate>
  </Window.Resources>

  <Grid>
    <Grid.RowDefinitions><RowDefinition Height='72'/><RowDefinition Height='*'/></Grid.RowDefinitions>

    <!-- Fondale immersivo: bagliori statici (sempre), fotogramma del video selezionato nitido, anteprima in riproduzione, velo leggero solo in basso per la leggibilita'. Il fotogramma e' nitido, non sfocato. -->
    <Grid Grid.RowSpan='2' IsHitTestVisible='False'>
      <Rectangle>
        <Rectangle.Fill>
          <RadialGradientBrush Center='0.26,0.2' GradientOrigin='0.26,0.2' RadiusX='0.55' RadiusY='0.5'>
            <GradientStop Color='#D00E5E5A' Offset='0'/><GradientStop Color='#000E5E5A' Offset='1'/>
          </RadialGradientBrush>
        </Rectangle.Fill>
      </Rectangle>
      <Rectangle>
        <Rectangle.Fill>
          <RadialGradientBrush Center='0.8,0.68' GradientOrigin='0.8,0.68' RadiusX='0.5' RadiusY='0.55'>
            <GradientStop Color='#C08A4814' Offset='0'/><GradientStop Color='#008A4814' Offset='1'/>
          </RadialGradientBrush>
        </Rectangle.Fill>
      </Rectangle>
      <Image x:Name='previewImg' Stretch='UniformToFill' RenderOptions.BitmapScalingMode='HighQuality'/>
      <Rectangle x:Name='tabVeil' Fill='#CC070A0F' Opacity='0'/>
      <MediaElement x:Name='previewMedia' LoadedBehavior='Manual' UnloadedBehavior='Manual' Volume='0' Stretch='UniformToFill' Visibility='Collapsed'/>
      <Rectangle>
        <Rectangle.Fill>
          <LinearGradientBrush StartPoint='0,0' EndPoint='0,1'>
            <GradientStop Color='#40070A0F' Offset='0'/><GradientStop Color='#00070A0F' Offset='0.14'/>
            <GradientStop Color='#00070A0F' Offset='0.5'/><GradientStop Color='#99070A0F' Offset='0.82'/><GradientStop Color='#CC070A0F' Offset='1'/>
          </LinearGradientBrush>
        </Rectangle.Fill>
      </Rectangle>
    </Grid>

    <!-- Header: logo, schede, importa. I bottoni di finestra stanno sopra, in alto a destra. -->
    <Grid x:Name='hdr' Margin='36,0,0,0'>
      <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
      <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
        <Border Width='36' Height='36' CornerRadius='10' Background='#38E1FF' Margin='0,0,12,0'>
          <Path Data='M2,10 C8,1 15,1 19,7 S29,13 35,5' Stroke='#04222A' StrokeThickness='2.6' StrokeStartLineCap='Round' StrokeEndLineCap='Round' Stretch='Uniform' Width='18' Height='9'/>
        </Border>
        <TextBlock Text='Video Wallpaper' FontFamily='{StaticResource Display}' FontSize='18' FontWeight='SemiBold' VerticalAlignment='Center'/>
      </StackPanel>
      <Border Grid.Column='1' HorizontalAlignment='Center' VerticalAlignment='Center' CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}}' Background='#8C0E131A' BorderBrush='{StaticResource Line}' BorderThickness='1' Padding='3'>
        <StackPanel Orientation='Horizontal' KeyboardNavigation.DirectionalNavigation='Cycle' AutomationProperties.Name='Schede'>
          <RadioButton x:Name='navLib' GroupName='tab' IsChecked='True' Style='{StaticResource Nav}' Content='Libreria' AutomationProperties.Name='Scheda Libreria'/>
          <RadioButton x:Name='navMon' GroupName='tab' Style='{StaticResource Nav}' Content='Monitor' AutomationProperties.Name='Scheda Monitor'/>
          <RadioButton x:Name='navSet' GroupName='tab' Style='{StaticResource Nav}' Content='Impostazioni' AutomationProperties.Name='Scheda Impostazioni'/>
        </StackPanel>
      </Border>
      <Button x:Name='importBtn' Grid.Column='2' Style='{StaticResource Pill}' Height='44' Margin='0,0,150,0' VerticalAlignment='Center'
              Background='Transparent' BorderBrush='#66FFFFFF' shellns:WindowChrome.IsHitTestVisibleInChrome='True'
              Content='+  Importa video' AutomationProperties.Name='Importa video'/>
    </Grid>

    <!-- Scheda Libreria: la schermata del design (anteprima in fondale, titolo, azioni, fila di card). -->
    <Grid x:Name='libView' Grid.Row='1' Margin='36,0,36,26'>
      <Grid.RowDefinitions><RowDefinition Height='*'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
      <Button x:Name='playBtn' Style='{StaticResource PlayBtn}' Content='&#xE768;' HorizontalAlignment='Center' VerticalAlignment='Center' AutomationProperties.Name='Riproduci anteprima'/>
      <StackPanel Grid.Row='1'>
        <TextBlock Text='ANTEPRIMA' FontSize='12' FontWeight='SemiBold' Foreground='{StaticResource Muted}'/>
        <TextBlock x:Name='nameText' Text='Nessun video' FontFamily='{StaticResource Display}' FontSize='58' FontWeight='SemiBold' TextTrimming='CharacterEllipsis' Margin='-2,2,0,0'/>
        <StackPanel Orientation='Horizontal' Margin='0,18,0,0'>
          <Button x:Name='applyBtn' Style='{StaticResource Pill}' Height='52' Tag='&#xE73E;' Content='Applica sfondo' FontSize='16'
                  Foreground='#04222A' Background='#38E1FF' BorderThickness='0' AutomationProperties.Name='Applica sfondo'>
            <Button.Effect><DropShadowEffect Color='#38E1FF' BlurRadius='30' ShadowDepth='4' Direction='270' Opacity='0.4'/></Button.Effect>
          </Button>
          <Button x:Name='stopBtn' Style='{StaticResource Pill}' Height='52' Margin='14,0,0,0' Tag='&#xE71A;' Content='Ferma sfondo' FontSize='16' AutomationProperties.Name='Ferma sfondo'/>
          <Button x:Name='delBtn' Style='{StaticResource Pill}' Width='52' Height='52' Padding='0' Margin='14,0,0,0' Tag='&#xE74D;' Foreground='#FF8A9A'
                  Background='#33FF5D73' BorderBrush='#66FF8A9A' AutomationProperties.Name='Rimuovi dalla libreria' ToolTip='Elimina il video dalla libreria (tasto Canc)'/>
        </StackPanel>
        <StackPanel Orientation='Horizontal' Margin='0,16,0,0'>
          <Button x:Name='monSelBtn' Style='{StaticResource Pill}' Height='36' Padding='4,0' Margin='-6,0,0,0' Background='Transparent' BorderThickness='0' FontWeight='Normal'
                  AutomationProperties.Name='Modalita multi-monitor: apri la scheda Monitor' ToolTip='Apri la scheda Monitor'>
            <StackPanel Orientation='Horizontal'>
              <TextBlock Text='&#xE7F4;' FontFamily='{StaticResource Icons}' FontSize='16' VerticalAlignment='Center' Margin='0,0,10,0'/>
              <TextBlock x:Name='monSelText' Text='Monitor principale' FontSize='15' VerticalAlignment='Center'/>
              <TextBlock x:Name='monChev' Text='&#xE70D;' FontFamily='{StaticResource Icons}' FontSize='10' VerticalAlignment='Center' Margin='10,1,0,0'/>
            </StackPanel>
          </Button>
          <Ellipse x:Name='statusDot' Width='8' Height='8' Fill='#8A90A4' Margin='28,0,10,0' VerticalAlignment='Center'/>
          <TextBlock x:Name='statusText' Text='Sfondo inattivo' FontSize='14' Foreground='#D5D9E4' MaxWidth='560' TextTrimming='CharacterEllipsis' VerticalAlignment='Center'
                     AutomationProperties.LiveSetting='Polite'/>
        </StackPanel>
        <StackPanel Orientation='Horizontal' Margin='0,26,0,4'>
          <TextBlock Text='Collezione' FontFamily='{StaticResource Display}' FontSize='22' FontWeight='SemiBold' VerticalAlignment='Bottom'/>
          <TextBlock x:Name='countText' Foreground='{StaticResource Muted}' FontSize='14' VerticalAlignment='Bottom' Margin='12,0,0,3'/>
        </StackPanel>
        <Grid>
          <ListBox x:Name='list' Margin='-14,0,-14,0' Background='Transparent' BorderThickness='0' Foreground='#F4F6FA' ItemContainerStyle='{StaticResource CardItem}'
                   ItemTemplate='{StaticResource CardTemplate}' ScrollViewer.VerticalScrollBarVisibility='Disabled' ScrollViewer.HorizontalScrollBarVisibility='Auto'
                   ScrollViewer.CanContentScroll='False' KeyboardNavigation.TabNavigation='Continue' AutomationProperties.Name='Collezione video'>
            <ListBox.ItemsPanel><ItemsPanelTemplate><StackPanel Orientation='Horizontal' Margin='14,14,14,10'/></ItemsPanelTemplate></ListBox.ItemsPanel>
          </ListBox>
          <StackPanel x:Name='emptyText' Orientation='Horizontal' VerticalAlignment='Top' Margin='0,14,0,0' Visibility='Collapsed'>
            <TextBlock Text='&#xE714;' FontFamily='{StaticResource Icons}' FontSize='26' Foreground='#7A829E' VerticalAlignment='Center' Margin='0,0,14,0'/>
            <TextBlock Text='La libreria e&#xE8; vuota. Premi &quot;Importa video&quot; o scegli una cartella in Impostazioni.' Foreground='{StaticResource Muted}' VerticalAlignment='Center'/>
          </StackPanel>
        </Grid>
      </StackPanel>
    </Grid>

    <!-- Scheda Monitor: modalita' (Esteso / Duplicato / Per schermo) e video per ogni schermo. -->
    <ScrollViewer x:Name='monView' Grid.Row='1' Visibility='Collapsed' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' Focusable='False'>
      <StackPanel Margin='36,16,36,32' HorizontalAlignment='Left'>
        <TextBlock Text='Monitor' FontFamily='{StaticResource Display}' FontSize='36' FontWeight='SemiBold'/>
        <TextBlock x:Name='selText' Foreground='{StaticResource Muted}' Margin='0,4,0,0' TextTrimming='CharacterEllipsis'/>
        <StackPanel x:Name='monRow' Orientation='Horizontal' Margin='0,28,0,0'>
          <TextBlock Text='&#xE7F4;' FontFamily='{StaticResource Icons}' FontSize='30' VerticalAlignment='Center' Margin='0,0,16,0'/>
          <TextBlock Text='Monitor principale' FontSize='18' VerticalAlignment='Center'/>
        </StackPanel>
        <WrapPanel x:Name='modeBox' Margin='0,28,0,0' Visibility='Collapsed'>
          <StackPanel Width='480' Margin='0,0,32,0'>
          <Border CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}}' BorderBrush='{StaticResource Line}' BorderThickness='1' Background='#8C0E131A' Padding='3'>
            <UniformGrid Columns='3' KeyboardNavigation.DirectionalNavigation='Cycle' AutomationProperties.Name='Modalit&#xE0; multi-monitor'>
              <RadioButton x:Name='segSpan' GroupName='mode' Style='{StaticResource Seg}' Content='Esteso' ToolTip='Un video che si estende su tutti gli schermi' AutomationProperties.Name='Esteso: un video su tutti gli schermi'/>
              <RadioButton x:Name='segDup' GroupName='mode' Style='{StaticResource Seg}' Content='Duplicato' ToolTip='Lo stesso video ripetuto su ogni schermo' AutomationProperties.Name='Duplicato: lo stesso video su ogni schermo'/>
              <RadioButton x:Name='segPer' GroupName='mode' Style='{StaticResource Seg}' Content='Per schermo' ToolTip='Un video diverso per ogni schermo' AutomationProperties.Name='Per schermo: un video diverso su ogni schermo'/>
            </UniformGrid>
          </Border>
          <TextBlock Text='Adattamento' FontSize='14' FontWeight='SemiBold' Margin='2,18,0,6'/>
          <Border CornerRadius='{Binding ActualHeight, RelativeSource={RelativeSource Self}, Converter={StaticResource Half}}' BorderBrush='{StaticResource Line}' BorderThickness='1' Background='#8C0E131A' Padding='3'>
            <UniformGrid Columns='3' KeyboardNavigation.DirectionalNavigation='Cycle' AutomationProperties.Name='Adattamento del video allo schermo'>
              <RadioButton x:Name='fitFill' GroupName='fit' Style='{StaticResource Seg}' Content='Riempi e taglia' AutomationProperties.Name='Riempi e taglia: il video riempie lo schermo, i bordi in eccesso vengono tagliati'/>
              <RadioButton x:Name='fitFit' GroupName='fit' Style='{StaticResource Seg}' Content='Adatta, con bande' AutomationProperties.Name='Adatta, con bande: il video si vede tutto, con bande nere'/>
              <RadioButton x:Name='fitStretch' GroupName='fit' Style='{StaticResource Seg}' Content='Estendi, deforma' AutomationProperties.Name='Estendi, deforma: il video riempie lo schermo e si deforma'/>
            </UniformGrid>
          </Border>
          <TextBlock x:Name='fitHint' Foreground='{StaticResource Muted}' FontSize='13' TextWrapping='Wrap' Margin='2,8,0,0'/>
          <StackPanel Orientation='Horizontal' Margin='0,14,0,0'>
            <Button x:Name='monApply' Style='{StaticResource Pill}' Height='44' Tag='&#xE73E;' Content='Applica' Foreground='#04222A' Background='#38E1FF' BorderThickness='0' AutomationProperties.Name='Applica le modifiche ai monitor'/>
            <Button x:Name='monCancel' Style='{StaticResource Pill}' Height='44' Margin='10,0,0,0' Content='Annulla' AutomationProperties.Name='Annulla le modifiche ai monitor'/>
            <Button x:Name='monIdent' Style='{StaticResource Pill}' Height='44' Margin='10,0,0,0' Tag='&#xE7F4;' Content='Identifica' AutomationProperties.Name='Identifica i monitor: mostra il numero su ogni schermo per due secondi' ToolTip='Mostra il numero su ogni schermo per due secondi'/>
          </StackPanel>
          <TextBlock x:Name='monPending' Text='Modifiche non applicate' Foreground='#FBBF24' FontSize='14' Margin='2,10,0,0' Visibility='Collapsed' AutomationProperties.LiveSetting='Polite'/>
          </StackPanel>
          <StackPanel Width='560'>
          <Border CornerRadius='16' BorderBrush='{StaticResource Line}' BorderThickness='1' Background='#8C0E131A'>
            <Canvas x:Name='monPrev' Width='558' Height='310' ClipToBounds='True' KeyboardNavigation.TabNavigation='Continue' AutomationProperties.Name='Anteprima dei tuoi monitor'/>
          </Border>
          <TextBlock x:Name='monHint' Foreground='{StaticResource Muted}' FontSize='13' TextWrapping='Wrap' Margin='2,8,0,0'/>
          <Grid Margin='0,18,0,6'>
            <TextBlock Text='Video' FontSize='14' FontWeight='SemiBold' VerticalAlignment='Center' Margin='2,0,0,0'/>
            <Button x:Name='monAll' Style='{StaticResource Pill}' Height='36' FontSize='13' Padding='16,0' HorizontalAlignment='Right' Content='Usa lo stesso su tutti' Visibility='Collapsed'
                    AutomationProperties.Name='Usa il video selezionato su tutti i monitor'/>
          </Grid>
          <ListBox x:Name='monClips' Margin='-8,0,-8,0' Background='Transparent' BorderThickness='0' Foreground='#F4F6FA' ItemContainerStyle='{StaticResource ChipItem}'
                   ItemTemplate='{StaticResource ChipTemplate}' ScrollViewer.VerticalScrollBarVisibility='Disabled' ScrollViewer.HorizontalScrollBarVisibility='Auto'
                   ScrollViewer.CanContentScroll='False' KeyboardNavigation.TabNavigation='Once' AutomationProperties.Name='Video da assegnare ai monitor'>
            <ListBox.ItemsPanel><ItemsPanelTemplate><StackPanel Orientation='Horizontal' Margin='8,6,8,10'/></ItemsPanelTemplate></ListBox.ItemsPanel>
          </ListBox>
          </StackPanel>
        </WrapPanel>
      </StackPanel>
    </ScrollViewer>

    <!-- Scheda Impostazioni: ottimizza un video (sostituisce l'originale) e cartella dei video. -->
    <StackPanel x:Name='setView' Grid.Row='1' Visibility='Collapsed' Margin='36,16,36,32' Width='620' HorizontalAlignment='Left' VerticalAlignment='Top'>
      <TextBlock Text='Impostazioni' FontFamily='{StaticResource Display}' FontSize='36' FontWeight='SemiBold'/>
      <TextBlock Text='Ottimizza video' FontSize='16' FontWeight='SemiBold' Margin='0,24,0,4'/>
      <TextBlock Text='Crea una versione leggera (max 1080p, 30 fps, senza audio) che sostituisce l&#x2019;originale. Richiede ffmpeg.' Foreground='{StaticResource Muted}' FontSize='14' TextWrapping='Wrap' Margin='0,0,0,10'/>
      <Border CornerRadius='16' BorderBrush='{StaticResource Line}' BorderThickness='1' Background='#8C0E131A' Padding='6'>
        <ListBox x:Name='optList' MaxHeight='232' Background='Transparent' BorderThickness='0' Foreground='#F4F6FA' ItemContainerStyle='{StaticResource OptItem}'
                 ItemTemplate='{StaticResource OptTemplate}' AutomationProperties.Name='Video da ottimizzare'/>
      </Border>
      <StackPanel Orientation='Horizontal' Margin='0,14,0,0'>
        <Button x:Name='optBtn' Style='{StaticResource Pill}' Height='48' Tag='&#xE945;' Content='Ottimizza video' AutomationProperties.Name='Ottimizza il video selezionato'
                ToolTip='Sostituisce il video selezionato con una copia leggera'/>
        <TextBlock x:Name='optMsg' Margin='16,0,0,0' VerticalAlignment='Center' Foreground='#D5D9E4' FontSize='14' TextTrimming='CharacterEllipsis' MaxWidth='360' AutomationProperties.LiveSetting='Polite'/>
      </StackPanel>
      <TextBlock Text='Cartella dei video' FontSize='16' FontWeight='SemiBold' Margin='0,28,0,8'/>
      <Grid>
        <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
        <TextBlock x:Name='dirText' Foreground='{StaticResource Muted}' FontSize='14' VerticalAlignment='Center' TextTrimming='CharacterEllipsis' Margin='2,0,16,0' AutomationProperties.Name='Cartella dei video attuale'/>
        <Button x:Name='folderBtn' Grid.Column='1' Style='{StaticResource Pill}' Height='36' FontSize='13' Padding='16,0' Content='Cambia cartella' AutomationProperties.Name='Cambia la cartella dei video'
                ToolTip='Mostra tutti i video di una cartella a tua scelta'/>
      </Grid>
    </StackPanel>

    <!-- Modal Importa video: due scelte. Esc o Annulla chiudono. -->
    <Grid x:Name='importModal' Grid.RowSpan='2' Visibility='Collapsed' Background='#B3070A0F'>
      <Border x:Name='modalCard' Width='460' HorizontalAlignment='Center' VerticalAlignment='Center' CornerRadius='20' Background='#F2141A24' BorderBrush='{StaticResource Line}' BorderThickness='1' Padding='26'>
        <StackPanel KeyboardNavigation.TabNavigation='Cycle' AutomationProperties.Name='Importa video'>
          <TextBlock Text='Importa video' FontFamily='{StaticResource Display}' FontSize='24' FontWeight='SemiBold'/>
          <TextBlock Text='Cosa vuoi importare?' Foreground='{StaticResource Muted}' Margin='0,4,0,18'/>
          <Button x:Name='pickFiles' Style='{StaticResource Choice}' AutomationProperties.Name='File singolo o pi&#xF9; file'>
            <StackPanel Orientation='Horizontal'>
              <TextBlock Text='&#xE8E5;' FontFamily='{StaticResource Icons}' FontSize='22' Foreground='{StaticResource Accent}' VerticalAlignment='Center'/>
              <StackPanel Margin='16,0,0,0'>
                <TextBlock Text='File singolo / pi&#xF9; file' FontSize='16' FontWeight='SemiBold'/>
                <TextBlock Text='Scegli uno o pi&#xF9; video dal computer' FontSize='13' Foreground='{StaticResource Muted}'/>
              </StackPanel>
            </StackPanel>
          </Button>
          <Button x:Name='pickFolder' Style='{StaticResource Choice}' AutomationProperties.Name='Cartella intera'>
            <StackPanel Orientation='Horizontal'>
              <TextBlock Text='&#xE8B7;' FontFamily='{StaticResource Icons}' FontSize='22' Foreground='{StaticResource Accent}' VerticalAlignment='Center'/>
              <StackPanel Margin='16,0,0,0'>
                <TextBlock Text='Cartella intera' FontSize='16' FontWeight='SemiBold'/>
                <TextBlock Text='Tutti i video della cartella, senza sottocartelle' FontSize='13' Foreground='{StaticResource Muted}'/>
              </StackPanel>
            </StackPanel>
          </Button>
          <Button x:Name='pickSite' Style='{StaticResource Choice}' AutomationProperties.Name='Scarica da sito'>
            <StackPanel Orientation='Horizontal'>
              <TextBlock Text='&#xE774;' FontFamily='{StaticResource Icons}' FontSize='22' Foreground='{StaticResource Accent}' VerticalAlignment='Center'/>
              <StackPanel Margin='16,0,0,0'>
                <TextBlock Text='Scarica da sito' FontSize='16' FontWeight='SemiBold'/>
                <TextBlock Text='Sfoglia i wallpaper di un sito e scaricali qui' FontSize='13' Foreground='{StaticResource Muted}'/>
              </StackPanel>
            </StackPanel>
          </Button>
          <Button x:Name='modalCancel' Style='{StaticResource Pill}' Height='40' HorizontalAlignment='Right' Margin='0,8,0,0' Background='Transparent' Content='Annulla' AutomationProperties.Name='Annulla'/>
        </StackPanel>
      </Border>
    </Grid>

    <!-- Modal Scarica da sito: URL, griglia di card, coda di download. Esc o Chiudi chiudono. -->
    <Grid x:Name='siteModal' Grid.RowSpan='2' Visibility='Collapsed' Background='#B3070A0F'>
      <Border x:Name='siteCard' Width='900' MaxHeight='780' Margin='0,48,0,24' HorizontalAlignment='Center' VerticalAlignment='Stretch' CornerRadius='20' Background='#F2141A24' BorderBrush='{StaticResource Line}' BorderThickness='1' Padding='26'>
        <Grid KeyboardNavigation.TabNavigation='Cycle' AutomationProperties.Name='Scarica da sito'>
          <Grid.RowDefinitions>
            <RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='Auto'/><RowDefinition Height='Auto'/>
            <RowDefinition Height='*'/><RowDefinition Height='Auto'/><RowDefinition Height='Auto'/>
          </Grid.RowDefinitions>
          <TextBlock Text='Scarica da sito' FontFamily='{StaticResource Display}' FontSize='24' FontWeight='SemiBold'/>
          <TextBlock Grid.Row='1' Text='Incolla l&#x2019;indirizzo di una pagina con wallpaper (elenco, categoria, ricerca o singolo). Funziona con desktophut.com.' Foreground='{StaticResource Muted}' TextWrapping='Wrap' Margin='0,4,0,14'/>
          <Grid Grid.Row='2'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
            <TextBox x:Name='siteUrl' Style='{StaticResource Field}' Height='46' VerticalContentAlignment='Center' AutomationProperties.Name='Indirizzo della pagina con i wallpaper'/>
            <Button x:Name='siteGo' Grid.Column='1' Style='{StaticResource Pill}' Height='46' Margin='12,0,0,0' Content='Carica' Foreground='#04222A' Background='#38E1FF' BorderThickness='0' AutomationProperties.Name='Carica la pagina'/>
          </Grid>
          <TextBlock x:Name='siteMsg' Grid.Row='3' Text='Premi Carica per vedere i wallpaper.' Foreground='{StaticResource Muted}' FontSize='14' Margin='2,12,0,10' TextWrapping='Wrap' AutomationProperties.LiveSetting='Polite'/>
          <ScrollViewer Grid.Row='4' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' Focusable='False'>
            <ItemsControl x:Name='siteItems' ItemTemplate='{StaticResource SiteCard}' AutomationProperties.Name='Wallpaper trovati'>
              <ItemsControl.ItemsPanel><ItemsPanelTemplate><WrapPanel/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
            </ItemsControl>
          </ScrollViewer>
          <Grid x:Name='siteDl' Grid.Row='5' Margin='0,10,0,0' Visibility='Collapsed'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
            <StackPanel VerticalAlignment='Center'>
              <TextBlock x:Name='siteDlText' FontSize='14' TextTrimming='CharacterEllipsis'/>
              <ProgressBar x:Name='siteBar' Style='{StaticResource Bar}' Margin='0,8,0,0' AutomationProperties.Name='Avanzamento del download'/>
            </StackPanel>
            <Button x:Name='siteCancel' Grid.Column='1' Style='{StaticResource Pill}' Height='38' Margin='16,0,0,0' Content='Annulla' AutomationProperties.Name='Annulla i download'/>
          </Grid>
          <StackPanel Grid.Row='6' Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,12,0,0'>
            <Button x:Name='siteMore' Style='{StaticResource Pill}' Height='40' Visibility='Collapsed' Content='Carica altri' AutomationProperties.Name='Carica altri wallpaper'/>
            <Button x:Name='siteClose' Style='{StaticResource Pill}' Height='40' Margin='10,0,0,0' Background='Transparent' Content='Chiudi' AutomationProperties.Name='Chiudi'/>
          </StackPanel>
        </Grid>
      </Border>
    </Grid>

    <!-- Bottoni di finestra: per ultimi, restano cliccabili anche con il modal aperto. -->
    <StackPanel Grid.RowSpan='2' Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Top'>
      <Button x:Name='minBtn' Style='{StaticResource CapBtn}' Content='&#xE921;' AutomationProperties.Name='Riduci a icona'/>
      <Button x:Name='maxBtn' Style='{StaticResource CapBtn}' Content='&#xE922;' AutomationProperties.Name='Ingrandisci'/>
      <Button x:Name='closeBtn' Style='{StaticResource CapBtn}' Tag='#C42B1C' Content='&#xE8BB;' AutomationProperties.Name='Chiudi'/>
    </StackPanel>
  </Grid>
</Window>";
}

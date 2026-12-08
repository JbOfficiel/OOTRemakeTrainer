using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OOTRemakeTrainer.Services;
using Trainer.Core;
using Trainer.Core.Cheats;

namespace OOTRemakeTrainer;

public partial class MainWindow : Window
{
    readonly AppSettings _settings = AppSettings.Load();
    GameSession _session;
    readonly ObservableCollection<CheatViewModel> _vms = new();
    HotkeyManager? _hotkeys;
    readonly DispatcherTimer _ui = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer _updTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly System.Collections.Concurrent.ConcurrentQueue<string> _logQueue = new();
    string? _rebinding;
    UpdateManifest? _pendingUpdate;
    bool _loading = true;
    string _tab = CheatCatalog.Categories[0];
    readonly Dictionary<string, (System.Windows.Controls.RadioButton btn, System.Windows.Shapes.Ellipse dot, System.Windows.Controls.TextBlock count)> _tabs = new();

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = "v" + Updater.CurrentVersion.ToString(3);
        _session = CreateSession();
        CheatList.ItemsSource = _vms;

        if (!double.IsNaN(_settings.WindowLeft)) { WindowStartupLocation = WindowStartupLocation.Manual; Left = _settings.WindowLeft; Top = _settings.WindowTop; }
        if (!double.IsNaN(_settings.WindowWidth) && _settings.WindowWidth >= MinWidth) { Width = _settings.WindowWidth; Height = Math.Max(MinHeight, _settings.WindowHeight); }
        if (CheatCatalog.Categories.Contains(_settings.SelectedTab)) _tab = _settings.SelectedTab;
        BuildTabs();
        RestoreToggles.IsChecked = _settings.RestoreTogglesOnStart;
        AutoCheck.IsChecked = _settings.CheckUpdatesOnStart;
        ManifestUrl.Text = _settings.UpdateManifestUrl;
        RollbackButton.IsEnabled = Updater.HasPrevious;
        SettingsPath.Text = $"Préférences enregistrées automatiquement dans {AppSettings.Folder}";
        _loading = false;

        Loaded += OnLoaded;
        Closing += (_, _) => Shutdown();
        PreviewKeyDown += OnPreviewKeyDown;
        _ui.Tick += (_, _) => RefreshUi();
    }

    GameSession CreateSession()
    {
        var s = new GameSession(CheatCatalog.Create(), AppSettings.Folder);
        s.Log += msg => { _logQueue.Enqueue(msg); TrainerLog.Write(msg); };
        _vms.Clear();
        foreach (var c in s.Cheats) { c.SliderValue = _settings.Values.TryGetValue(c.Id, out var sv) ? Math.Clamp(sv, c.SliderMin, c.SliderMax) : c.SliderDefault; _vms.Add(new CheatViewModel(c, SaveToggles)); }
        if (_settings.RestoreTogglesOnStart)
        {
            var saved = new Dictionary<string, bool>(_settings.Enabled);   // turning one on saves the toggles: read a copy
            foreach (var vm in _vms) if (vm.CanToggle && saved.TryGetValue(vm.Id, out var on) && on) vm.Enabled = true;
        }
        ApplyFilter();
        return s;
    }

    void OnLoaded(object? sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        _hotkeys = new HotkeyManager(hwnd);
        _hotkeys.Pressed += OnHotkey;
        foreach (var (id, k) in CheatCatalog.DefaultKeys)
            if (!_settings.Hotkeys.ContainsKey(id)) _settings.Hotkeys[id] = new HotkeyBinding { Modifiers = k.mods, Key = k.vk };
        RegisterHotkeys();

        Log($"OOTRemakeTrainer v{Updater.CurrentVersion.ToString(3)} démarré — {_vms.Count(v => v.CanToggle)}/{_vms.Count} cheats opérationnels" + (App.PostUpdate ? " (après mise à jour)" : ""));
        if (App.UpdateFailed)
        {
            Log("La dernière mise à jour a échoué : la version d'origine a été restaurée automatiquement.");
            SkipVersion(_settings.PendingUpdateVersion);
            _settings.PendingUpdateVersion = ""; _settings.Save();
        }
        foreach (var v in LongshotLocator.InstalledBuilds())
            Log($"Longshot installé : {v.Short} — {v.BuildDir}" + (v.ModCount > 0 ? $" ({v.ModCount} mod(s) dans ce profil)" : ""));
        _session.Start();
        _ui.Start();
        Updater.SignalHealthy(App.HealthEvent);
        if (App.RollbackNow && Updater.HasPrevious) RunSwap(Updater.PreviousExe, isRollback: true);
        else if (App.ApplyUpdateNow) _ = ApplyUpdateUnattended();
        else if (_settings.CheckUpdatesOnStart && !string.IsNullOrWhiteSpace(_settings.UpdateManifestUrl)) _ = ApplyUpdateUnattended();
        _updTimer.Tick += (_, _) => { if (_settings.CheckUpdatesOnStart && _pendingUpdate == null && !string.IsNullOrWhiteSpace(_settings.UpdateManifestUrl)) _ = CheckUpdates(false); };
        _updTimer.Start();
    }

    void RegisterHotkeys()
    {
        if (_hotkeys == null) return;
        var kinds = _vms.Select(v => v.Kind).Append("disableall").ToHashSet();
        var failed = _hotkeys.RegisterAll(_settings.Hotkeys.Where(kv => kinds.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
        foreach (var f in failed) Log($"Raccourci {HotkeyManager.Describe(_settings.Hotkeys[f])} indisponible (déjà utilisé par un autre programme) pour « {KindName(f)} »");
        foreach (var vm in _vms) vm.Hotkey = HotkeyManager.Describe(_settings.Hotkeys.GetValueOrDefault(vm.Kind));
        DisableAllButton.Content = $"TOUT DÉSACTIVER  [{HotkeyManager.Describe(_settings.Hotkeys.GetValueOrDefault("disableall"))}]";
    }

    void OnHotkey(string action)
    {
        if (action == "disableall") { DisableAll(); return; }
        var vm = _vms.FirstOrDefault(v => v.Kind == action);
        if (vm == null) return;
        if (!vm.CanToggle) { Log($"Raccourci « {vm.Name} » : cheat non disponible, aucun effet"); System.Media.SystemSounds.Beep.Play(); return; }
        vm.Enabled = !vm.Enabled;
        Log($"{vm.Name} : {(vm.Enabled ? "ON" : "OFF")} (raccourci)");
        System.Media.SystemSounds.Asterisk.Play();
    }

    void RefreshUi()
    {
        while (_logQueue.TryDequeue(out var line)) AppendLog(line);
        bool attached = _session.State is ConnectionState.Connected;
        foreach (var vm in _vms) vm.Refresh(attached);

        (Color c, string t) = _session.State switch
        {
            ConnectionState.Connected => (Color.FromRgb(0x3F, 0xCF, 0x7A), _session.StateText),
            ConnectionState.Attaching => (Color.FromRgb(0xFF, 0xC9, 0x3C), _session.StateText),
            ConnectionState.Error => (Color.FromRgb(0xFF, 0x44, 0x52), _session.StateText),
            _ => (Color.FromRgb(0x56, 0x60, 0x7D), _session.StateText),
        };
        ConnDot.Fill = new SolidColorBrush(c); ConnGlow.Color = c; ConnText.Text = t;
        var v = _session.Version;
        GameInfoText.Text = v == null ? "Ocarina of Time (Switch 2) via Longshot · détection automatique de longshot-game.exe, de la version et de la mémoire du jeu"
            : $"Longshot {v.Longshot} · jeu {v.TitleId} v{v.GameVersion} · image {v.ImageSha}…" + (v.ModCount > 0 ? $" · {v.ModCount} mod(s) actif(s)" : " · sans mod");
        SupportText.Text = attached ? _session.Engine : "";
        ModeText.Text = !attached ? "—" : _session.Where;
        foreach (var (m, tb) in _tabs)
        {
            int on = _vms.Count(x => x.Tab == m && x.Enabled);
            tb.count.Text = on > 0 ? $" {on}" : "";
        }
    }

    void ApplyFilter()
    {
        string? lastCat = null;
        foreach (var vm in _vms)
        {
            bool show = vm.Tab == _tab;
            vm.RowVisibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) continue;
            vm.HeaderVisibility = vm.CategoryHeader != lastCat ? Visibility.Visible : Visibility.Collapsed;
            lastCat = vm.CategoryHeader;
        }
        CheatList.Items.Refresh();
        var inTab = _vms.Where(x => x.Tab == _tab).ToList();
        int ready = inTab.Count(x => x.CanToggle);
        TabInfo.Text = $"{_tab} — {ready} cheat(s) activable(s) sur {inTab.Count}" + (ready < inTab.Count ? $" · {inTab.Count - ready} non disponible(s) (visibles, non activables)" : "");
    }

    // ------------------------------------------------------------------ tabs
    void BuildTabs()
    {
        foreach (var m in CheatCatalog.Categories)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 0, Height = 0, Visibility = Visibility.Collapsed };
            var count = new System.Windows.Controls.TextBlock { FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("Ok"), VerticalAlignment = VerticalAlignment.Center };
            var title = new System.Windows.Controls.TextBlock { Text = m.ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            title.SetBinding(System.Windows.Controls.TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(System.Windows.Controls.RadioButton), 1) });
            var sp = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            sp.Children.Add(dot); sp.Children.Add(title); sp.Children.Add(count);
            var b = new System.Windows.Controls.RadioButton { Content = sp, GroupName = "tabs", Style = (Style)FindResource("TabButton"), IsChecked = m == _tab, Tag = m };
            b.Checked += (_, _) => { _tab = m; _settings.SelectedTab = m; if (!_loading) _settings.Save(); ApplyFilter(); };
            TabStrip.Children.Add(b);
            _tabs[m] = (b, dot, count);
        }
    }

    void SelectTab(string m) { if (_tabs.TryGetValue(m, out var t)) t.btn.IsChecked = true; }

    string KindName(string kind) => kind == "disableall" ? "Tout désactiver" : _vms.FirstOrDefault(v => v.Kind == kind)?.Name ?? kind;

    // ------------------------------------------------------------------ actions
    void DisableAll_Click(object s, RoutedEventArgs e) => DisableAll();
    void DisableAll() { _session.DisableAll(); SaveToggles(); System.Media.SystemSounds.Hand.Play(); }

    void SaveToggles()
    {
        foreach (var vm in _vms) { if (vm.IsPlanned) { _settings.Enabled.Remove(vm.Id); continue; } _settings.Enabled[vm.Id] = vm.Enabled; if (vm.HasSlider) _settings.Values[vm.Id] = vm.SliderValue; }
        _settings.Save();
    }

    void Setting_Changed(object s, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.RestoreTogglesOnStart = RestoreToggles.IsChecked == true;
        _settings.CheckUpdatesOnStart = AutoCheck.IsChecked == true;
        _settings.UpdateManifestUrl = ManifestUrl.Text.Trim();
        _settings.Save();
    }

    // ------------------------------------------------------------------ hotkey rebinding
    void Hotkey_Click(object s, RoutedEventArgs e)
    {
        _rebinding = (string)((FrameworkElement)s).Tag;
        _hotkeys?.UnregisterAll();
        foreach (var v in _vms.Where(v => v.Kind == _rebinding)) v.Hotkey = "appuyez…";
        Focus();
    }

    void OnPreviewKeyDown(object s, KeyEventArgs e)
    {
        if (_rebinding == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift) return;
        e.Handled = true;
        var b = new HotkeyBinding();
        if (key != Key.Escape)
        {
            b.Key = (uint)KeyInterop.VirtualKeyFromKey(key);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) b.Modifiers |= 2;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) b.Modifiers |= 1;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) b.Modifiers |= 4;
            foreach (var kv in _settings.Hotkeys.Where(kv => kv.Key != _rebinding && kv.Value.Key == b.Key && kv.Value.Modifiers == b.Modifiers).ToList())
                _settings.Hotkeys[kv.Key] = new HotkeyBinding();   // one key = one action
        }
        _settings.Hotkeys[_rebinding] = b;
        Log($"Raccourci de « {KindName(_rebinding)} » (tous les onglets) : {HotkeyManager.Describe(b)}");
        _rebinding = null;
        _settings.Save();
        RegisterHotkeys();
    }

    // ------------------------------------------------------------------ updates
    void CheckUpdate_Click(object s, RoutedEventArgs e) { Setting_Changed(s, e); _ = CheckUpdates(true); }

    bool _updLogged;
    async Task CheckUpdates(bool verbose)
    {
        _updLogged = true;
        try
        {
            var m = await Updater.CheckAsync(_settings.UpdateManifestUrl);
            if (m == null) { if (verbose || !_updLogged) Log($"Le trainer est à jour (v{Updater.CurrentVersion.ToString(3)})."); return; }
            _pendingUpdate = m;
            UpdateTitle.Text = $"Mise à jour disponible : v{m.Version} (actuelle v{Updater.CurrentVersion.ToString(3)}) — signature vérifiée";
            UpdateNotes.Text = m.Notes;
            UpdateBanner.Visibility = Visibility.Visible;
            Log($"Mise à jour v{m.Version} disponible (manifeste signé valide).");
        }
        catch (System.Net.Http.HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { Log("Vérification des mises à jour : aucune version publiée sur le canal pour l'instant."); }
        catch (Exception ex) { Log("Vérification des mises à jour : " + ex.Message); }
    }

    void SkipVersion(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return;
        if (!_settings.SkippedUpdateVersions.Contains(v)) _settings.SkippedUpdateVersions.Add(v); _settings.Save();
        Log($"La v{v} ne sera plus installée automatiquement (bouton « Vérifier » pour la proposer à nouveau).");
    }

    async Task ApplyUpdateUnattended()
    {
        await CheckUpdates(true);
        if (_pendingUpdate == null) return;
        if (_settings.SkippedUpdateVersions.Contains(_pendingUpdate.Version)) { Log($"Mise à jour automatique : v{_pendingUpdate.Version} ignorée (elle a échoué ou a été annulée sur ce PC)."); return; }
        InstallUpdate_Click(this, new RoutedEventArgs());
    }

    async void InstallUpdate_Click(object s, RoutedEventArgs e)
    {
        if (_pendingUpdate == null) return;
        InstallUpdateButton.IsEnabled = false;
        try
        {
            var progress = new Progress<double>(p => InstallUpdateButton.Content = $"{p:P0}");
            var file = await Updater.DownloadAsync(_pendingUpdate, progress);
            Log($"Téléchargement vérifié (taille + SHA-256 + signature) : {file}");
            RunSwap(file, isRollback: false);
        }
        catch (Exception ex) { Log("Mise à jour annulée : " + ex.Message); }
        finally { InstallUpdateButton.IsEnabled = true; InstallUpdateButton.Content = "Installer"; }
    }

    void Rollback_Click(object s, RoutedEventArgs e)
    {
        if (!Updater.HasPrevious) { Log("Aucune version précédente disponible."); return; }
        if (MessageBox.Show("Revenir à la version précédente du trainer ?", "OOTRemakeTrainer", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        RunSwap(Updater.PreviousExe, isRollback: true);
    }

    async void RunSwap(string exe, bool isRollback)
    {
        _ui.Stop();
        _session.Dispose();          // gives the game its own values back
        _hotkeys?.UnregisterAll();
        bool ok;
        Log(isRollback ? "Retour à la version précédente…" : "Installation de la mise à jour…");
        var target = isRollback ? Updater.CurrentVersion.ToString(3) : _pendingUpdate?.Version ?? "";
        if (isRollback) SkipVersion(target);                       // the version we leave must not come back by itself
        else { _settings.PendingUpdateVersion = target; _settings.Save(); }
        try { ok = await Task.Run(() => Updater.StartInstaller(exe, Log)); }
        catch (Exception ex) { Log("Échec de l'installation : " + ex.Message); ok = false; }
        if (ok) { _settings.Save(); Application.Current.Shutdown(); return; }
        if (!isRollback) { _settings.PendingUpdateVersion = ""; SkipVersion(target); }
        _session = CreateSession();
        CheatList.ItemsSource = _vms;
        RegisterHotkeys();
        _session.Start();
        _ui.Start();
        RollbackButton.IsEnabled = Updater.HasPrevious;
    }

    // ------------------------------------------------------------------ log / window
    void Log(string msg) { var line = $"[{DateTime.Now:HH:mm:ss}] {msg}"; _logQueue.Enqueue(line); TrainerLog.Write(line); }

    void AppendLog(string line)
    {
        LogBox.AppendText(line + Environment.NewLine);
        if (LogBox.LineCount > 2000) LogBox.Text = string.Join(Environment.NewLine, LogBox.Text.Split(Environment.NewLine).TakeLast(1000));
        LogBox.ScrollToEnd();
    }

    void Shutdown()
    {
        _settings.WindowLeft = Left; _settings.WindowTop = Top; _settings.WindowWidth = Width; _settings.WindowHeight = Height;
        SaveToggles();
        _ui.Stop();
        _session.Dispose();   // restores every game value the trainer was holding
        _hotkeys?.Dispose();
    }

    void Minimize_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object s, RoutedEventArgs e) => Close();
}

/// <summary>Longshot builds installed by the Longshot launcher (for the startup log only).</summary>
static class LongshotLocator
{
    public static IEnumerable<Trainer.Core.Longshot.LongshotVersion> InstalledBuilds()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LongshotLauncher", "versions");
        if (!Directory.Exists(root)) yield break;
        IEnumerable<string> exes;
        try { exes = Directory.EnumerateFiles(root, "longshot-game.exe", SearchOption.AllDirectories).ToList(); } catch { yield break; }
        foreach (var exe in exes)
            if (File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "longshot_build.json")))
                yield return Trainer.Core.Longshot.LongshotInstall.Read(exe);
    }
}

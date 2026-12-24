using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace CS2highlight;

/// <summary>
/// The "Web / OBS" tab: starts the web server, sets up the intro/outro/overlay pages and edits their templates.
/// Every change is pushed to <see cref="OverlayServer.Shared"/> (so open previews reload) and saved to disk.
/// </summary>
public partial class WebPanel : UserControl
{
    private readonly OverlayServer _server = OverlayServer.Shared;
    private readonly ObservableCollection<SelectablePlayer> _scorePlayers = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private WebSettings _settings;
    private bool _loading;

    private DemoData? _data;
    private IReadOnlyCollection<string> _focusKeys = [];

    private PageKind? _editKind;
    private string _editName = "";
    private DateTime _restoreArmedUntil;

    public WebPanel()
    {
        InitializeComponent();
        _settings = WebSettings.Load();
        ScorePlayersList.ItemsSource = _scorePlayers;
        FolderBox.Text = AppPaths.WebDir;

        try { Templates.EnsureDefaults(); }
        catch (Exception ex) { EditorStatus.Text = "Could not create the template folder: " + ex.Message; }

        LoadControls();
        HookChanges();
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            ApplySettings();
        };

        _server.StateChanged += () => Dispatcher.UIThread.Post(UpdateServerStatus);
        _server.UpdateSettings(Clone(_settings));
        PushMatch();
        UpdateServerStatus();

        if (_settings.StartWithApp) _ = StartServerAsync();
    }

    // ---------- Called by the main window ----------

    /// <summary>A demo was loaded: fill the scoreboard player list (everyone ticked).</summary>
    public void SetDemo(DemoData data, IReadOnlyCollection<string> focusKeys)
    {
        _data = data;
        _focusKeys = focusKeys;
        foreach (var p in _scorePlayers) p.PropertyChanged -= ScorePlayer_Changed;
        _scorePlayers.Clear();
        foreach (var p in data.Players.Values.Where(p => p.Team != Team.None)
                     .OrderBy(p => p.Team).ThenByDescending(p => p.Kills))
        {
            var sp = new SelectablePlayer { Player = p, IsSelected = true };
            sp.PropertyChanged += ScorePlayer_Changed;
            _scorePlayers.Add(sp);
        }
        NoDemoText.IsVisible = _scorePlayers.Count == 0;
        PushMatch();
    }

    /// <summary>The focus players changed in the Highlights tab.</summary>
    public void SetFocusPlayers(IReadOnlyCollection<string> focusKeys)
    {
        _focusKeys = focusKeys;
        PushMatch();
    }

    public async Task ShutdownAsync()
    {
        ReadControls();
        _settings.Save();
        await _server.StopAsync();
    }

    // ---------- Settings <-> controls ----------

    private void LoadControls()
    {
        _loading = true;
        PortBox.Value = _settings.Port;
        LanBox.IsChecked = _settings.AllowLan;
        StartWithAppBox.IsChecked = _settings.StartWithApp;
        IntroAutoBox.IsChecked = _settings.IntroInAutoPlay;
        OverlayAutoBox.IsChecked = _settings.OverlayInAutoPlay;
        OutroAutoBox.IsChecked = _settings.OutroInAutoPlay;
        BulletDrawBox.IsChecked = _settings.BulletDraw;
        BulletSoundBox.IsChecked = _settings.BulletSound;

        IntroTitleBox.Text = _settings.IntroTitle;
        IntroContentBox.Text = _settings.IntroContent;
        IntroPlayersBox.IsChecked = _settings.IntroShowPlayers;
        IntroSecondsBox.Value = (decimal)_settings.IntroSeconds;

        OutroTitleBox.Text = _settings.OutroTitle;
        OutroContentBox.Text = _settings.OutroContent;
        OutroScoreboardBox.IsChecked = _settings.OutroShowScoreboard;
        OutroSecondsBox.Value = (decimal)_settings.OutroSeconds;

        SoundVolumeBox.Value = _settings.SoundVolume;
        FillTemplateLists();
        _loading = false;
    }

    private const string NoSound = "(none)";

    private void FillTemplateLists()
    {
        var was = _loading;
        _loading = true;
        Fill(IntroTemplateBox, PageKind.Intro, _settings.IntroTemplate);
        Fill(OutroTemplateBox, PageKind.Outro, _settings.OutroTemplate);
        Fill(OverlayTemplateBox, PageKind.Overlay, _settings.OverlayTemplate);
        FillSound(IntroSoundBox, _settings.IntroSound);
        FillSound(OutroSoundBox, _settings.OutroSound);
        _loading = was;

        static void FillSound(ComboBox box, string selected)
        {
            var names = new List<string> { NoSound };
            names.AddRange(Templates.ListSounds());
            box.ItemsSource = names;
            box.SelectedItem = selected.Length > 0 && names.Contains(selected) ? selected : NoSound;
        }

        static void Fill(ComboBox box, PageKind kind, string selected)
        {
            var names = Templates.List(kind);
            if (names.Count == 0) names.Add("standard.html");
            box.ItemsSource = names;
            box.SelectedItem = names.Contains(selected) ? selected : names[0];
        }
    }

    private void ReadControls()
    {
        _settings.Port = (int)(PortBox.Value ?? 8765);
        _settings.AllowLan = LanBox.IsChecked == true;
        _settings.StartWithApp = StartWithAppBox.IsChecked == true;
        _settings.IntroInAutoPlay = IntroAutoBox.IsChecked == true;
        _settings.OverlayInAutoPlay = OverlayAutoBox.IsChecked == true;
        _settings.OutroInAutoPlay = OutroAutoBox.IsChecked == true;
        _settings.BulletDraw = BulletDrawBox.IsChecked == true;
        _settings.BulletSound = BulletSoundBox.IsChecked == true;

        _settings.IntroTemplate = IntroTemplateBox.SelectedItem as string ?? "standard.html";
        _settings.IntroTitle = IntroTitleBox.Text ?? "";
        _settings.IntroContent = IntroContentBox.Text ?? "";
        _settings.IntroShowPlayers = IntroPlayersBox.IsChecked == true;
        _settings.IntroSeconds = (double)(IntroSecondsBox.Value ?? 6);

        _settings.OutroTemplate = OutroTemplateBox.SelectedItem as string ?? "standard.html";
        _settings.OutroTitle = OutroTitleBox.Text ?? "";
        _settings.OutroContent = OutroContentBox.Text ?? "";
        _settings.OutroShowScoreboard = OutroScoreboardBox.IsChecked == true;
        _settings.OutroSeconds = (double)(OutroSecondsBox.Value ?? 10);

        _settings.OverlayTemplate = OverlayTemplateBox.SelectedItem as string ?? "standard.html";
        _settings.IntroSound = SoundName(IntroSoundBox);
        _settings.OutroSound = SoundName(OutroSoundBox);
        _settings.SoundVolume = (int)(SoundVolumeBox.Value ?? 80);
    }

    private static string SoundName(ComboBox box) =>
        box.SelectedItem is string s && s != NoSound ? s : "";

    private void HookChanges()
    {
        foreach (var t in new[] { IntroTitleBox, IntroContentBox, OutroTitleBox, OutroContentBox })
            t.TextChanged += (_, _) => Changed();
        foreach (var c in new[] { LanBox, StartWithAppBox, IntroAutoBox, OverlayAutoBox, OutroAutoBox, BulletDrawBox, BulletSoundBox,
                     IntroPlayersBox, OutroScoreboardBox })
            c.IsCheckedChanged += (_, _) => Changed();
        foreach (var n in new[] { PortBox, IntroSecondsBox, OutroSecondsBox, SoundVolumeBox })
            n.ValueChanged += (_, _) => Changed();
        foreach (var b in new[] { IntroTemplateBox, OutroTemplateBox, OverlayTemplateBox, IntroSoundBox, OutroSoundBox })
            b.SelectionChanged += (_, _) => Changed();
    }

    private void Changed()
    {
        if (_loading) return;
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>Reads the controls, saves the settings and hands a copy to the server.</summary>
    private void ApplySettings()
    {
        ReadControls();
        _settings.Save();
        _server.UpdateSettings(Clone(_settings));
        UpdatePlayersText();
    }

    private static WebSettings Clone(WebSettings s) => s.Clone();

    // ---------- Match data ----------

    private void ScorePlayer_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SelectablePlayer.IsSelected)) PushMatch();
    }

    private void PushMatch()
    {
        MatchSummary match;
        if (_data == null)
        {
            match = MatchSummary.Sample();
        }
        else
        {
            var picked = _scorePlayers.Where(p => p.IsSelected).Select(p => p.Player.Key).ToHashSet();
            match = MatchSummary.From(_data, _focusKeys, picked);
        }
        _server.UpdateMatch(match);
        UpdatePlayersText();
    }

    private void UpdatePlayersText()
    {
        if (_data == null)
        {
            IntroPlayersText.Text = "Open a demo and pick players in the Highlights tab (the preview uses sample names).";
            return;
        }
        var names = _focusKeys.Select(k => _data.Players.TryGetValue(k, out var p) ? p.Name : null).OfType<string>().ToList();
        IntroPlayersText.Text = names.Count > 0 ? string.Join(", ", names) : "No focus players selected yet.";
    }

    private void ScoreAll_Click(object? sender, RoutedEventArgs e) => SetScore(_ => true);
    private void ScoreNone_Click(object? sender, RoutedEventArgs e) => SetScore(_ => false);
    private void ScoreFocus_Click(object? sender, RoutedEventArgs e) => SetScore(p => _focusKeys.Contains(p.Player.Key));

    private void SetScore(Func<SelectablePlayer, bool> pick)
    {
        foreach (var p in _scorePlayers) p.PropertyChanged -= ScorePlayer_Changed;
        foreach (var p in _scorePlayers) p.IsSelected = pick(p);
        foreach (var p in _scorePlayers) p.PropertyChanged += ScorePlayer_Changed;
        PushMatch();
    }

    // ---------- Server ----------

    private async void Server_Click(object? sender, RoutedEventArgs e)
    {
        if (_server.IsRunning)
        {
            await _server.StopAsync();
            return;
        }
        ApplySettings();
        await StartServerAsync();
    }

    private async Task StartServerAsync()
    {
        try
        {
            ServerStatus.Text = "Starting…";
            await _server.StartAsync(_settings.Port, _settings.AllowLan);
        }
        catch (Exception ex)
        {
            ServerStatus.Text = $"Could not start on port {_settings.Port}: {Inner(ex).Message}";
        }
        UpdateServerStatus();
    }

    private static Exception Inner(Exception ex) => ex.InnerException is { } i ? Inner(i) : ex;

    private void UpdateServerStatus()
    {
        ServerButton.Content = _server.IsRunning ? "Stop" : "Start";
        PortBox.IsEnabled = LanBox.IsEnabled = !_server.IsRunning;
        if (!_server.IsRunning)
        {
            if (ServerStatus.Text is not { } t || !t.StartsWith("Could not")) ServerStatus.Text = "Stopped.";
            UrlsBox.Text = "";
            return;
        }

        var showing = _server.Showing?.ToString() ?? "nothing";
        ServerStatus.Text = $"Running on port {_server.Port}{(_server.Lan ? " (also on the network)" : " (this computer only)")}. Showing: {showing}.";
        var lines = new List<string>();
        foreach (var url in _server.BaseUrls())
        {
            lines.Add($"{url}/intro");
            lines.Add($"{url}/outro");
            lines.Add($"{url}/overlay");
        }
        UrlsBox.Text = string.Join("\n", lines);
    }

    private async Task OpenUrlAsync(string path)
    {
        if (!_server.IsRunning)
        {
            ServerStatus.Text = "Start the server first.";
            return;
        }
        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher != null) await launcher.LaunchUriAsync(new Uri(_server.LocalUrl + path));
    }

    private async void OpenControl_Click(object? sender, RoutedEventArgs e) => await OpenUrlAsync("/");

    private async void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher != null) await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(AppPaths.WebDir));
    }

    private async void OpenSounds_Click(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Templates.SoundsFolder);
        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher != null) await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(Templates.SoundsFolder));
    }

    private void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        ReadControls();
        FillTemplateLists();
        ApplySettings();
    }

    // ---------- Preview / show ----------

    private async Task PreviewAsync(PageKind kind, string? template = null)
    {
        ApplySettings();
        var t = template != null ? "&template=" + Uri.EscapeDataString(template) : "";
        await OpenUrlAsync($"/{kind.ToString().ToLowerInvariant()}?preview=1{t}");
    }

    private async void PreviewIntro_Click(object? sender, RoutedEventArgs e) => await PreviewAsync(PageKind.Intro);
    private async void PreviewOutro_Click(object? sender, RoutedEventArgs e) => await PreviewAsync(PageKind.Outro);
    private async void PreviewOverlay_Click(object? sender, RoutedEventArgs e) => await PreviewAsync(PageKind.Overlay);

    private async void PreviewBullet_Click(object? sender, RoutedEventArgs e)
    {
        ApplySettings();
        await OpenUrlAsync("/overlay?preview=1&bullet=1");
    }

    private void ShowNow(PageKind kind)
    {
        if (!_server.IsRunning)
        {
            ServerStatus.Text = "Start the server first.";
            return;
        }
        ApplySettings();
        _server.Show(kind);
    }

    private void ShowIntro_Click(object? sender, RoutedEventArgs e) => ShowNow(PageKind.Intro);
    private void ShowOutro_Click(object? sender, RoutedEventArgs e) => ShowNow(PageKind.Outro);
    private void HideAll_Click(object? sender, RoutedEventArgs e) => _server.Hide();

    // ---------- Template editor ----------

    private void EditIntro_Click(object? sender, RoutedEventArgs e) => Edit(PageKind.Intro, IntroTemplateBox);
    private void EditOutro_Click(object? sender, RoutedEventArgs e) => Edit(PageKind.Outro, OutroTemplateBox);
    private void EditOverlay_Click(object? sender, RoutedEventArgs e) => Edit(PageKind.Overlay, OverlayTemplateBox);

    private void Edit(PageKind kind, ComboBox box)
    {
        var name = box.SelectedItem as string ?? "standard.html";
        var path = Templates.PathOf(kind, name);
        if (path == null)
        {
            EditorStatus.Text = $"{name} was not found in {Templates.Folder(kind)}.";
            return;
        }
        try
        {
            EditorBox.Text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Could not read the file: " + ex.Message;
            return;
        }
        _editKind = kind;
        _editName = name;
        EditorTitle.Text = $"{kind.ToString().ToLowerInvariant()}/{name}";
        EditorStatus.Text = path;
        SaveButton.IsEnabled = PreviewEditedButton.IsEnabled = ReloadButton.IsEnabled =
            RestoreButton.IsEnabled = SaveAsButton.IsEnabled = true;
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_editKind is not { } kind) return;
        try
        {
            File.WriteAllText(Path.Combine(Templates.Folder(kind), _editName), EditorBox.Text ?? "");
            EditorStatus.Text = $"Saved {_editName} {DateTime.Now:HH:mm:ss}.";
            ApplySettings();
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Could not save: " + ex.Message;
        }
    }

    private void SaveAs_Click(object? sender, RoutedEventArgs e)
    {
        if (_editKind is not { } kind) return;
        var name = Templates.SafeName(SaveAsNameBox.Text ?? "");
        var path = Path.Combine(Templates.Folder(kind), name);
        if (File.Exists(path))
        {
            EditorStatus.Text = $"{name} already exists – pick another name (or open it and use Save).";
            return;
        }
        try
        {
            File.WriteAllText(path, EditorBox.Text ?? "");
        }
        catch (Exception ex)
        {
            EditorStatus.Text = "Could not save: " + ex.Message;
            return;
        }

        // Use the new template for this page
        ReadControls();
        switch (kind)
        {
            case PageKind.Intro: _settings.IntroTemplate = name; break;
            case PageKind.Outro: _settings.OutroTemplate = name; break;
            default: _settings.OverlayTemplate = name; break;
        }
        FillTemplateLists();
        ApplySettings();

        _editName = name;
        EditorTitle.Text = $"{kind.ToString().ToLowerInvariant()}/{name}";
        SaveAsNameBox.Text = "";
        EditorStatus.Text = $"Saved as {name} and selected for the {kind.ToString().ToLowerInvariant()}.";
    }

    private void Reload_Click(object? sender, RoutedEventArgs e)
    {
        if (_editKind is not { } kind) return;
        var path = Templates.PathOf(kind, _editName);
        if (path == null) return;
        EditorBox.Text = File.ReadAllText(path);
        EditorStatus.Text = $"Reloaded {_editName}.";
    }

    private void Restore_Click(object? sender, RoutedEventArgs e)
    {
        if (_editKind is not { } kind) return;

        // Two clicks, so standard.html is not overwritten by accident
        if (DateTime.Now > _restoreArmedUntil)
        {
            _restoreArmedUntil = DateTime.Now.AddSeconds(4);
            EditorStatus.Text = $"Click again within 4 s to overwrite {kind.ToString().ToLowerInvariant()}/standard.html with the original.";
            return;
        }
        _restoreArmedUntil = DateTime.MinValue;

        if (!Templates.RestoreStandard(kind))
        {
            EditorStatus.Text = "The original standard.html was not found next to the app (Web folder).";
            return;
        }
        if (_editName.Equals("standard.html", StringComparison.OrdinalIgnoreCase))
            EditorBox.Text = File.ReadAllText(Path.Combine(Templates.Folder(kind), "standard.html"));
        EditorStatus.Text = $"{kind.ToString().ToLowerInvariant()}/standard.html restored.";
        ApplySettings();
    }

    private async void PreviewEdited_Click(object? sender, RoutedEventArgs e)
    {
        if (_editKind is not { } kind) return;
        await PreviewAsync(kind, _editName);
    }
}

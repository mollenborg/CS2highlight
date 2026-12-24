using Avalonia;
using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace CS2highlight;

public partial class MainWindow : Window
{
    private DemoData? _data;
    private ExportResult? _lastExport;
    private readonly ObservableCollection<SelectablePlayer> _players = new();
    private readonly ObservableCollection<Highlight> _highlights = new();

    public MainWindow()
    {
        InitializeComponent();
        PlayersList.ItemsSource = _players;
        HighlightsList.ItemsSource = _highlights;
        CsgoFolderBox.Text = Cs2Exporter.GuessCsgoFolder();
        CameraFolderBox.Text = Path.Combine(AppContext.BaseDirectory, "Cameras");

        UiSettings.Load(this);
        RestoreColumnWidths();

        Opened += (_, _) => FitToScreenHeight();

        var closingDone = false;
        Closing += async (_, e) =>
        {
            if (closingDone) return;
            e.Cancel = true;
            closingDone = true;
            UiSettings.Save(this);
            SaveColumnWidths();
            try { await WebPanel.ShutdownAsync(); }
            finally { Close(); }
        };
    }

    /// <summary>Makes the window as tall as the screen's working area (minus the title bar) and moves it to the top.</summary>
    private void FitToScreenHeight()
    {
        if (Screens.ScreenFromVisual(this) is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var frame = FrameSize is { } f ? Math.Max(0, f.Height - ClientSize.Height) : 0;
        Height = Math.Max(MinHeight, area.Height / scale - frame);
        Position = new PixelPoint(Position.X, area.Y);
    }

    private const string ColumnsKey = "MainColumns";

    /// <summary>Widths of the players and settings columns (the splitters), e.g. "300;380".</summary>
    private void SaveColumnWidths()
    {
        var c = MainColumns.ColumnDefinitions;
        UiSettings.SetValue(ColumnsKey, FormattableString.Invariant($"{c[0].ActualWidth:0};{c[2].ActualWidth:0}"));
    }

    private void RestoreColumnWidths()
    {
        var parts = UiSettings.GetValue(ColumnsKey)?.Split(';');
        if (parts is not { Length: 2 }) return;
        var c = MainColumns.ColumnDefinitions;
        for (var i = 0; i < 2; i++)
        {
            if (double.TryParse(parts[i], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var w) && w >= 100 && w <= 1200)
                c[i * 2].Width = new GridLength(w);
        }
    }

    private List<string> FocusKeys() => _players.Where(p => p.IsSelected).Select(p => p.Player.Key).ToList();

    private async void OpenDemo_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose CS2 demo",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("CS2 demo") { Patterns = ["*.dem"] }],
            SuggestedStartLocation = await DemoStartFolder()
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path == null) return;
        if (Path.GetDirectoryName(path) is { Length: > 0 } dir) UiSettings.SetValue(DemoFolderKey, dir);

        SetBusy(true, $"Analyzing {Path.GetFileName(path)}…");
        _players.Clear();
        _highlights.Clear();
        _data = null;

        try
        {
            _data = await Task.Run(() => DemoAnalyzer.AnalyzeAsync(path));

            // Space data built from many demos, if there is a file for the map
            var spacePath = Path.Combine(AppContext.BaseDirectory, "Maps", SpaceMap.FileNameFor(_data.MapName));
            if (_data.Space.TryMergeFile(spacePath)) _data.SpaceFile = Path.GetFileName(spacePath);
        }
        catch (Exception ex)
        {
            SetBusy(false, "Could not read the demo: " + ex.Message);
            return;
        }

        foreach (var p in _data.Players.Values
                     .Where(p => p.Team != Team.None)
                     .OrderBy(p => p.Team)
                     .ThenByDescending(p => p.Kills))
        {
            var sp = new SelectablePlayer { Player = p };
            // The web pages show the focus players (intro) and mark them in the scoreboard (outro)
            sp.PropertyChanged += (_, _) => WebPanel.SetFocusPlayers(FocusKeys());
            _players.Add(sp);
        }
        WebPanel.SetDemo(_data, FocusKeys());

        SetBusy(false, $"{_data.MapName} · {_data.Rounds.Count} rounds · {_data.Kills.Count} kills. Select players and press 'Find highlights'.");
        FindButton.IsEnabled = true;
    }

    private const string DemoFolderKey = "DemoFolder";

    /// <summary>
    /// Where the demo dialog opens: the folder of the last opened demo, otherwise CS2's own replays folder
    /// (…/game/csgo/replays, where CS2 saves downloaded demos), otherwise the csgo folder.
    /// </summary>
    private async Task<IStorageFolder?> DemoStartFolder()
    {
        var csgo = CsgoFolderBox.Text?.Trim() ?? "";
        string?[] candidates =
        [
            UiSettings.GetValue(DemoFolderKey),
            csgo.Length > 0 ? Path.Combine(csgo, "replays") : null,
            csgo.Length > 0 ? csgo : null
        ];
        foreach (var c in candidates)
        {
            if (string.IsNullOrEmpty(c) || !Directory.Exists(c)) continue;
            try
            {
                if (await StorageProvider.TryGetFolderFromPathAsync(c) is { } folder) return folder;
            }
            catch
            {
                // not usable as a start folder; try the next one
            }
        }
        return null;
    }

    private async void Find_Click(object? sender, RoutedEventArgs e)
    {
        if (_data == null) return;

        var keys = _players.Where(p => p.IsSelected).Select(p => p.Player.Key).ToList();
        if (keys.Count == 0)
        {
            StatusText.Text = "Select at least one player.";
            return;
        }

        var options = new HighlightOptions
        {
            MultiKills = MultiKillBox.IsChecked == true,
            MinMultiKill = (int)(MinMultiKillBox.Value ?? 3),
            MaxMultiKillGapSeconds = (double)(MaxGapBox.Value ?? 10),
            Clutches = ClutchBox.IsChecked == true,
            MinClutchEnemies = (int)(MinClutchBox.Value ?? 2),
            IncludeLostClutches = LostClutchBox.IsChecked == true,
            SpecialKills = SpecialBox.IsChecked == true,
            AwpHeadshot = AwpHsBox.IsChecked == true,
            AwpNoscope = AwpNoscopeBox.IsChecked == true,
            ScoutHeadshot = ScoutHsBox.IsChecked == true,
            AwpOther = AwpOtherBox.IsChecked == true,
            ScoutNoscope = ScoutNoscopeBox.IsChecked == true,
            ScoutOther = ScoutOtherBox.IsChecked == true,
            LowHpKills = LowHpBox.IsChecked == true,
            LowHpMax = (int)(LowHpMaxBox.Value ?? 1),
            TeamKills = TeamKillBox.IsChecked == true,
            TeamDamage = TeamDamageBox.IsChecked == true,
            TeamDamageGrenades = TeamDamageGrenadeBox.IsChecked == true,
            TeamDamageKnife = TeamDamageKnifeBox.IsChecked == true,
            TeamDamageShots = TeamDamageShotsBox.IsChecked == true,
            TeamDamageMinHp = (int)(TeamDamageMinBox.Value ?? 10),
            DualGrenadeClips = DualGrenadeBox.IsChecked == true,
            GrenadeDamage = GrenadeDamageBox.IsChecked == true,
            GrenadeDamageEnemies = GrenadeDamageEnemyBox.IsChecked == true,
            GrenadeDamageTeammates = GrenadeDamageMateBox.IsChecked == true,
            GrenadeDamageMinHp = (int)(GrenadeDamageMinBox.Value ?? 30),
            BombPlants = BombPlantBox.IsChecked == true,
            BombExplosions = BombExplodeBox.IsChecked == true,
            Defuses = DefuseBox.IsChecked == true,
            PlantDenied = PlantDeniedBox.IsChecked == true,
            DefuseDenied = DefuseDeniedBox.IsChecked == true,
            FailOwnDeath = FailOwnDeathBox.IsChecked == true,
            FailTeamFlash = FailTeamFlashBox.IsChecked == true,
            FailSelfFlash = FailSelfFlashBox.IsChecked == true,
            FailKnife = FailKnifeBox.IsChecked == true,
            FailKnifed = FailKnifedBox.IsChecked == true,
            FailFall = FailFallBox.IsChecked == true,
            Massacres = MassacreBox.IsChecked == true,
            MassacreMinDeaths = (int)(MassacreMinBox.Value ?? 3),
            MassacreSeconds = (double)(MassacreSecBox.Value ?? 6),
            LeadInSeconds = (double)(LeadBox.Value ?? 5),
            TailSeconds = (double)(TailBox.Value ?? 3)
        };

        UiSettings.Save(this);

        // Checking cameras through every clip takes a moment, so it runs in the background
        var data = _data;
        var status = StatusText.Text ?? "";
        var choices = ReadCameraChoices();
        SetBusy(true, "Finding highlights and cameras…");
        FindButton.IsEnabled = false;
        List<Highlight> found;
        try
        {
            string cameraText;
            (found, cameraText) = await Task.Run(() =>
            {
                var list = HighlightFinder.Find(data, keys, options);
                return (list, CameraAssigner.Assign(data, list, choices));
            });
            CameraStatus.Text = cameraText;
            status = $"{found.Count} clips found.";
        }
        catch (Exception ex)
        {
            status = "Could not find highlights: " + ex.Message;
            return;
        }
        finally
        {
            SetBusy(false, status);
            FindButton.IsEnabled = true;
        }

        _highlights.Clear();
        foreach (var h in found)
        {
            h.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(Highlight.IsSelected) or nameof(Highlight.SelectedView)) UpdateVideoLength();
            };
            _highlights.Add(h);
        }

        UpdateVideoLength();
        ExportButton.IsEnabled = _highlights.Count > 0;
    }

    /// <summary>Recording is resumed this long into each clip in auto-play (the auto-play window's default).</summary>
    private const double ResumeAfterSeconds = AutoPlayTiming.ResumeAfter;

    /// <summary>
    /// Expected length of the finished video from the ticked clips, as auto-play records it: each clip from when
    /// the recording is resumed to its end, plus the intro and outro pages if they are on in the Web tab.
    /// </summary>
    private void UpdateVideoLength()
    {
        var selected = _highlights.Where(h => h.IsSelected).ToList();
        var clips = selected.Sum(h => h.FilmSeconds);
        var web = OverlayServer.Shared.Settings;
        var intro = web.IntroInAutoPlay ? web.IntroSeconds : 0;
        var outro = web.OutroInAutoPlay ? web.OutroSeconds : 0;
        var total = TimeSpan.FromSeconds(Math.Round(clips + intro + outro));

        var extras = string.Join(" + ", new[]
        {
            intro > 0 ? $"intro {intro:0} s" : null,
            outro > 0 ? $"outro {outro:0} s" : null
        }.Where(s => s != null));
        HighlightHeader.Text =
            $"Highlights ({_highlights.Count} clips, {selected.Count} chosen)  ·  video ≈ {(int)total.TotalMinutes}:{total.Seconds:00}";
        ToolTip.SetTip(HighlightHeader,
            $"Chosen clips {TimeSpan.FromSeconds(Math.Round(clips)):m\\:ss}" +
            (extras.Length > 0 ? $" + {extras}" : "") +
            $". Each clip counts from when auto-play resumes the recording ({ResumeAfterSeconds:0.0} s in).");
    }

    private List<CameraSpot> LoadCameras(out string path)
    {
        path = "";
        if (_data == null) return [];
        var (cameras, p) = Cameras.Load(CameraFolderBox.Text?.Trim() ?? "", _data.MapName);
        path = p;
        return cameras;
    }

    private CameraChoices ReadCameraChoices()
    {
        var cameras = new List<CameraSpot>();
        var note = "no camera file";
        try
        {
            cameras = LoadCameras(out var path);
            if (cameras.Count > 0) note = $"{cameras.Count} cameras from {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            note = "could not read the camera file: " + ex.Message;
        }
        return new CameraChoices(cameras, note, UseCamerasBox.IsChecked == true, CutsBox.IsChecked == true,
            (float)(CameraShiftBox.Value ?? 30) / 100f, (float)(CameraViewBox.Value ?? 40));
    }

    private void AllCamera_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var h in _highlights)
        {
            var cam = h.ViewOptions.FirstOrDefault(v => v.Kind == ViewKind.Camera);
            if (cam != null) h.SelectedView = cam;
        }
    }

    private void AllFirstPerson_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var h in _highlights) h.SelectedView = h.ViewOptions[0];
    }

    private async void BrowseCameras_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose the folder with cam_<map>.cfg",
            AllowMultiple = false
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path != null) CameraFolderBox.Text = path;
    }

    private void SelectAll_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var h in _highlights) h.IsSelected = true;
        UpdateVideoLength();
    }

    private void SelectNone_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var h in _highlights) h.IsSelected = false;
        UpdateVideoLength();
    }

    private async void BrowseCsgo_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose .../Counter-Strike Global Offensive/game/csgo",
            AllowMultiple = false
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path != null) CsgoFolderBox.Text = path;
    }

    private void Export_Click(object? sender, RoutedEventArgs e)
    {
        if (_data == null) return;

        try
        {
            var selected = _highlights.Where(h => h.IsSelected).ToList();

            // Intro: spawn camera at the start of the first round, aimed at the team's players
            CameraShot? intro = null;
            var introTick = 0;
            var introLabel = "";
            var introSeconds = 10.0;
            var warning = "";
            if (IntroSpawnBox.IsChecked == true)
            {
                var team = IntroCtBox.IsChecked == true ? Team.CT : Team.T;
                var round1 = _data.Rounds.FirstOrDefault();
                var spot = Cameras.FindSpawn(LoadCameras(out _), team);
                var center = team == Team.T ? round1?.SpawnCenterT : round1?.SpawnCenterCT;

                if (round1 == null || spot == null || center == null)
                {
                    warning = $" (no intro: no {team} spawn camera found in the camera file)";
                }
                else
                {
                    intro = Cameras.FixedOrAim(spot, center.Value);
                    introTick = round1.FreezeStartTick > 0
                        ? round1.FreezeStartTick + DemoAnalyzer.TickRate / 2
                        : Math.Max(0, round1.StartTick - 10 * DemoAnalyzer.TickRate);
                    introLabel = $"{spot.Name} - round {round1.Number}";
                    // Until 2 s after freeze time ends
                    introSeconds = (round1.StartTick - introTick) / (double)DemoAnalyzer.TickRate + 2;
                }
            }

            var result = Cs2Exporter.Export(_data, selected, new ExportOptions
            {
                CsgoFolder = CsgoFolderBox.Text?.Trim() ?? "",
                CopyDemo = CopyDemoBox.IsChecked == true,
                CleanHud = CleanHudBox.IsChecked == true,
                HideDemoUi = HideDemoUiBox.IsChecked == true,
                XRay = XRayBox.IsChecked == true,
                FlashOpacity = FlashDimBox.IsChecked == true ? (double)(FlashDimPercentBox.Value ?? 20) / 100 : null,
                ChaseCam = ChaseBox.IsChecked == true,
                ChaseSpecMode = (int)(ChaseModeBox.Value ?? 2),
                IntroCamera = intro,
                IntroTick = introTick,
                IntroLabel = introLabel,
                IntroSeconds = introSeconds,
                OwnFpsMax = selected.Any(h => h.SelectedView.Kind == ViewKind.Bullet) ? FrameLimit.Own(CsgoFolderBox.Text?.Trim() ?? "") : "400"
            });

            _lastExport = result;
            AutoPlayButton.IsEnabled = true;
            InstructionsBox.Text = result.Instructions;
            InstructionsBox.IsVisible = true;
            StatusText.Text = $"Exported {selected.Count} clips{(intro != null ? " + spawn intro" : "")}.{warning}";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Export failed: " + ex.Message;
        }
    }

    private void AutoPlay_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastExport == null) return;
        var csgo = CsgoFolderBox.Text?.Trim() ?? "";
        new AutoPlayWindow(_lastExport.Entries, Cs2Exporter.ConsoleLogCandidates(csgo).ToArray(), FocusKeys()).Show(this);
    }

    /// <summary>Auto-play a playlist cfg from disk; no demo needs to be open here.</summary>
    private async void LoadPlaylist_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var csgo = CsgoFolderBox.Text?.Trim() ?? "";
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose playlist",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("CS2 playlist") { Patterns = ["*.cfg"] }],
                SuggestedStartLocation = Directory.Exists(Path.Combine(csgo, "cfg"))
                    ? await StorageProvider.TryGetFolderFromPathAsync(Path.Combine(csgo, "cfg"))
                    : null
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return;

            var entries = PlaylistFile.Load(path);
            new AutoPlayWindow(entries, Cs2Exporter.ConsoleLogCandidates(csgo).ToArray(), [],
                Path.GetFileNameWithoutExtension(path)).Show(this);
            StatusText.Text = $"Loaded {entries.Count} steps from {Path.GetFileName(path)}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not load the playlist: " + ex.Message;
        }
    }

    private void SetBusy(bool busy, string status)
    {
        Busy.IsVisible = busy;
        OpenButton.IsEnabled = !busy;
        StatusText.Text = status;
    }
}

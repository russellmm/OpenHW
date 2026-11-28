using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using OpenHW.Hardware;
using OpenHW.App.Alerts;
using OpenHW.App.HardwareCheck;
using OpenHW.App.Power;
using OpenHW.App.Sensors;
using OpenHW.App.Settings;
using OpenHW.App.SensorWindow;
using OpenHW.App.Tray;
using OpenHW.App.Widget;

namespace OpenHW.App;

public sealed class App : Application
{
    private readonly SensorHub _hub = new();
    private readonly PowerModeController _power = new(new CpuFrequencyLimits());
    private MainWindow? _window;
    private CpuFrequencyWindow? _cpuFrequency;
    private PowerLimitsWindow? _powerLimits;
    private GpuLendingWindow? _gpuLending;
    // Lending the card: the user's own services are paused by this app; it finishes the job when the card comes back,
    // whether or not the GPU Lending window is open (it checks only while a lend is recorded).
    private readonly LendCoordinator _lend = new();
    private readonly DispatcherTimer _lendFollow = new() { Interval = TimeSpan.FromSeconds(5) };
    // A new app opening the lent card: one notification offering to hide it, close & reopen it, or leave it.
    private CardHolderWatch? _holderWatch;
    private readonly DispatcherTimer _holderTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly HelperGpuPowerLimits _gpuPower = new(); // read by the helper: the app never opens a card
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly List<(TraySensor Config, ITrayIcon Icon)> _trayIcons = [];
    private List<TrayMenuItem> _trayMenu = [];
    private SettingsWindow? _settingsWindow;
    private SensorSettingsWindow? _sensorSettingsWindow;
    private TrayIconsWindow? _trayIconsWindow;
    private WidgetIconsWindow? _widgetIconsWindow;
    private SensorWidget? _widget;
    private LayoutWindow? _layoutWindow;
    private readonly Dictionary<string, SensorGraphWindow> _graphs = new(StringComparer.Ordinal);
    private readonly AlertMonitor _alerts = new(AlertStore.Load());
    private readonly IDesktopNotifier _notifier = OperatingSystem.IsWindows() ? new WindowsNotifier() : new DesktopNotifier();
    private readonly System.Diagnostics.Stopwatch _alertClock = System.Diagnostics.Stopwatch.StartNew();
    private AlertsWindow? _alertsWindow;
    private readonly Dictionary<string, AlertDialog> _alertDialogs = new(StringComparer.Ordinal);
    private volatile SensorLogger? _logger;
    private string[] _loggedIds = [];
    private Timer? _poll;
    private int _sampling; // 1 while a poll is running: a slow driver read must not stack polls up
    private int _polls;
    private volatile bool _exiting;
    private readonly List<System.Runtime.InteropServices.PosixSignalRegistration> _signals = [];

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // Windows: every OpenHW window (any Window subclass) gets the program icon in its title bar and the taskbar.
        if (OperatingSystem.IsWindows())
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://openhw/Assets/openhw.ico"));
            Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.Is<Window>(x))
            {
                Setters = { new Avalonia.Styling.Setter(Window.IconProperty, new WindowIcon(stream)) },
            });
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            // Closing the window keeps the tray icons running, as HWiNFO does; Exit in the tray menu quits.
            lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ApplyReading(); // readers and averaging before the first sample
            _hub.Sample();
            _logger?.Append(DateTime.Now, id => _hub.Get(id).Current);
            CheckAlerts(); // first discovery + sample before the window builds its tree
            _window = new MainWindow(_hub, _power, new WindowCommands(ShowCpuFrequency, ShowPowerLimits, ShowSettings, () => lifetime.Shutdown())
            {
                TrayStateOf = TrayStateOf, AddToTray = AddToTray, RemoveFromTray = RemoveFromTray, ShowGraph = ShowGraph,
                WidgetStateOf = WidgetStateOf, AddToWidget = AddToWidget, RemoveFromWidget = RemoveFromWidget, ShowWidgetIcons = ShowWidgetIcons,
                ShowTrayIcons = ShowTrayIcons, ShowSensorSettings = ShowSensorSettings, ShowGpuLending = OperatingSystem.IsLinux() ? ShowGpuLending : null, ShowFanControl = ShowFanControl, ShowHardwareCheck = ShowHardwareCheck, ShowBmcLog = ShowBmcLog, ShowBiosSettings = ShowBiosSettings, ShowBiosSetup = ShowBiosSetup, ShowAlerts = ShowAlerts, AlertSettings = ShowAlertSettings, ShowLayout = ShowLayout,
                Alerting = () => _alerts.AlertingSensors,
                IsLogging = () => _logger is not null, StartLogging = () => _ = StartLoggingAsync(), StopLogging = StopLogging,
            }) { PauseWhenHidden = _settings.PauseWhenHidden };
            _window.ApplyDisplay(_settings);
            RemapRenumbered(); // before the tray icons are built
            if (!Program.StartInTray) _window.Show(); // started at login with --tray: icons only until asked
            StartWidget(); // the desktop widget shows with --tray too: it's part of the desktop, like the icons
            if (Program.Instance is { } instance) instance.ShowRequested += () => Dispatcher.UIThread.Post(ShowWindow);

            lifetime.Exit += (_, _) =>
            {
                _exiting = true; // work already posted to the UI thread (power, tray updates) finds nothing to do
                _window?.SaveWindowState();
                WindowPlaces.Flush();
                _poll?.Dispose();
                _fans.ReleaseAll(); // OpenHW-driven fans back to their BMC curves (the helper's lease would do it in 15 s)
                foreach (var (_, icon) in _trayIcons) icon.Dispose();
                _widget?.Close();
                _logger?.Dispose();
                _notifier.Dispose();
                Program.Instance?.Dispose();
                _power.Dispose();
                _hub.Dispose();
                CloseAvaloniaDBus();
            };
            // `pkill openhw`, a logout or a systemd stop sends SIGTERM: run the same exit as the tray's Exit, so the
            // fans OpenHW drives go back at once instead of after the helper's 15 s lease (which also kept a new
            // instance's sets refused as "controlled by another client" meanwhile). If the UI thread is stuck, the
            // fans are released from here and the process ends after 5 s anyway.
            foreach (var signal in new[] { System.Runtime.InteropServices.PosixSignal.SIGTERM, System.Runtime.InteropServices.PosixSignal.SIGINT })
                _signals.Add(System.Runtime.InteropServices.PosixSignalRegistration.Create(signal, context =>
                {
                    context.Cancel = true;
                    Console.Error.WriteLine($"openhw: {context.Signal}: exiting");
                    Dispatcher.UIThread.Post(() => lifetime.Shutdown());
                    _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ =>
                    {
                        _fans.ReleaseAll();
                        Environment.Exit(143);
                    }, TaskScheduler.Default);
                }));

            if (OperatingSystem.IsLinux()) StartLinuxServices();

            _power.Changed += () => Dispatcher.UIThread.Post(PowerChanged);
            SensorCustomizations.Current.Changed += () => Dispatcher.UIThread.Post(UpdateTray); // a rename shows in the tray menus
            _alerts.Store.Changed += () => Dispatcher.UIThread.Post(UpdateTray); // re-pins the watched sensors
            if (OperatingSystem.IsLinux()) _ = _power.StartAsync(); // power profiles and CPU caps: Linux only

            _hub.InventoryChanged += () => Dispatcher.UIThread.Post(() => { RemapRenumbered(); _window?.RebuildTree(); });
            var period = TimeSpan.FromSeconds(_settings.PollSeconds); // 2 s by default, HWiNFO's polling period
            _poll = new Timer(_ => Poll(), null, period, period);
            BuildTrayMenu(lifetime);
            _ = RebuildTrayAsync();
            _hardwareCheckTimer.Tick += (_, _) => { _hardwareCheckTimer.Stop(); _ = StartupHardwareCheckAsync(); };
            _hardwareCheckTimer.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// GPU Lending's watchers, unchanged from before the Windows port: Linux only (the Windows build leaves GPU Lending
    /// out, docs/windows-port.md).
    /// </summary>
    private void StartLinuxServices()
    {
        {
            _lendFollow.Tick += (_, _) =>
            {
                if (_lend.Current is null) return;
                _ = Task.Run(() =>
                {
                    try { if (GpuWire.Decode<LendStatus>(HelperClient.Request("lendstatus", receiveTimeoutMs: 8000, maxReplyBytes: GpuWire.MaxReplyBytes)) is { } s) _lend.Follow(s); }
                    catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or System.Text.Json.JsonException or FormatException) { }
                });
            };
            _lendFollow.Start();
            _holderWatch = new CardHolderWatch(line => HelperClient.Request(line, receiveTimeoutMs: 8000, maxReplyBytes: GpuWire.MaxReplyBytes),
                _settings, new HolderNotifications(this));
            _holderTimer.Tick += (_, _) => { var watch = _holderWatch; _ = Task.Run(() => watch?.Check()); };
            _holderTimer.Start();
        }
    }

    /// <summary>
    /// After a boot that numbered the hwmon chips differently, points every saved choice — tray icons, alerts, names,
    /// hidden/logged sensors, layout, collapsed groups — at the same sensor's current id.
    /// </summary>
    private void RemapRenumbered()
    {
        if (_exiting) return;
        var renumbering = new HwmonRenumbering(_hub.Inventory);
        SensorCustomizations.Current.Remap(renumbering);
        _alerts.Store.Remap(renumbering);
        _window?.Remap(renumbering);
        if (!_settings.Remap(renumbering)) return;
        _settings.Save();
        if (_trayIcons.Count > 0) _ = RebuildTrayAsync();
    }

    private void BuildTrayMenu(IClassicDesktopStyleApplicationLifetime lifetime)
    {
        // power-profiles-daemon offers these three; ones it doesn't list on this machine stay hidden.
        var modes = new[] { "power-saver", "balanced", "performance" }.Select(profile =>
            new TrayMenuItem(PowerModeController.Label(profile), () => _ = _power.SetProfileAsync(profile))
            {
                Checked = () => _power.ActiveProfile == profile,
                Visible = () => _power.Profiles.Contains(profile),
            });
        _trayMenu =
        [
            new("Show Sensors", () => Dispatcher.UIThread.Post(ShowWindow)),
            TrayMenuItem.Separator,
            .. modes,
            new("", () => _ = _power.RestoreCapsAsync())
            {
                DynamicLabel = () => $"Remove unexpected CPU cap ({PowerModeController.Ghz(_power.UnexpectedCapKHz ?? 0)})",
                Visible = () => _power.UnexpectedCapKHz is not null,
            },
            // CPU caps and GPU Lending are Linux only (not part of the Windows port).
            new("CPU Frequency…", () => Dispatcher.UIThread.Post(ShowCpuFrequency)) { Visible = OperatingSystem.IsLinux },
            new("Power Limits…", () => Dispatcher.UIThread.Post(ShowPowerLimits)),
            new("Fan Control…", () => Dispatcher.UIThread.Post(ShowFanControl)),
            new("GPU Lending…", () => Dispatcher.UIThread.Post(ShowGpuLending)) { Visible = OperatingSystem.IsLinux },
            TrayMenuItem.Separator,
            new("Tray Icons…", () => Dispatcher.UIThread.Post(ShowTrayIcons)),
            new("Widget Icons…", () => Dispatcher.UIThread.Post(ShowWidgetIcons)),
            new("", () => Dispatcher.UIThread.Post(ToggleWidget))
            {
                DynamicLabel = () => _widgetShown ? "Hide Widget" : "Show Widget",
                Visible = () => _settings.WidgetIcons.Count > 0,
            },
            new("Settings…", () => Dispatcher.UIThread.Post(ShowSettings)),
            new("Exit", () => Dispatcher.UIThread.Post(() => lifetime.Shutdown())),
        ];
    }

    /// <summary>One icon per configured tray sensor, in order. Each has its own bus connection and the same menu.</summary>
    private int _trayGeneration; // a newer rebuild abandons an older one still registering icons

    /// <summary>
    /// One icon per configured tray sensor, the first in the list leftmost. GNOME's AppIndicators extension inserts
    /// each new icon at the same panel position, left of the ones before it, so icons are registered last-first, one
    /// at a time with a pause for the panel to place each. Each has its own bus connection and menu.
    /// </summary>
    private async Task RebuildTrayAsync()
    {
        var generation = ++_trayGeneration;
        if (OperatingSystem.IsWindows()) { RebuildWindowsTray(); return; }
        foreach (var (_, icon) in _trayIcons) icon.Dispose();
        _trayIcons.Clear();
        for (var index = _settings.TrayIcons.Count - 1; index >= 0; index--)
        {
            var config = _settings.TrayIcons[index];
            try
            {
                IReadOnlyList<TrayMenuItem> menu = [.. SensorInfoItems(config), TrayMenuItem.Separator, .. IconItems(config), TrayMenuItem.Separator, .. _trayMenu];
                ITrayIcon icon = await StatusNotifierItem.CreateAsync($"openhw-tray-{index}", "OpenHW", menu); // Windows: RebuildWindowsTray
                if (generation != _trayGeneration)
                {
                    icon.Dispose();
                    return;
                }
                icon.Activated += () => Dispatcher.UIThread.Post(ToggleWindow);
                icon.WatcherReturned += () => Dispatcher.UIThread.Post(() => _ = ReregisterTrayAsync());
                _trayIcons.Insert(0, (config, icon));
                UpdateTray(); // draw it now, not after the rest
                await Task.Delay(TrayPlacementPause);
                if (generation != _trayGeneration) return;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"openhw: tray unavailable ({ex.Message})");
                break;
            }
        }
        UpdateTray();
    }

    /// <summary>
    /// Windows: Explorer places the icons and remembers where the user dragged each one by its uID, so each icon's uID
    /// comes from its sensor, and icons that are still configured are kept as they are (deleting and adding one again
    /// would lose its place); only removed ones go and new ones come.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void RebuildWindowsTray()
    {
        var existing = _trayIcons.Where(t => t.Icon is Win32TrayIcon).ToDictionary(t => ((Win32TrayIcon)t.Icon).Id, t => (Win32TrayIcon)t.Icon);
        var taken = new HashSet<uint>();
        var next = new List<(TraySensor, ITrayIcon)>();
        var copies = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var config in _settings.TrayIcons)
        {
            var copy = copies[config.SensorId] = copies.GetValueOrDefault(config.SensorId) + 1; // the same sensor twice: 2nd copy
            var id = Win32TrayIcon.IdFor(config.SensorId + "#" + copy.ToString(System.Globalization.CultureInfo.InvariantCulture), taken);
            taken.Add(id);
            IReadOnlyList<TrayMenuItem> menu = [.. SensorInfoItems(config), TrayMenuItem.Separator, .. IconItems(config), TrayMenuItem.Separator, .. _trayMenu];
            if (existing.Remove(id, out var kept)) { kept.SetMenu(menu); next.Add((config, kept)); continue; }
            var icon = Win32TrayIcon.Create(id, menu);
            icon.Activated += () => Dispatcher.UIThread.Post(ToggleWindow);
            next.Add((config, icon));
        }
        foreach (var gone in existing.Values) gone.Dispose();
        _trayIcons.Clear();
        _trayIcons.AddRange(next);
        UpdateTray();
    }

    private static readonly TimeSpan TrayPlacementPause = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan TrayReregisterPause = TimeSpan.FromMilliseconds(150);
    private int _reregisterGeneration;

    /// <summary>
    /// The tray host came back (a screen unlock turns GNOME's AppIndicator extension back on): every icon hears it at
    /// once, so wait for the burst to settle, then register them again last-first with a short pause, which keeps
    /// their order in the panel. All within ~1.3 s: two seconds after it comes back the extension scans the bus and
    /// adds items it finds without a service name, which breaks its RegisteredStatusNotifierItems list.
    /// </summary>
    private async Task ReregisterTrayAsync()
    {
        var generation = ++_reregisterGeneration;
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        if (generation != _reregisterGeneration || _exiting) return;
        var trayGeneration = _trayGeneration;
        foreach (var (_, icon) in _trayIcons.AsEnumerable().Reverse().ToList())
        {
            await icon.RegisterAgainAsync();
            await Task.Delay(TrayReregisterPause);
            if (generation != _reregisterGeneration || trayGeneration != _trayGeneration || _exiting) return;
        }
    }

    private TrayState TrayStateOf(string sensorId)
    {
        if (_settings.TrayIcons.Any(t => ResolveTrayId(t) == sensorId)) return new TrayState(true, false, null);
        var item = _hub.Inventory.FirstOrDefault(i => i.Id == sensorId);
        if (item?.Unit == "flag") return new TrayState(false, false, "Yes/No readings can't be shown as a tray value");
        return new TrayState(false, true, null);
    }

    // Same rules as Settings → Tray icons: the next colour not in use, saved and applied at once.
    private void AddToTray(string sensorId)
    {
        if (!TrayStateOf(sensorId).CanAdd) return;
        var used = _settings.TrayIcons.Select(t => t.Colour).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var colour = AppSettings.Colours.Select(c => c.Hex).FirstOrDefault(h => !used.Contains(h)) ?? AppSettings.Colours[0].Hex;
        _settings.TrayIcons.Add(new TraySensor { SensorId = sensorId, Colour = colour });
        _settings.Save();
        ApplySettings();
        _trayIconsWindow?.RefreshTrayRows();
    }

    private TrayState WidgetStateOf(string sensorId)
    {
        if (_settings.WidgetIcons.Any(t => ResolveWidgetId(t) == sensorId)) return new TrayState(true, false, null);
        var item = _hub.Inventory.FirstOrDefault(i => i.Id == sensorId);
        if (item?.Unit == "flag") return new TrayState(false, false, "Yes/No readings can't be shown as a widget value");
        return new TrayState(false, true, null);
    }

    // As in File → Widget Icons: the next colour not in use; the widget is shown if it was hidden.
    private void AddToWidget(string sensorId)
    {
        if (!WidgetStateOf(sensorId).CanAdd) return;
        _settings.WidgetIcons.Add(new WidgetSensor { SensorId = sensorId, Colour = WidgetIconsWindow.NextColour(_settings.WidgetIcons.Select(t => t.Colour)) });
        _settings.WidgetVisible = true;
        _settings.Save();
        ApplyWidget();
    }

    private void RemoveFromWidget(string sensorId)
    {
        if (_settings.WidgetIcons.RemoveAll(t => ResolveWidgetId(t) == sensorId) == 0) return;
        _settings.Save();
        ApplyWidget();
    }

    private string? ResolveWidgetId(WidgetSensor config) =>
        config.SensorId == AppSettings.CpuTemperature ? _hub.CpuTemperatureId() : config.SensorId;

    /// <summary>Creates, shows, restyles or hides the desktop widget to match the settings, and fills it.</summary>
    private void ApplyWidget()
    {
        if (_exiting) return;
        if (!_settings.WidgetVisible || _settings.WidgetIcons.Count == 0)
        {
            _widget?.Hide();
            UpdateTray(); // un-pins the widget's sensors
            return;
        }
        if (_widget is null)
        {
            WidgetLog.Write($"create ({_settings.WidgetIcons.Count} tiles)");
            var widget = _widget = new SensorWidget(_settings, new WidgetActions(ShowWindow, ShowWidgetIcons, HideWidget));
            // The tray menu's label is read on the D-Bus thread, where the window can't be asked: keep a copy.
            widget.PropertyChanged += (_, e) =>
            {
                if (e.Property != Visual.IsVisibleProperty) return;
                _widgetShown = widget.IsVisible;
                WidgetLog.Write(widget.IsVisible ? "visible" : "hidden");
            };
            // Destroyed by something other than OpenHW's exit: make a new one (a few times a run at most).
            widget.Closed += (_, _) =>
            {
                if (_widget == widget) _widget = null;
                _widgetShown = false;
                if (!_exiting && _widgetRecreations++ < 3) Dispatcher.UIThread.Post(() => ShowWidgetIfWanted("window destroyed"));
            };
        }
        else _widget.ApplySettings();
        if (!_widget.IsVisible) _widget.ShowAtSavedPlace();
        UpdateTray(); // pins the widget's sensors and fills its tiles
    }

    private int _widgetRecreations;

    /// <summary>How long OpenHW waits at login (<c>--tray</c>) before showing the widget.</summary>
    internal static readonly TimeSpan WidgetLoginDelay = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Shows the widget at start, as settings.json says (WidgetVisible). Started at login (<c>--tray</c>), it waits
    /// <see cref="WidgetLoginDelay"/> first: after a reboot, the widget created the moment OpenHW started at login was
    /// missing (1.1.1), while the displays and GPU drivers were still coming up. When monitors are added, removed or
    /// changed later, a widget that should be showing is shown again. There is no polling.
    /// </summary>
    private void StartWidget()
    {
        WidgetLog.Write($"OpenHW {typeof(App).Assembly.GetName().Version} started{(Program.StartInTray ? " --tray" : "")}; " +
                        $"widget {(_settings.WidgetVisible ? "on" : "off")}, {_settings.WidgetIcons.Count} tiles");
        if (_window?.Screens is { } screens) screens.Changed += (_, _) => Dispatcher.UIThread.Post(() => ShowWidgetIfWanted("displays changed"));
        if (!Program.StartInTray)
        {
            ApplyWidget();
            return;
        }
        WidgetLog.Write($"login start: showing the widget in {WidgetLoginDelay.TotalSeconds:0} s");
        DispatcherTimer.RunOnce(() => ShowWidgetIfWanted("login delay over"), WidgetLoginDelay);
    }

    /// <summary>Shows the widget if settings.json says it should be on screen and it isn't (and wasn't closed this run).</summary>
    private void ShowWidgetIfWanted(string why)
    {
        if (_exiting || !_settings.WidgetVisible || _settings.WidgetIcons.Count == 0) return;
        if (_widget is { IsVisible: true } or { HiddenForRun: true }) return;
        WidgetLog.Write($"{why}: {(_widget is null ? "creating" : "showing")} the widget");
        try { ApplyWidget(); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            WidgetLog.Write($"could not show it: {ex.GetType().Name}: {ex.Message}");
            _widget = null; // a fresh window next poll
        }
    }

    private void HideWidget()
    {
        _settings.WidgetVisible = false;
        _settings.Save();
        ApplyWidget();
    }

    private volatile bool _widgetShown;

    // Follows what's on screen: a widget closed by Alt+F4 is hidden but still set to show, so "Show Widget" brings it back.
    private void ToggleWidget()
    {
        if (_widget is { IsVisible: true })
        {
            HideWidget();
            return;
        }
        _settings.WidgetVisible = true;
        _settings.Save();
        ApplyWidget();
    }

    private void ShowWidgetIcons()
    {
        if (_widgetIconsWindow is null) WindowPlaces.Track(_widgetIconsWindow = new WidgetIconsWindow(_settings, _hub, ApplyWidget), "widget-icons");
        _widgetIconsWindow.Show();
        _widgetIconsWindow.Activate();
    }

    /// <summary>The widget's tiles for this poll: whole numbers with the sensor's unit ("45°C", "312 W"), its name below.</summary>
    private void UpdateWidget(IReadOnlyDictionary<string, HardwareItem> items)
    {
        if (_widget is not { IsVisible: true }) return;
        var tiles = _settings.WidgetIcons.Select(config =>
        {
            var id = ResolveWidgetId(config);
            var item = id is null ? null : items.GetValueOrDefault(id);
            if (item is null) return new WidgetTile("—", config.Label ?? "Not present", config.Colour, $"{config.SensorId}: not present now");
            var stats = _hub.Get(item.Id);
            var value = stats.Current is { } v ? SensorPresentation.Scale(item, v) : (double?)null;
            var name = SensorPresentation.DisplayName(item);
            string F(double? x) => x is { } y ? SensorPresentation.Format(item, SensorPresentation.Scale(item, y)) : "–";
            var tip = $"{name}: {F(stats.Current)}\nMin {F(stats.Minimum)}  ·  Max {F(stats.Maximum)}  ·  Avg {F(stats.Average)}";
            return new WidgetTile(WidgetText(value, SensorPresentation.DisplayUnit(item)), config.Label ?? name, config.Colour, tip);
        }).ToList();
        _widget.Update(tiles);
    }

    /// <summary>
    /// A widget value, as OpenFan's overlay showed it: whole numbers for W, °C (any temperature), RPM and %, one decimal
    /// at most otherwise ("45 °C", "312 W", "1.2 V"); "—" with no reading, never a made-up zero.
    /// </summary>
    internal static string WidgetText(double? value, string unit)
    {
        if (value is not { } v || !double.IsFinite(v)) return "—";
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var whole = Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", c);
        if (unit == "pstate") return "P" + whole;
        if (unit == "lanes") return "x" + whole;
        var num = unit is "W" or "RPM" or "%" || unit.StartsWith('°') ? whole : Math.Round(v, 1, MidpointRounding.AwayFromZero).ToString("0.#", c);
        return unit.Length == 0 ? num : $"{num} {unit}";
    }

    private void RemoveFromTray(string sensorId)
    {
        if (_settings.TrayIcons.RemoveAll(t => ResolveTrayId(t) == sensorId) == 0) return;
        _settings.Save();
        ApplySettings();
        _trayIconsWindow?.RefreshTrayRows();
    }

    // Sensor Settings: which readers run, how Average is taken, and whether saved window places are checked.
    private void ApplyReading()
    {
        _hub.SetReaders(_settings.ReadNvidia, _settings.ReadSmbus, _settings.ReadSmart);
        Sensors.SensorHub.VrPageSelect = _settings.VrPageSelect;
        _hub.SetAverageSamples(_settings.AverageSamples);
        WindowPlaces.Validate = _settings.ValidateWindowPositions;
    }

    // Sensor Settings → Tray Icon → Remove All Items From Tray.
    private void ClearTray()
    {
        if (_settings.TrayIcons.Count == 0) return;
        _settings.TrayIcons.Clear();
        _settings.Save();
        ApplySettings();
        _trayIconsWindow?.RefreshTrayRows();
    }

    // Sensor Settings → Tray Icon → Background: the same as the icon's Color menu.
    private void SetTrayColourOf(string sensorId, string hex)
    {
        if (_settings.TrayIcons.FirstOrDefault(t => ResolveTrayId(t) == sensorId) is { } config) SetTrayColour(config, hex);
    }

    /// <summary>Settings changed: poll interval and tray icons take effect now.</summary>
    private void ApplySettings()
    {
        var period = TimeSpan.FromSeconds(_settings.PollSeconds);
        _poll?.Change(period, period);
        ApplyReading();
        if (_window is not null)
        {
            _window.PauseWhenHidden = _settings.PauseWhenHidden;
            _window.ApplyDisplay(_settings);
        }
        _ = RebuildTrayAsync();
        ApplyWidget();
    }

    // Runs on a timer thread: hardware reads stay off the UI thread; only the repaint is posted to it.
    private void Poll()
    {
        if (Interlocked.Exchange(ref _sampling, 1) == 1) return;
        try
        {
            _hub.Sample();
            _logger?.Append(DateTime.Now, id => _hub.Get(id).Current);
            CheckAlerts();
            if (_fans.Store.Assignments.Count > 0) _fans.Tick(id => _hub.Get(id).Current);
            // Another tool (or the power menu while OpenHW was closed) can change the ceilings; re-check every 10 s.
            if (++_polls % 5 == 0)
            {
                var before = (_power.UnexpectedCapKHz, _power.Cpu.LowestMaxKHz);
                _power.Refresh();
                if (before != (_power.UnexpectedCapKHz, _power.Cpu.LowestMaxKHz)) Dispatcher.UIThread.Post(PowerChanged);
            }
        }
        finally
        {
            Volatile.Write(ref _sampling, 0);
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (_window is { IsVisible: true }) _window.RefreshValues();
            foreach (var graph in _graphs.Values) graph.Refresh();
            _alertsWindow?.Refresh();
            foreach (var dialog in _alertDialogs.Values) dialog.Refresh();
            UpdateTray();
        });
    }

    private string? ResolveTrayId(TraySensor config) =>
        config.SensorId == AppSettings.CpuTemperature ? _hub.CpuTemperatureId() : config.SensorId;

    private const int InfoLines = 8;

    // Each icon's info lines, computed once per poll on the UI thread and read by the menu on the D-Bus thread:
    // replaced whole, never mutated.
    private volatile IReadOnlyDictionary<TraySensor, TrayInfo> _trayInfo = new Dictionary<TraySensor, TrayInfo>();

    /// <summary>The menu's lines (the explanation wrapped to menu width), and the same text for the tooltip, whose
    /// host wraps it (OpenHW's hover extension on GNOME), so there the explanation is one paragraph and never cut.</summary>
    private sealed record TrayInfo(IReadOnlyList<string> Lines, string Tooltip);

    private IReadOnlyList<string> CachedInfo(TraySensor config) =>
        _trayInfo.TryGetValue(config, out var info) ? info.Lines : [];

    // The first lines of each icon's own menu describe its sensor. GNOME's tray extension never shows tooltips, so
    // this is where the expanded information can be seen there; the same text is the tooltip on hosts that show one.
    private IEnumerable<TrayMenuItem> SensorInfoItems(TraySensor config) =>
        Enumerable.Range(0, InfoLines).Select(i => new TrayMenuItem("", null)
        {
            Enabled = false,
            DynamicLabel = () => CachedInfo(config).ElementAtOrDefault(i) ?? "",
            Visible = () => i < CachedInfo(config).Count,
        });

    // This icon's own settings, in its own menu: take it off the tray, or give it another tile colour. Menu events
    // arrive on the D-Bus thread of the icon being changed, so the work is posted to the UI thread.
    private IEnumerable<TrayMenuItem> IconItems(TraySensor config) =>
    [
        new("Move left", () => Dispatcher.UIThread.Post(() => MoveTrayIcon(config, -1)))
        {
            Visible = () => !OperatingSystem.IsWindows() && _settings.TrayIcons.IndexOf(config) > 0, // Windows: drag the icon
        },
        new("Move right", () => Dispatcher.UIThread.Post(() => MoveTrayIcon(config, 1)))
        {
            Visible = () => !OperatingSystem.IsWindows() && _settings.TrayIcons.IndexOf(config) is var i && i >= 0 && i < _settings.TrayIcons.Count - 1,
        },
        new("Remove from tray", () => Dispatcher.UIThread.Post(() => RemoveTrayIcon(config))),
        new("Color", null)
        {
            Children =
            [
                // The presets, then the user's custom colors by hex code (Settings → Custom colors).
                .. _settings.AllColours().Select(c => new TrayMenuItem(c.Label, () => Dispatcher.UIThread.Post(() => SetTrayColour(config, c.Hex)))
                {
                    Checked = () => config.Colour.Equals(c.Hex, StringComparison.OrdinalIgnoreCase),
                }),
                // A color no longer in either list (removed from the custom list) still shows, ticked.
                new TrayMenuItem("", null)
                {
                    DynamicLabel = () => $"Custom ({config.Colour.ToUpperInvariant()})",
                    Checked = () => true,
                    Visible = () => !_settings.AllColours().Any(c => c.Hex.Equals(config.Colour, StringComparison.OrdinalIgnoreCase)),
                },
                new("Custom color…", () => Dispatcher.UIThread.Post(ShowTrayIcons)),
            ],
        },
    ];

    private void MoveTrayIcon(TraySensor config, int by)
    {
        var icons = _settings.TrayIcons;
        var index = icons.IndexOf(config);
        if (index < 0 || index + by < 0 || index + by >= icons.Count) return;
        (icons[index], icons[index + by]) = (icons[index + by], icons[index]);
        _settings.Save();
        ApplySettings(); // re-registers the icons in the new order
        _trayIconsWindow?.RefreshTrayRows();
    }

    private void RemoveTrayIcon(TraySensor config)
    {
        if (!_settings.TrayIcons.Remove(config)) return;
        _settings.Save();
        ApplySettings();
        _trayIconsWindow?.RefreshTrayRows();
        if (_settings.TrayIcons.Count == 0) ShowWindow(); // with no icons left, the window is the only way back in
    }

    private void SetTrayColour(TraySensor config, string hex)
    {
        config.Colour = hex;
        _settings.Save();
        UpdateTray(); // repaints the tile
        foreach (var (c, icon) in _trayIcons)
            if (c == config) icon.RefreshMenu(); // moves the tick in its Color submenu (the menu has just closed)
        _trayIconsWindow?.RefreshTrayRows();
    }

    /// <summary>Name and reading, min/max/average, the device it belongs to, then what it measures (wrapped).</summary>
    private TrayInfo SensorInfo(TraySensor config, IReadOnlyList<SensorGroupView> groups)
    {
        var id = ResolveTrayId(config);
        var item = id is null ? null : _hub.Inventory.FirstOrDefault(i => i.Id == id);
        if (item is null) return new(["Sensor not present now"], "");
        var name = SensorPresentation.DisplayName(item);
        var stats = _hub.Get(item.Id);
        string F(double? v) => v is { } x ? SensorPresentation.Format(item, SensorPresentation.Scale(item, x)) : "–";
        var lines = new List<string>
        {
            $"{name}: {F(stats.Current)}",
            $"Min {F(stats.Minimum)}  ·  Max {F(stats.Maximum)}  ·  Avg {F(stats.Average)}",
        };
        var group = groups.FirstOrDefault(g => Flatten(g.Sensors).Any(v => v.Id == item.Id))?.Title;
        if (group is not null) lines.Add(group);
        var explanation = SensorExplanations.Explain(item, SensorPresentation.BuiltInName(item));
        var tooltip = string.Join("\n", explanation.Length > 0 ? lines.Skip(1).Append(explanation) : lines.Skip(1));
        if (explanation.Length > 0) lines.AddRange(SensorPresentation.Wrap(explanation, 52).Split('\n'));
        return new(lines.Take(InfoLines).ToList(), tooltip);
    }

    private static IEnumerable<SensorView> Flatten(IEnumerable<SensorView> views) =>
        views.SelectMany(v => Flatten(v.Children).Prepend(v));

    private void UpdateTray()
    {
        if (_exiting) return;
        var widgetIds = _settings.WidgetVisible ? _settings.WidgetIcons.Select(ResolveWidgetId).OfType<string>() : [];
        var ids = _settings.TrayIcons.Select(ResolveTrayId).OfType<string>().Concat(widgetIds).Concat(_graphs.Keys).Concat(_loggedIds)
            .Concat(_alerts.WatchedSensors).Concat(FanCurveSensorIds()).Concat(_fanControl?.LiveSensorIds() ?? []).ToArray();
        _hub.SetPinned(ids); // tray, graphed, logged and alerted sensors stay live even inside a collapsed group
        var items = _hub.Inventory.ToDictionary(i => i.Id, StringComparer.Ordinal);
        UpdateWidget(items);
        var groups = _trayIcons.Count == 0 ? [] : SensorPresentation.Build(_hub.Inventory, _hub.Children, _hub.Machine);
        var before = _trayInfo;
        _trayInfo = _trayIcons.ToDictionary(t => t.Config, t => SensorInfo(t.Config, groups));
        foreach (var (config, icon) in _trayIcons)
        {
            var id = ResolveTrayId(config);
            var item = id is null ? null : items.GetValueOrDefault(id);
            var value = item is null ? null : _hub.Get(item.Id).Current is { } v ? SensorPresentation.Scale(item, v) : (double?)null;
            var info = CachedInfo(config);
            var unit = item is null || value is null || !_settings.TrayUnits ? "" : TrayUnit(SensorPresentation.DisplayUnit(item));
            var digits = TrayText(value) + (unit == "°" ? "°" : "");
            var small = unit == "°" ? "" : unit;
            string tile = "";
            if (_settings.TrayLargeTiles && !OperatingSystem.IsWindows()) // GNOME's wide SVG tiles; Windows trays are square
                try { tile = TrayTileSvg.Write(TileKey(config), digits, small, config.Colour); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { tile = ""; } // falls back to the square pixmaps
            var pixmaps = OperatingSystem.IsWindows()
                ? TrayIconRenderer.Render(digits, config.Colour, small, [Win32TrayIcon.IconSize]) // the one size the taskbar draws
                : TrayIconRenderer.Render(digits, config.Colour, small);
            icon.Update(pixmaps, "OpenHW · " + info[0], _trayInfo[config].Tooltip, tile);
            // The info lines are the menu's first items (ids 1..InfoLines). Same number of lines: update their labels in
            // place, so a menu or submenu the user has open stays open; a different number: rebuild the layout.
            var old = before.TryGetValue(config, out var o) ? o.Lines : [];
            if (old.Count != info.Count) icon.RefreshMenu();
            else if (!old.SequenceEqual(info)) icon.RefreshMenuItems(Enumerable.Range(1, InfoLines));
        }
        if (_settings.TrayLargeTiles && !OperatingSystem.IsWindows()) TrayTileSvg.Prune(_trayIcons.Select(t => TileKey(t.Config)));
    }

    /// <summary>A tray icon's tile-file key: stable for as long as the icon exists (its settings object), whatever the order.</summary>
    private static string TileKey(TraySensor config) =>
        config.SensorId + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(config).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// What a tray tile shows after the digits: "°" for any temperature (drawn full size, "32°"), the one-letter units
    /// W, V, A and % (drawn small, "55W"), and nothing for the rest — MHz, RPM, MB, MB/s… are long, and their values are
    /// already shortened ("4.5k"), where "kMB" would mislead. Follows the unit shown in the window, custom ones included.
    /// </summary>
    internal static string TrayUnit(string unit) => unit switch
    {
        _ when unit.StartsWith('°') => "°",
        "W" or "V" or "A" or "%" => unit,
        _ => "",
    };

    /// <summary>A value short enough for a 16 px tile, whole numbers only: 45, 250, 4500, 13k.</summary>
    internal static string TrayText(double? value)
    {
        if (value is not { } v || !double.IsFinite(v)) return "--";
        // Whole numbers only (owner, 0.39.3): "9.12 W" → "9", up to 9999; then thousands, "13k".
        var a = Math.Abs(v);
        return a >= 9999.5 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(v / 1000, MidpointRounding.AwayFromZero):0}k")
            : Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void PowerChanged()
    {
        if (_exiting) return;
        _window?.RefreshPower();
        _cpuFrequency?.RefreshFromController();
        foreach (var (_, icon) in _trayIcons) icon.RefreshMenu();
    }

    /// <summary>
    /// File → Start Logging: asks where to save (suggesting ~/Documents/OpenHW/openhw-date-time.csv; the default is used
    /// if no file dialog is available), then logs every monitored, logged sensor in window order each poll.
    /// </summary>
    private async Task StartLoggingAsync()
    {
        if (_logger is not null || _window is null) return;
        if (SensorLogger.ColumnsFor(_hub).Count == 0)
        {
            await InfoDialog.ShowAsync(_window, "Nothing to log",
                "No sensors are set to be logged. Right-click each sensor you want in the log and choose " +
                "Enable Logging, then File → Start Logging again. (Logging is opt-in so logs stay small.)");
            return;
        }
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } docs
            ? docs : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenHW");
        Directory.CreateDirectory(folder);
        var name = $"openhw-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
        string? path;
        try
        {
            var file = await _window.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = "Log sensors to CSV", SuggestedFileName = name, DefaultExtension = "csv",
                SuggestedStartLocation = await _window.StorageProvider.TryGetFolderFromPathAsync(new Uri(folder)),
                FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType("CSV") { Patterns = ["*.csv"] }],
            });
            if (file is null) return; // cancelled
            path = Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) ?? Path.Combine(folder, name);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            path = Path.Combine(folder, name); // no dialog on this desktop: use the default
        }

        var columns = SensorLogger.ColumnsFor(_hub);
        try
        {
            _logger = new SensorLogger(path, columns);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"openhw: could not start logging ({ex.Message})");
            return;
        }
        _loggedIds = columns.Select(c => c.Id).ToArray();
        UpdateTray(); // pins the logged sensors
        _window.SetLogging(path);
    }

    private void StopLogging()
    {
        var logger = _logger;
        _logger = null;
        logger?.Dispose();
        _loggedIds = [];
        UpdateTray();
        _window?.SetLogging(null);
    }

    // Runs on the poll thread after each sample: fired and cleared alerts become desktop notifications.
    private void CheckAlerts()
    {
        var items = _hub.Inventory.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var events = _alerts.Evaluate(_alertClock.Elapsed.TotalSeconds,
            id => AlertMonitor.DisplayValue(_hub, items.GetValueOrDefault(id)),
            id => items.TryGetValue(id, out var item) ? (SensorPresentation.DisplayName(item), SensorPresentation.DisplayUnit(item)) : (id, ""));
        foreach (var e in events)
            _ = e.Firing
                ? _notifier.NotifyAsync(e.Rule.Id, $"⚠ {e.SensorName}: {e.Value}", $"Alert: {e.Description}.", critical: true)
                : _notifier.NotifyAsync(e.Rule.Id, $"✓ {e.SensorName}: {e.Value}", $"Back to normal (alert: {e.Description}).", critical: false);
    }

    private void ShowAlerts()
    {
        if (_alertsWindow is null) WindowPlaces.Track(_alertsWindow = new AlertsWindow(_alerts, _hub, ShowAlertSettings), "alerts");
        _alertsWindow.Show();
        _alertsWindow.Activate();
    }

    // One Alert Settings window per sensor; asking again brings it forward.
    private void ShowAlertSettings(string sensorId)
    {
        if (!_alertDialogs.TryGetValue(sensorId, out var dialog))
        {
            if (_hub.Inventory.FirstOrDefault(i => i.Id == sensorId) is not { } item) return;
            dialog = new AlertDialog(_alerts, _hub, item);
            WindowPlaces.Track(dialog, "alert-settings");
            dialog.Closed += (_, _) => _alertDialogs.Remove(sensorId);
            _alertDialogs[sensorId] = dialog;
        }
        dialog.Show();
        dialog.Activate();
    }

    // One graph window per sensor; asking again brings it forward. Its sensor is pinned (kept live) while it's open.
    private void ShowGraph(string sensorId)
    {
        if (!_graphs.TryGetValue(sensorId, out var graph))
        {
            if (_hub.Inventory.FirstOrDefault(i => i.Id == sensorId) is not { } item) return;
            graph = new SensorGraphWindow(_hub, item);
            WindowPlaces.Track(graph, "graph:" + sensorId);
            graph.Closed += (_, _) =>
            {
                _graphs.Remove(sensorId);
                UpdateTray(); // re-pins without it
            };
            _graphs[sensorId] = graph;
            UpdateTray();
        }
        graph.Show();
        graph.Activate();
    }

    private void ShowSettings()
    {
        if (_settingsWindow is null) WindowPlaces.Track(_settingsWindow = new SettingsWindow(_settings, ApplySettings, ShowTrayIcons, Restart), "settings");
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    // The footer gear. A new dialog each time, so Cancel leaves nothing behind (it saves nothing yet anyway).
    private void ShowSensorSettings()
    {
        if (_sensorSettingsWindow is null)
        {
            var actions = new SensorSettingsActions(ApplySettings, TrayStateOf, AddToTray, RemoveFromTray, ClearTray, SetTrayColourOf);
            WindowPlaces.Track(_sensorSettingsWindow = new SensorSettingsWindow(_hub, _settings, _alerts.Store, actions), "sensor-settings");
            _sensorSettingsWindow.Closed += (_, _) => _sensorSettingsWindow = null;
        }
        _sensorSettingsWindow.Show();
        _sensorSettingsWindow.Activate();
    }

    /// <summary>
    /// Avalonia's own session-bus connection (its settings-portal watcher subscribes from the UI thread, so it reports
    /// back through the UI thread) is never closed by Avalonia. When it drops after the UI thread has stopped, that
    /// report throws on a pool thread and kills the process mid-exit (seen on Exit from the tray menu; it also beat
    /// Restart now). Closed here, on the UI thread while it still runs, the report happens inline.
    /// Internal field of Avalonia.FreeDesktop 11.3.x; if it isn't there, nothing happens (tools/tray-exit-test checks).
    /// </summary>
    internal static void CloseAvaloniaDBus()
    {
        var helper = Type.GetType("Avalonia.FreeDesktop.DBusHelper, Avalonia.FreeDesktop");
        var field = helper?.GetField("s_defaultConntection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        if (field?.GetValue(null) is not IDisposable connection) return;
        try { connection.Dispose(); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException) { }
        field.SetValue(null, null);
    }

    // Settings → Restart now (window scale): a normal exit, then Program.Main starts OpenHW again.
    private void Restart()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        Program.RestartRequested = true;
        lifetime.Shutdown();
    }

    private void ShowTrayIcons()
    {
        if (_trayIconsWindow is null) WindowPlaces.Track(_trayIconsWindow = new TrayIconsWindow(_settings, _hub, ApplySettings), "tray-icons");
        _trayIconsWindow.Show();
        _trayIconsWindow.Activate();
    }

    private void ShowLayout(string? sensorId)
    {
        if (_layoutWindow is null) WindowPlaces.Track(_layoutWindow = new LayoutWindow(_hub), "layout");
        _layoutWindow.ShowFor(sensorId);
    }

    // CardHolderWatch's notifications go through the alerts' notifier; answers come back on D-Bus threads.
    private sealed class HolderNotifications(App app) : CardHolderWatch.INotify
    {
        public void Ask(string key, string summary, string body, IReadOnlyList<(string Key, string Label)> actions, Action<string> answer) =>
            _ = app._notifier.NotifyAsync(key, summary, body, critical: false, actions,
                choice => Dispatcher.UIThread.Post(() => answer(choice)));
        public void Save() => app._settings.Save();
        public void OpenPage() => Dispatcher.UIThread.Post(app.ShowGpuLending);
    }

    // ── BMC status & event log ───────────────────────────────────────────────────────────────────────────────

    private HardwareCheck.BmcLogWindow? _bmcLog;
    private HardwareCheck.BiosSettingsWindow? _biosSettings;

    private Bios.BiosWindow? _biosSetup;

    /// <summary>File → BIOS Setup…: the BIOS screen with this machine's settings (read from its UEFI variables).</summary>
    private void ShowBiosSetup()
    {
        if (_biosSetup is null)
        {
            if (Bios.BiosData.Latest() is not { } data)
            {
                Console.Error.WriteLine("openhw: no BIOS data (Bios/Data/bios-*.json) next to the app");
                return;
            }
            var state = Bios.BiosModel.DefaultStateDir;
            Bios.BiosModel model;
            if (OperatingSystem.IsWindows())
            {
                // Windows: the variables come from the OpenHW Helper service (SeSystemEnvironmentPrivilege), read-only.
                var machine = new OpenHW.Hardware.Windows.HelperFirmwareVariables();
                var available = machine.Available;
                var platform = File.Exists(Path.Combine(state, "platform.json"))
                    ? Bios.BiosModel.LoadPlatform(state)
                    : Bios.BiosPlatform.ProbeWindows(Bios.BiosModel.LoadPlatform(state), available ? machine : null);
                model = new Bios.BiosModel(Bios.BiosData.Load(data), available ? machine : null, state, platform);
            }
            else
            {
                var machine = new LinuxFirmwareVariables();
                var platform = File.Exists(Path.Combine(state, "platform.json"))
                    ? Bios.BiosModel.LoadPlatform(state)
                    : Bios.BiosPlatform.Probe(Bios.BiosModel.LoadPlatform(state), machine);
                model = new Bios.BiosModel(Bios.BiosData.Load(data), machine.Available ? machine : null, state, platform);
            }
            WindowPlaces.Track(_biosSetup = new Bios.BiosWindow(model, id => _hub.Get(id).Current), "bios-setup");
            _biosSetup.Closed += (_, _) => _biosSetup = null;
        }
        _biosSetup.Show();
        _biosSetup.Activate();
    }

    private void ShowBiosSettings()
    {
        if (_biosSettings is null)
        {
            WindowPlaces.Track(_biosSettings = new HardwareCheck.BiosSettingsWindow(), "bios-settings");
            _biosSettings.Closed += (_, _) => _biosSettings = null;
        }
        _biosSettings.Show();
        _biosSettings.Activate();
    }

    // What the BMC publishes over Redfish, for Hardware Check (BIOS settings changed, the host interface left open).
    // Read off the UI thread at the start-up check and whenever Hardware Check opens; null until read (or unreadable).
    private volatile BiosSettingsReply? _bios;
    private volatile BmcAccessReply? _bmcAccess;

    private void ReadBmcInfo()
    {
        if (BmcInfo.BiosSettings() is ({ } bios, _)) _bios = bios;
        if (BmcInfo.Access() is ({ } access, _)) _bmcAccess = access;
    }

    private void ShowBmcLog()
    {
        if (_bmcLog is null)
        {
            WindowPlaces.Track(_bmcLog = new HardwareCheck.BmcLogWindow(), "bmc-log");
            _bmcLog.Closed += (_, _) => _bmcLog = null;
        }
        else _bmcLog.Refresh();
        _bmcLog.Show();
        _bmcLog.Activate();
    }

    // ── Hardware Check ───────────────────────────────────────────────────────────────────────────────────────

    // Long enough for the BMC's first answer (its sensor list takes a while over KCS) and a few inventory refreshes.
    private readonly DispatcherTimer _hardwareCheckTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private HardwareCheckWindow? _hardwareCheck;
    private bool _gpuLent;

    private void ShowHardwareCheck()
    {
        if (_hardwareCheck is null)
        {
            WindowPlaces.Track(_hardwareCheck = new HardwareCheckWindow(new HardwareCheckActions(this)), "hardware-check");
            _hardwareCheck.Closed += (_, _) =>
            {
                _hardwareCheck = null;
                // Closing the window = seen: it won't open by itself again until something new needs attention.
                _settings.HardwareCheckSeen = new HardwareCheckActions(this).Build().Signature;
                _settings.Save();
            };
        }
        else _hardwareCheck.Refresh();
        _hardwareCheck.Show();
        _hardwareCheck.Activate();
        // Fresh BMC answers (the owner may just have locked the host interface down): refresh the window when they're in.
        _ = Task.Run(() =>
        {
            ReadBmcInfo();
            Dispatcher.UIThread.Post(() => _hardwareCheck?.Refresh());
        });
    }

    /// <summary>
    /// Once per start: compare the hardware with what OpenHW saved last time. Opens Hardware Check when something new
    /// needs a look (a changed part, saved settings pointing at missing sensors, a broken setup) — not again for what
    /// the user already closed it on; otherwise just keeps the snapshot current. Skipped while a card is lent (its sensors are away, not gone).
    /// </summary>
    private async Task StartupHardwareCheckAsync()
    {
        _gpuLent = await Task.Run(() =>
        {
            ReadBmcInfo();
            try { return GpuWire.Decode<LendStatus>(HelperClient.Request("lendstatus", receiveTimeoutMs: 8000, maxReplyBytes: GpuWire.MaxReplyBytes))?.Lent ?? false; }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or System.Text.Json.JsonException or FormatException) { return false; }
        });
        if (_exiting) return;
        var model = new HardwareCheckActions(this).Build();
        // No changes: keep the snapshot current (it also takes the BIOS settings' first baseline), even if a warning opens the check.
        if (model.Changes.Count == 0) model.Now.Save();
        if (model.NeedsAttention && !_gpuLent && model.Signature != _settings.HardwareCheckSeen) ShowHardwareCheck();
    }

    private sealed class HardwareCheckActions(App app) : IHardwareCheckActions
    {
        public IReadOnlyList<HardwareItem> Inventory => app._hub.Inventory;
        public SensorPresentation.MachineInfo Machine => app._hub.Machine;

        public HardwareCheckModel Build()
        {
            var inventory = app._hub.Inventory;
            var before = HardwareSnapshot.Load();
            return HardwareCheckModel.Build(app._hub, before, app._settings, app._alerts.Store, app._gpuLent, app._bios, app._bmcAccess);
        }

        public void Move(StaleReference stale, string newId) =>
            Apply(new SensorIdMap(new Dictionary<string, string> { [stale.Id] = newId }));

        public void Remove(StaleReference stale)
        {
            SensorCustomizations.Current.Forget(stale.Id);
            if (app._alerts.Store.Snapshot().Any(r => r.SensorId == stale.Id))
                app._alerts.Store.Update(() => app._alerts.Store.Rules.RemoveAll(r => r.SensorId == stale.Id));
            if (app._settings.TrayIcons.RemoveAll(t => t.SensorId == stale.Id) > 0)
            {
                app._settings.Save();
                _ = app.RebuildTrayAsync();
            }
            app._window?.RebuildTree();
        }

        private void Apply(ISensorIdMap map)
        {
            SensorCustomizations.Current.Remap(map);
            app._alerts.Store.Remap(map);
            app._window?.Remap(map);
            if (app._settings.Remap(map))
            {
                app._settings.Save();
                _ = app.RebuildTrayAsync();
            }
            app._window?.RebuildTree();
        }

        public void Accept() => Build().Now.Save();

        public void ShowGpuLending() => app.ShowGpuLending();

        public void ShowPowerLimits() => app.ShowPowerLimits();
    }

    private FanControlWindow? _fanControl;
    private readonly FanCurveRunner _fans = new(new FanClient(), FanCurveStore.Load());

    /// <summary>Sensors OpenHW-driven fans read: kept live even inside a collapsed group.</summary>
    private IEnumerable<string> FanCurveSensorIds()
    {
        var library = _fans.Store.Library;
        return _fans.Store.Assignments.Values.Where(library.ContainsKey).SelectMany(id => FanCurveMath.Sensors(library[id], library));
    }

    private void ShowFanControl()
    {
        if (_fanControl is null)
        {
            WindowPlaces.Track(_fanControl = new FanControlWindow(_hub, runner: _fans), "fan-control");
            _fanControl.Closed += (_, _) => _fanControl = null;
        }
        _fanControl.Show();
        _fanControl.Activate();
    }

    private void ShowGpuLending()
    {
        if (_gpuLending is null) WindowPlaces.Track(_gpuLending = new GpuLendingWindow(lending: _lend, settings: _settings), "gpu-lending");
        _gpuLending.Show();
        _gpuLending.Activate();
    }

    private WindowsPowerLimitsWindow? _windowsPowerLimits;

    private void ShowPowerLimits()
    {
        if (OperatingSystem.IsWindows())
        {
            if (_windowsPowerLimits is null) WindowPlaces.Track(_windowsPowerLimits = new WindowsPowerLimitsWindow(_gpuPower), "power-limits");
            _windowsPowerLimits.Show();
            _windowsPowerLimits.Activate();
            return;
        }
        if (_powerLimits is null) WindowPlaces.Track(_powerLimits = new PowerLimitsWindow(_gpuPower, new CpuPowerLimits()), "power-limits");
        _powerLimits.Show();
        _powerLimits.Activate();
    }

    private void ShowCpuFrequency()
    {
        if (_cpuFrequency is null) WindowPlaces.Track(_cpuFrequency = new CpuFrequencyWindow(_power), "cpu-frequency");
        _cpuFrequency.Show();
        _cpuFrequency.Activate();
    }

    private void ShowWindow()
    {
        if (_window is null) return;
        _window.RefreshValues(); // hidden windows skip repaints; catch up before showing
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void ToggleWindow()
    {
        if (_window is { IsVisible: true }) _window.Hide();
        else ShowWindow();
    }
}

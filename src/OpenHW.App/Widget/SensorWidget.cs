using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenHW.App.Settings;
using OpenHW.App.Tray;

namespace OpenHW.App.Widget;

/// <summary>One tile's content for a poll: the value as shown, the tile's name, the tile color and the hover text.</summary>
public sealed record WidgetTile(string Value, string Name, string Colour, string Tooltip);

/// <summary>What the widget's own right-click menu asks the app to do.</summary>
public sealed record WidgetActions(Action ShowSensors, Action ShowWidgetIcons, Action Hide);

/// <summary>
/// The desktop widget (File → Widget Icons…), OpenFan's desktop overlay brought into OpenHW with the same layout: a
/// borderless, always-on-top panel of colored tiles, each with its name on top and the value below. Drag it anywhere
/// to move it (unless locked); right-click for size, tiles per row and the rest; double-click opens the sensor window.
/// The same on Windows and on Linux (GNOME runs it under XWayland).
/// </summary>
/// <remarks>
/// Kept from OpenFan's HudWindow: it never takes focus when shown; GNOME re-places a borderless window after it is
/// mapped, so the saved place is re-applied a few times (bounded: a window manager that insists wins); and the tiles
/// are rebuilt only when the layout changes, while a poll only changes texts that differ.
/// </remarks>
public sealed class SensorWidget : Window
{
    /// <summary>OpenFan's sizes (scale of a 132 × 58 tile, 21 pt value, 11 pt name), named as in <see cref="AppSettings.WidgetSizes"/>.</summary>
    internal static readonly double[] Scales = [0.56, 0.75, 1.0, 1.35, 1.8];

    internal static (double Width, double Height, double Value, double Name) Metrics(int size)
    {
        var s = Scales[Math.Clamp(size, 0, Scales.Length - 1)];
        return (132 * s, 58 * s, 21 * s, 11 * s);
    }

    private readonly AppSettings _settings;
    private readonly WidgetActions _actions;
    private readonly UniformGrid _grid = new() { Margin = new Thickness(6) };
    private readonly Border _frame;
    private readonly List<(Border Tile, TextBlock Name, TextBlock Value)> _views = [];
    private IReadOnlyList<WidgetTile> _last = [];
    private string _signature = "";
    private PixelPoint? _wanted; // the place to keep re-applying while the window manager places the window
    private int _restoreAttempts;
    private bool _applyingPosition;

    public SensorWidget(AppSettings settings, WidgetActions actions)
    {
        _settings = settings;
        _actions = actions;
        Title = "OpenHW Widget";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false; // a widget that steals focus every time it appears is worse than none
        SizeToContent = SizeToContent.WidthAndHeight;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        _frame = new Border { Background = new SolidColorBrush(Color.Parse("#E6171B1F")), CornerRadius = new CornerRadius(10), Child = _grid };
        Content = _frame;
        PointerPressed += OnPressed;
        DoubleTapped += (_, _) => _actions.ShowSensors();
        ContextRequested += (_, e) => { BuildMenu().Open(this); e.Handled = true; };
        PositionChanged += (_, _) => KeepPlace();
        ApplySettings();
    }

    /// <summary>
    /// Shows the widget where it was left (moved onto a monitor that still exists: one dragged onto a monitor that's
    /// gone could never be dragged back) and holds it there through the window manager's own placement: GNOME moves
    /// a borderless window after mapping it.
    /// </summary>
    public void ShowAtSavedPlace()
    {
        var area = Screens.Primary?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        var saved = _settings.WidgetX is int x && _settings.WidgetY is int y ? new PixelPoint(x, y) : new PixelPoint(area.X + 24, area.Y + 60);
        _wanted = Clamp(saved);
        HiddenForRun = false;
        WidgetLog.Write($"show at {_wanted.Value} (saved {saved}); screens: {string.Join(", ", Screens.All.Select(s => s.Bounds))}");
        _restoreAttempts = 0;
        Position = _wanted.Value;
        if (!IsVisible) Show();
        MoveToWanted();
    }

    /// <summary>Keeps at least a grab-able corner of the widget on a current monitor (any monitor; else the primary).</summary>
    internal PixelPoint Clamp(PixelPoint place)
    {
        var screens = Screens.All.Select(s => s.WorkingArea).ToList();
        if (screens.Count == 0) return place; // headless
        var size = new PixelSize((int)Math.Max(Bounds.Width, 100), (int)Math.Max(Bounds.Height, 60));
        return WidgetPlace.Clamp(place, size, screens, Screens.Primary?.WorkingArea ?? screens[0]);
    }

    private void MoveToWanted()
    {
        if (_wanted is not { } want || Position == want) return;
        _applyingPosition = true;
        Position = want;
        _applyingPosition = false;
    }

    private void KeepPlace()
    {
        if (_applyingPosition || !IsVisible) return;
        if (_wanted is { } want && Position != want)
        {
            if (_restoreAttempts++ < 4)
            {
                DispatcherTimer.RunOnce(MoveToWanted, TimeSpan.FromMilliseconds(120));
                return;
            }
            _wanted = null; // the window manager insists: its place is the one saved
        }
        QueueSave();
    }

    private bool _saveQueued;

    // One save per drag: PositionChanged fires for every pixel moved, and a save writes the whole settings file.
    private void QueueSave()
    {
        if (_saveQueued) return;
        _saveQueued = true;
        DispatcherTimer.RunOnce(() =>
        {
            _saveQueued = false;
            if (_settings.WidgetX == Position.X && _settings.WidgetY == Position.Y) return;
            (_settings.WidgetX, _settings.WidgetY) = (Position.X, Position.Y);
            _settings.Save();
        }, TimeSpan.FromMilliseconds(600));
    }

    /// <summary>Right-click → Reset position: back to the top-left, below the panel.</summary>
    public void ResetPosition()
    {
        var area = Screens.Primary?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        _wanted = null;
        Position = new PixelPoint(area.X + 24, area.Y + 60); // saved by KeepPlace
    }

    /// <summary>Size, tiles per row, opacity and "on top" from the settings; then the tiles are redrawn.</summary>
    public void ApplySettings()
    {
        Topmost = _settings.WidgetOnTop;
        _frame.Opacity = _settings.WidgetOpacity / 100.0;
        Cursor = _settings.WidgetLocked ? Cursor.Default : new Cursor(StandardCursorType.SizeAll);
        _signature = ""; // rebuilt at the next update
        Update(_last);
    }

    /// <summary>The poll's values. Tiles are rebuilt only when the layout changes; otherwise changed texts are set.</summary>
    public void Update(IReadOnlyList<WidgetTile> tiles)
    {
        _last = tiles;
        var signature = $"{_settings.WidgetSize}|{_settings.WidgetColumns}|{_settings.WidgetNames}|{tiles.Count}|" + string.Join("|", tiles.Select(t => t.Colour));
        if (signature != _signature) Rebuild(tiles, signature);
        for (var i = 0; i < _views.Count && i < tiles.Count; i++)
        {
            var (tile, name, value) = _views[i];
            if (value.Text != tiles[i].Value) value.Text = tiles[i].Value;
            if (name.Text != tiles[i].Name) name.Text = tiles[i].Name;
            if (!Equals(ToolTip.GetTip(tile), tiles[i].Tooltip)) ToolTip.SetTip(tile, tiles[i].Tooltip);
        }
    }

    private void Rebuild(IReadOnlyList<WidgetTile> tiles, string signature)
    {
        _signature = signature;
        _views.Clear();
        _grid.Children.Clear();
        var (width, height, valueFont, nameFont) = Metrics(_settings.WidgetSize);
        if (tiles.Count == 0)
        {
            // Never a blank box on the desktop: say what it is (right-click still reaches the menu).
            _grid.Columns = 1;
            _grid.Children.Add(new Border
            {
                Width = width, Margin = new Thickness(4), Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.Parse("#2C363D")),
                Child = new TextBlock { Text = "no sensors", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#8FA0AA")) },
            });
            return;
        }
        _grid.Columns = _settings.WidgetColumns == 0 ? tiles.Count : Math.Min(_settings.WidgetColumns, tiles.Count);
        foreach (var data in tiles)
        {
            var background = Color.Parse(data.Colour);
            var foreground = new SolidColorBrush(TrayIconRenderer.TextColorFor(background));
            var name = new TextBlock
            {
                FontSize = nameFont, Opacity = 0.85, Foreground = foreground, TextTrimming = TextTrimming.CharacterEllipsis,
                IsVisible = _settings.WidgetNames,
            };
            var value = new TextBlock { FontSize = valueFont, FontWeight = FontWeight.SemiBold, Foreground = foreground, LineHeight = valueFont + 1 };
            var tile = new Border
            {
                Width = width, Height = _settings.WidgetNames ? height : height - nameFont - 2, Margin = new Thickness(4),
                Padding = new Thickness(10 * Math.Min(1, width / 132), 6 * Math.Min(1, height / 58)), CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(background), ClipToBounds = true,
                Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { name, value } },
            };
            _grid.Children.Add(tile);
            _views.Add((tile, name, value));
        }
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_settings.WidgetLocked || e.ClickCount > 1 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _wanted = null; // the user is placing it now
        BeginMoveDrag(e);
    }

    private ContextMenu BuildMenu()
    {
        void Change(Action change)
        {
            change();
            _settings.Save();
            ApplySettings();
        }
        MenuItem Check(string header, bool on, Action click)
        {
            var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = on };
            item.Click += (_, _) => click();
            return item;
        }
        MenuItem Plain(string header, Action click)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => click();
            return item;
        }
        var size = new MenuItem { Header = "Size" };
        for (var i = 0; i < AppSettings.WidgetSizes.Length; i++)
        {
            var index = i;
            size.Items.Add(Check(AppSettings.WidgetSizes[i], _settings.WidgetSize == i, () => Change(() => _settings.WidgetSize = index)));
        }
        var columns = new MenuItem { Header = "Tiles per row" };
        foreach (var (label, n) in ColumnChoices(_settings.WidgetIcons.Count))
            columns.Items.Add(Check(label, _settings.WidgetColumns == n, () => Change(() => _settings.WidgetColumns = n)));
        var opacity = new MenuItem { Header = "Opacity" };
        foreach (var percent in new[] { 100, 90, 80, 70, 60, 50 })
            opacity.Items.Add(Check($"{percent}%", _settings.WidgetOpacity == percent, () => Change(() => _settings.WidgetOpacity = percent)));
        var menu = new ContextMenu();
        foreach (var item in new Control[]
        {
            Plain("Widget Icons…", _actions.ShowWidgetIcons),
            columns, size, opacity,
            Check("Show names", _settings.WidgetNames, () => Change(() => _settings.WidgetNames = !_settings.WidgetNames)),
            Check("Always on top", _settings.WidgetOnTop, () => Change(() => _settings.WidgetOnTop = !_settings.WidgetOnTop)),
            Check("Lock position", _settings.WidgetLocked, () => Change(() => _settings.WidgetLocked = !_settings.WidgetLocked)),
            Plain("Reset position (top-left)", ResetPosition),
            new Separator(),
            Plain("Show Sensors", _actions.ShowSensors),
            Plain("Hide widget", _actions.Hide),
        })
            menu.Items.Add(item);
        return menu;
    }

    /// <summary>"1 (column)", 2, 3 … up to the number of tiles (at least 4, as OpenFan offered), then "All in one row".</summary>
    internal static IEnumerable<(string Label, int Columns)> ColumnChoices(int tiles)
    {
        yield return ("1 (column)", 1);
        for (var n = 2; n <= Math.Min(Math.Max(tiles, 4), AppSettings.MaxWidgetColumns); n++) yield return (n.ToString(System.Globalization.CultureInfo.InvariantCulture), n);
        yield return ("All in one row", 0);
    }

    /// <summary>
    /// A close request from outside (Alt+F4, or Windows closing every window at shutdown or logoff) only hides the
    /// widget for now. It must not be saved as hidden: a shutdown did that once, and after the reboot the widget never
    /// came back (1.1.1). Only the menu's "Hide widget" (and Widget Icons, and the tray menu) keep it hidden.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        WidgetLog.Write($"close request: {e.CloseReason}, programmatic {e.IsProgrammatic}");
        if (!e.IsProgrammatic)
        {
            e.Cancel = true;
            CloseRequested();
        }
        base.OnClosing(e);
    }

    internal void CloseRequested()
    {
        HiddenForRun = true;
        Hide();
    }

    /// <summary>Hidden by a close request (Alt+F4, shutdown): stays hidden this run even though it's set to show.</summary>
    public bool HiddenForRun { get; private set; }

    /// <summary>
    /// Avalonia turns SizeToContent off (Manual) whenever the OS resizes the window from outside: a DPI change while
    /// dragging between monitors of different scaling, monitors waking or reconnecting. The widget then kept that
    /// size and squashed its tiles into a small box (1.1.9). It must always fit its tiles, so switch it back on.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SizeToContentProperty && SizeToContent != SizeToContent.WidthAndHeight)
        {
            WidgetLog.Write($"size-to-content dropped to {SizeToContent} at {Bounds.Size}, scaling {RenderScaling}; restored");
            Dispatcher.UIThread.Post(() =>
            {
                Width = Height = double.NaN; // an explicit size from the resize would still win over the content
                SizeToContent = SizeToContent.WidthAndHeight;
                InvalidateMeasure();
            });
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        WidgetLog.Write("closed (window destroyed)");
        base.OnClosed(e);
    }
}

/// <summary>Where the widget may be: the arithmetic, apart from the window so it can be tested without screens.</summary>
public static class WidgetPlace
{
    /// <summary>
    /// The saved place when at least 40 × 20 px of the widget's top-left lies on some monitor's working area; otherwise
    /// the same corner pulled onto the nearest edge of the primary monitor.
    /// </summary>
    public static PixelPoint Clamp(PixelPoint place, PixelSize size, IReadOnlyList<PixelRect> screens, PixelRect primary)
    {
        var grab = new PixelRect(place.X, place.Y, Math.Min(40, size.Width), Math.Min(20, size.Height));
        if (screens.Any(s => s.Contains(grab))) return place;
        var x = Math.Clamp(place.X, primary.X, Math.Max(primary.X, primary.Right - size.Width));
        var y = Math.Clamp(place.Y, primary.Y, Math.Max(primary.Y, primary.Bottom - size.Height));
        return new PixelPoint(x, y);
    }
}

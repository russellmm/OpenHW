using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using OpenHW.App.Sensors;
using OpenHW.App.SensorWindow;
using OpenHW.App.Widget;
using OpenHW.Hardware;

namespace OpenHW.App.Settings;

/// <summary>
/// File → Widget Icons (also the tray menu, the widget's own menu and a sensor's "Widget settings…"): which sensors
/// the desktop widget shows, their colors and order, the widget's size, layout, opacity and placement, and a searchable
/// list to add sensors. Like Tray Icons, every change is saved and applied at once.
/// </summary>
public sealed class WidgetIconsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SensorHub _hub;
    private readonly Action _applied;
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly TextBox _search = new() { Width = 420, Watermark = "Search sensors — e.g. gpu power, 6000 temp, fclk, ccd" };
    private readonly ListBox _results = new() { Height = 200, Width = 560, HorizontalAlignment = HorizontalAlignment.Left, Background = Palette.RowB };
    private readonly TextBlock _matches = new() { Foreground = Palette.Footnote, VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<(string Id, string Group, string Name)> _choices = [];
    private readonly TextBlock _status = new() { Foreground = Palette.Footnote, Margin = new Thickness(0, 6, 0, 0) };
    private readonly CheckBox _visible = new() { Content = "Show the widget on the desktop" };
    private readonly ComboBox _size = new() { Width = 130 };
    private readonly ComboBox _arrange = new() { Width = 130 }; // tiles per row
    private readonly Slider _opacity = new() { Minimum = 30, Maximum = 100, Width = 200, TickFrequency = 5, IsSnapToTickEnabled = true };
    private readonly TextBlock _opacityText = new() { VerticalAlignment = VerticalAlignment.Center, Width = 40 };
    private readonly CheckBox _names = new() { Content = "Show each tile's name above its value" };
    private readonly CheckBox _onTop = new() { Content = "Always on top of other windows" };
    private readonly CheckBox _locked = new() { Content = "Lock position (no dragging)" };
    private bool _loading; // set while the controls show the settings, so that isn't taken for a change
    private bool _saving;

    public WidgetIconsWindow(AppSettings settings, SensorHub hub, Action applied)
    {
        _settings = settings;
        _hub = hub;
        _applied = applied;
        Title = "OpenHW Widget Icons";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        MinWidth = 560;
        Background = Palette.Window;
        Foreground = Palette.Text;
        FontSize = 12.5;

        foreach (var size in AppSettings.WidgetSizes) _size.Items.Add(size);
        _visible.IsCheckedChanged += (_, _) => Save(() => _settings.WidgetVisible = _visible.IsChecked == true);
        _size.SelectionChanged += (_, _) => { if (_size.SelectedIndex >= 0) Save(() => _settings.WidgetSize = _size.SelectedIndex); };
        _arrange.SelectionChanged += (_, _) =>
        {
            if (_arrange.SelectedItem is ComboBoxItem { Tag: int columns }) Save(() => _settings.WidgetColumns = columns);
        };
        _opacity.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty) return;
            _opacityText.Text = $"{(int)_opacity.Value}%";
            Save(() => _settings.WidgetOpacity = (int)_opacity.Value);
        };
        _names.IsCheckedChanged += (_, _) => Save(() => _settings.WidgetNames = _names.IsChecked == true);
        _onTop.IsCheckedChanged += (_, _) => Save(() => _settings.WidgetOnTop = _onTop.IsChecked == true);
        _locked.IsCheckedChanged += (_, _) => Save(() => _settings.WidgetLocked = _locked.IsChecked == true);

        var add = Button("Add to widget", AddSensor);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        _search.TextChanged += (_, _) => ApplyFilter();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Down && _results.ItemCount > 0) { _results.SelectedIndex = 0; _results.Focus(); e.Handled = true; }
            else if (e.Key == Avalonia.Input.Key.Enter) { AddSensor(); e.Handled = true; }
        };
        _results.DoubleTapped += (_, _) => AddSensor();
        _results.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { AddSensor(); e.Handled = true; }
        };
        _settings.Saved += () => { if (!_saving) Refresh(); };
        LoadOptions();
        FillPicker();
        RebuildRows();

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16, 12), Spacing = 8,
                Children =
                {
                    Heading("Widget icons"),
                    new TextBlock
                    {
                        Text = "A floating widget on the desktop (OpenFan's overlay): one colored tile per sensor, its name on top and the value below. " +
                               "The top of this list is the first tile. Click a name to rename the tile. Drag the widget to move it; " +
                               "right-click it for size and tiles per row; double-click opens the sensor window. Its sensors stay live even when their groups are collapsed.",
                        Foreground = Palette.Footnote, TextWrapping = TextWrapping.Wrap,
                    },
                    _rows,
                    Heading("Appearance"),
                    _visible,
                    Row(Label("Tiles per row"), _arrange, Label("Size"), _size),
                    Row(Label("Opacity"), _opacity, _opacityText),
                    _names,
                    _onTop,
                    _locked,
                    Heading("Add a sensor to the widget"),
                    Row(_search, _matches),
                    _results,
                    add,
                    _status,
                },
            },
        };
    }

    private void LoadOptions()
    {
        _loading = true;
        _visible.IsChecked = _settings.WidgetVisible;
        _size.SelectedIndex = _settings.WidgetSize;
        _arrange.Items.Clear();
        foreach (var (label, columns) in SensorWidget.ColumnChoices(_settings.WidgetIcons.Count))
            _arrange.Items.Add(new ComboBoxItem { Content = label, Tag = columns });
        _arrange.SelectedItem = _arrange.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag! == _settings.WidgetColumns);
        _opacity.Value = _settings.WidgetOpacity;
        _opacityText.Text = $"{_settings.WidgetOpacity}%";
        _names.IsChecked = _settings.WidgetNames;
        _onTop.IsChecked = _settings.WidgetOnTop;
        _locked.IsChecked = _settings.WidgetLocked;
        _loading = false;
    }

    // Every numeric sensor the window shows, as "Group › Sensor" (yes/no flags make poor tiles).
    private IReadOnlyList<(string Id, string Group, string Name)> Sensors()
    {
        var choices = new List<(string, string, string)> { (AppSettings.CpuTemperature, "", "CPU temperature (this machine's, found automatically)") };
        void Walk(string group, SensorView view)
        {
            if (view.Unit != "flag") choices.Add((view.Id, group, view.Name));
            foreach (var child in view.Children) Walk(group, child);
        }
        foreach (var group in SensorPresentation.Build(_hub.Inventory, _hub.Children, _hub.Machine))
            foreach (var view in group.Sensors) Walk(group.Title, view);
        return choices;
    }

    private static string Label((string Id, string Group, string Name) c) => c.Group.Length == 0 ? c.Name : $"{c.Group} › {c.Name}";

    private void FillPicker()
    {
        _choices = Sensors();
        ApplyFilter();
    }

    /// <summary>Whether this sensor already has a tile; "CPU temperature (automatic)" and the row it resolves to are the same sensor.</summary>
    private bool InWidget(string id)
    {
        var cpu = _hub.CpuTemperatureId();
        string Resolve(string sensor) => sensor == AppSettings.CpuTemperature ? cpu ?? sensor : sensor;
        return _settings.WidgetIcons.Any(t => t.SensorId == id || Resolve(t.SensorId) == Resolve(id));
    }

    private void ApplyFilter()
    {
        var query = _search.Text ?? "";
        var shown = _choices.Where(c => TrayIconsWindow.Matches(Label(c), query)).ToList();
        _results.Items.Clear();
        foreach (var choice in shown)
        {
            var taken = InWidget(choice.Id);
            var item = new ListBoxItem
            {
                Content = taken ? Label(choice) + "   (in widget)" : Label(choice), Tag = choice.Id, Padding = new Thickness(8, 3), IsEnabled = !taken,
            };
            if (taken)
            {
                ToolTip.SetTip(item, "Already in the widget — change or remove it above");
                ToolTip.SetShowOnDisabled(item, true);
            }
            _results.Items.Add(item);
        }
        _results.SelectedItem = _results.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.IsEnabled);
        _matches.Text = query.Trim().Length == 0 ? $"{shown.Count} sensors" : $"{shown.Count} of {_choices.Count} sensors";
    }

    private string LabelFor(string id) => Sensors().FirstOrDefault(c => c.Id == id) is { Id: not null } c
        ? c.Group.Length == 0 ? c.Name : $"{c.Name}  ·  {c.Group}"
        : $"{id} (not present now)";

    private void RebuildRows()
    {
        _rows.Children.Clear();
        var tiles = _settings.WidgetIcons;
        for (var i = 0; i < tiles.Count; i++)
        {
            var index = i;
            var tile = tiles[i];
            var up = Button("↑", () => Move(index, -1));
            up.IsEnabled = index > 0;
            ToolTip.SetTip(up, "Move earlier in the widget (the top of this list is first)");
            var down = Button("↓", () => Move(index, 1));
            down.IsEnabled = index < tiles.Count - 1;
            ToolTip.SetTip(down, "Move later in the widget");
            var remove = Button("Remove", () => Save(() => _settings.WidgetIcons.RemoveAt(index), rebuild: true));
            _rows.Children.Add(Row(ColorBox(tile), NameBox(tile), up, down, remove));
        }
        if (tiles.Count == 0)
            _rows.Children.Add(new TextBlock { Text = "No sensors yet: add some below, or right-click a sensor in the sensor window and choose \"Add to widget\".", Foreground = Palette.Footnote, TextWrapping = TextWrapping.Wrap });
    }

    // Click to rename, as in OpenFan: committed on Enter or leaving the box; empty = the sensor's own name again.
    private TextBox NameBox(WidgetSensor tile)
    {
        var sensor = SensorName(tile.SensorId);
        var box = new TextBox { Text = tile.Label ?? sensor, Width = 300, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(box, $"{LabelFor(tile.SensorId)}\nClick to rename this tile; clear it for the sensor's own name.");
        void Commit()
        {
            var text = (box.Text ?? "").Trim();
            var label = text.Length == 0 || text == sensor ? null : text;
            if (text.Length == 0) box.Text = sensor;
            if (label == tile.Label) return;
            Save(() => tile.Label = label);
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { Commit(); e.Handled = true; }
        };
        return box;
    }

    // The sensor's name as the sensor window shows it (the tile's name unless renamed).
    private string SensorName(string id)
    {
        if (id == AppSettings.CpuTemperature) id = _hub.CpuTemperatureId() ?? id;
        return _hub.Inventory.FirstOrDefault(i => i.Id == id) is { } item ? SensorPresentation.DisplayName(item) : id;
    }

    // The presets and custom colors (File → Tray Icons → Custom colors), the tile's own color, and "Custom…".
    private ComboBox ColorBox(WidgetSensor tile)
    {
        static ComboBoxItem Swatch(string label, string hex) => new()
        {
            Tag = hex,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { new Rectangle { Width = 14, Height = 14, Fill = new SolidColorBrush(Color.Parse(hex)) }, new TextBlock { Text = label } },
            },
        };
        var box = new ComboBox { Width = 130, MaxDropDownHeight = 420 };
        var all = _settings.AllColours();
        foreach (var (label, hex) in all) box.Items.Add(Swatch(label, hex));
        if (!all.Any(c => c.Hex.Equals(tile.Colour, StringComparison.OrdinalIgnoreCase)))
            box.Items.Add(Swatch(tile.Colour.ToUpperInvariant(), tile.Colour));
        box.Items.Add(new ComboBoxItem { Content = "Custom…", Tag = "custom" });
        var current = box.Items.OfType<ComboBoxItem>().First(c => ((string)c.Tag!).Equals(tile.Colour, StringComparison.OrdinalIgnoreCase));
        box.SelectedItem = current;
        box.SelectionChanged += async (_, _) =>
        {
            if (box.SelectedItem is not ComboBoxItem { Tag: string tag } || tag.Equals(tile.Colour, StringComparison.OrdinalIgnoreCase)) return;
            if (tag != "custom")
            {
                Save(() => tile.Colour = tag, rebuild: true);
                return;
            }
            var picked = await ColorDialog.PickAsync(this, tile.Colour);
            if (picked is null) box.SelectedItem = current;
            else Save(() =>
            {
                _settings.AddCustomColour(picked);
                tile.Colour = picked;
            }, rebuild: true);
        };
        return box;
    }

    private void AddSensor()
    {
        if (_results.SelectedItem is not ListBoxItem { Tag: string id } || InWidget(id)) return;
        Save(() =>
        {
            _settings.WidgetIcons.Add(new WidgetSensor { SensorId = id, Colour = NextColour(_settings.WidgetIcons.Select(t => t.Colour)) });
            _settings.WidgetVisible = true;
        }, rebuild: true);
    }

    /// <summary>The first preset not already used, so new tiles are told apart at a glance.</summary>
    internal static string NextColour(IEnumerable<string> used)
    {
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return AppSettings.Colours.Select(c => c.Hex).FirstOrDefault(h => !taken.Contains(h)) ?? AppSettings.Colours[0].Hex;
    }

    private void Move(int index, int by) => Save(() =>
    {
        var tiles = _settings.WidgetIcons;
        (tiles[index], tiles[index + by]) = (tiles[index + by], tiles[index]);
    }, rebuild: true);

    private void Save(Action change, bool rebuild = false)
    {
        if (_loading) return;
        change();
        _saving = true;
        try { _settings.Save(); }
        finally { _saving = false; }
        _applied();
        if (rebuild)
        {
            RebuildRows();
            LoadOptions(); // "Arrange" offers up to as many per row as there are tiles
            ApplyFilter();
        }
        _status.Text = "Saved.";
    }

    /// <summary>The widget's sensors or options changed elsewhere (a sensor row, the widget's own menu): redraw if shown.</summary>
    public void Refresh()
    {
        if (!IsVisible) return;
        LoadOptions();
        RebuildRows();
        ApplyFilter();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        LoadOptions();
        FillPicker();
        RebuildRows();
        _status.Text = "";
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 14, Margin = new Thickness(0, 6, 0, 0) };

    private static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.AddRange(children);
        return row;
    }

    private static Button Button(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text, Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Center,
            Background = FooterIcons.ButtonFace, BorderBrush = FooterIcons.ButtonEdge, BorderThickness = new Thickness(1), Foreground = Palette.Text,
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!e.IsProgrammatic)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}

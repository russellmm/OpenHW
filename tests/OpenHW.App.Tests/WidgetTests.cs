using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenHW.App.Settings;
using OpenHW.App.Widget;
using Xunit;

namespace OpenHW.App.Tests;

/// <summary>File → Widget Icons and the desktop widget (Windows and Linux alike).</summary>
public sealed class WidgetTests
{
    private static void Isolate() =>
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Directory.CreateTempSubdirectory("openhw-widget-").FullName);

    [Theory]
    [InlineData(45.4, "°C", "45 °C")]
    [InlineData(113.7, "°F", "114 °F")]
    [InlineData(311.6, "W", "312 W")]
    [InlineData(1799.6, "RPM", "1800 RPM")]
    [InlineData(87.0, "%", "87 %")]
    [InlineData(4499.96, "MHz", "4500 MHz")]
    [InlineData(1.234, "V", "1.2 V")]
    [InlineData(12.0, "", "12")]
    [InlineData(double.NaN, "W", "—")]
    public void ValuesAreShownAsOpenFansOverlayShowedThem(double value, string unit, string expected) =>
        Assert.Equal(expected, App.WidgetText(value, unit));

    [Fact]
    public void WidgetSettingsSurviveASaveAndAreClamped()
    {
        Isolate();
        var settings = AppSettings.Load();
        Assert.Empty(settings.WidgetIcons); // no widget until the user adds a sensor
        settings.WidgetIcons.Add(new WidgetSensor { SensorId = "nvml:x:power", Colour = "#2E86DE" });
        settings.WidgetIcons.Add(new WidgetSensor { SensorId = "nvml:x:power", Colour = "#27AE60" }); // duplicate: dropped
        settings.WidgetIcons.Add(new WidgetSensor { SensorId = "hsmp:fclk", Colour = "not a color", Label = "  " });
        settings.WidgetSize = 9;
        settings.WidgetColumns = -3;
        settings.WidgetOpacity = 5;
        settings.Save();

        var loaded = AppSettings.Load();
        Assert.Equal(["nvml:x:power", "hsmp:fclk"], loaded.WidgetIcons.Select(t => t.SensorId));
        Assert.Equal(AppSettings.Colours[0].Hex, loaded.WidgetIcons[1].Colour);
        Assert.Null(loaded.WidgetIcons[1].Label); // a blank name = the sensor's own
        Assert.Equal(AppSettings.WidgetSizes.Length - 1, loaded.WidgetSize);
        Assert.Equal(0, loaded.WidgetColumns);
        Assert.Equal(30, loaded.WidgetOpacity);
    }

    [Fact]
    public void DefaultsAreOpenFansNormalSizeTwoPerRowOnTop()
    {
        Isolate();
        var settings = AppSettings.Load();
        Assert.Equal("Normal", AppSettings.WidgetSizes[settings.WidgetSize]);
        Assert.Equal((132, 58, 21, 11), SensorWidget.Metrics(settings.WidgetSize));
        Assert.Equal(2, settings.WidgetColumns);
        Assert.True(settings.WidgetOnTop);
        Assert.Null(settings.WidgetX);
    }

    [Fact]
    public void AWidgetLeftOnAMonitorThatsGoneComesBack()
    {
        var left = new Avalonia.PixelRect(-2560, 0, 2560, 1400);
        var primary = new Avalonia.PixelRect(0, 0, 3840, 2100);
        var size = new Avalonia.PixelSize(300, 140);
        Assert.Equal(new Avalonia.PixelPoint(-2000, 50), WidgetPlace.Clamp(new(-2000, 50), size, [left, primary], primary)); // still there
        Assert.Equal(new Avalonia.PixelPoint(0, 50), WidgetPlace.Clamp(new(-2000, 50), size, [primary], primary));          // unplugged
        Assert.Equal(new Avalonia.PixelPoint(3540, 1960), WidgetPlace.Clamp(new(5000, 4000), size, [primary], primary));
    }

    [Fact]
    public void NewTilesGetTheNextUnusedColour() =>
        Assert.Equal(AppSettings.Colours[2].Hex, WidgetIconsWindow.NextColour([AppSettings.Colours[0].Hex, AppSettings.Colours[1].Hex.ToLowerInvariant()]));

    // Tiles follow the size and "per row" settings; a render is saved for a look (openhw-widget-*.png in the temp folder).
    [AvaloniaFact]
    public void TilesFollowSizeAndArrangement()
    {
        Isolate();
        var settings = AppSettings.Load();
        for (var i = 0; i < 4; i++) settings.WidgetIcons.Add(new WidgetSensor { SensorId = $"s{i}", Colour = AppSettings.Colours[i].Hex });
        var tiles = new[]
        {
            new WidgetTile("45°C", "CPU Package Temp", "#F0B429", ""), new WidgetTile("312 W", "GPU Power", "#8E44AD", ""),
            new WidgetTile("1800 RPM", "CHA_FAN1", "#27AE60", ""), new WidgetTile("—", "Not present", "#ECF0F1", ""),
        };
        settings.WidgetColumns = 0; // all in one row first
        var widget = new SensorWidget(settings, new WidgetActions(() => { }, () => { }, () => { }));
        widget.Show();
        widget.Update(tiles);
        Dispatcher.UIThread.RunJobs();
        var one = widget.Bounds;
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(widget)?.Save(Path.Combine(Path.GetTempPath(), "openhw-widget-row.png"));

        settings.WidgetColumns = 2;
        settings.WidgetSize = 3; // Large
        widget.ApplySettings();
        Dispatcher.UIThread.RunJobs();
        widget.UpdateLayout();
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(widget);
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(widget)?.Save(Path.Combine(Path.GetTempPath(), "openhw-widget-grid.png"));
        var texts = widget.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("1800 RPM", texts);
        Assert.Contains("GPU Power", texts);
        var borders = widget.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.UniformGrid>().Single().Children.Cast<Control>().ToList();
        Assert.Equal(4, borders.Count);
        Assert.Equal(borders[0].Bounds.Y, borders[1].Bounds.Y); // two per row
        Assert.True(borders[2].Bounds.Y > borders[0].Bounds.Y);
        Assert.True(widget.Bounds.Width < one.Width && widget.Bounds.Height > one.Height * 2); // two rows of Large tiles
        Assert.True(widget.Topmost);
    }

    // An outside resize (DPI change between monitors, monitors waking) turns SizeToContent off; the widget turns it
    // back on and fits its tiles again instead of staying a squashed box (1.1.10).
    [AvaloniaFact]
    public void AnOutsideResizeDoesNotLeaveTheWidgetSquashed()
    {
        Isolate();
        var settings = AppSettings.Load();
        settings.WidgetColumns = 1;
        var tiles = Enumerable.Range(0, 5).Select(i => new WidgetTile($"{40 + i}°C", $"DIMM{i}_Temp", AppSettings.Colours[i].Hex, "")).ToArray();
        var widget = new SensorWidget(settings, new WidgetActions(() => { }, () => { }, () => { }));
        widget.Show();
        widget.Update(tiles);
        Dispatcher.UIThread.RunJobs();
        var fitted = widget.Bounds;

        widget.SizeToContent = SizeToContent.Manual; // what Avalonia does on an OS-initiated resize
        widget.Width = 200;
        widget.Height = 55;
        Dispatcher.UIThread.RunJobs();
        widget.UpdateLayout();

        Assert.Equal(SizeToContent.WidthAndHeight, widget.SizeToContent);
        Assert.Equal(fitted.Width, widget.Bounds.Width, 0.5);
        Assert.Equal(fitted.Height, widget.Bounds.Height, 0.5);
    }

    [AvaloniaFact]
    public void TheWidgetIconsWindowListsTheTilesAndAdds()
    {
        Isolate();
        using var hub = new Sensors.SensorHub();
        hub.Sample();
        var settings = AppSettings.Load();
        var applied = 0;
        var window = new WidgetIconsWindow(settings, hub, () => applied++);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
        Assert.Contains(texts, t => t.StartsWith("No sensors yet", StringComparison.Ordinal));

        var add = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Add to widget");
        add.Command = null;
        add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); // the first match: CPU temperature (automatic)
        Dispatcher.UIThread.RunJobs();
        var tile = Assert.Single(settings.WidgetIcons);
        Assert.Equal(AppSettings.CpuTemperature, tile.SensorId);
        Assert.Equal(1, applied);
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)?.Save(Path.Combine(Path.GetTempPath(), "openhw-widget-icons.png"));
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => (t.Text ?? "").StartsWith("CPU temperature", StringComparison.Ordinal));
    }

    // Windows closes every window at shutdown or logoff: that hid the widget and saved it hidden, so after a reboot it
    // never came back (1.1.0). A close request now hides it for this run only; the menu's "Hide widget" still saves.
    [AvaloniaFact]
    public void AShutdownsCloseRequestDoesNotSaveTheWidgetHidden()
    {
        Isolate();
        var settings = AppSettings.Load();
        settings.WidgetIcons.Add(new WidgetSensor { SensorId = "s0" });
        settings.Save();
        var hidden = 0;
        var widget = new SensorWidget(settings, new WidgetActions(() => { }, () => { }, () => hidden++));
        widget.ShowAtSavedPlace();
        Dispatcher.UIThread.RunJobs();

        widget.CloseRequested();
        Dispatcher.UIThread.RunJobs();
        Assert.False(widget.IsVisible);
        Assert.Equal(0, hidden);
        var reloaded = AppSettings.Load();
        Assert.True(reloaded.WidgetVisible);
        Assert.Equal("s0", Assert.Single(reloaded.WidgetIcons).SensorId);
        Assert.True(widget.HiddenForRun); // the app's poll leaves it hidden for this run

        widget.ShowAtSavedPlace(); // "Show Widget" in the tray menu, or the next start
        Dispatcher.UIThread.RunJobs();
        Assert.True(widget.IsVisible);
        Assert.False(widget.HiddenForRun);
        Assert.Contains("show at", File.ReadAllText(WidgetLog.FilePath)); // 1.1.2: the widget's life is logged
    }
}

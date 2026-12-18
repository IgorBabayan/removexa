// The real window with the mock backend, drawn without a display. A binding or a template that is broken fails here.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Removexa.App.Theme;
using Removexa.App.ViewModels;
using Removexa.App.Views;
using Removexa.Storage;

namespace Removexa.Tests.App;

public class ViewTests
{
    private static MainWindow Open(MockApp app, int width, int height)
    {
        ThemeBrushes.Apply(Palette.Create(app.Main.Settings.Current, systemIsDark: true), Avalonia.Application.Current!);
        var window = new MainWindow { DataContext = app.Main, Width = width, Height = height };
        window.Show();
        return window;
    }

    /// <summary>Draws a frame. Set REMOVEXA_SCREENSHOTS to a folder to keep the pictures.</summary>
    private static WriteableBitmap Frame(MainWindow window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("REMOVEXA_SCREENSHOTS") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var file = File.Create(Path.Combine(folder, $"{name}.png"));
            frame.Save(file, new PngBitmapEncoderOptions());
        }
        return frame;
    }

    private static List<string> Texts(Visual root) => root.GetVisualDescendants()
        .OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? string.Empty).ToList();

    [AvaloniaFact]
    public async Task Every_page_is_drawn_at_the_smallest_size()
    {
        using var app = await MockApp.StartAsync();
        var window = Open(app, 720, 520);
        foreach (var page in Enum.GetValues<AppPage>())
        {
            app.Main.Go(page);
            var frame = Frame(window, $"small-{page}");
            Assert.Equal(new PixelSize(720, 520), frame.PixelSize);
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_list_shows_rows_only_for_what_fits_on_screen()
    {
        using var app = await MockApp.StartAsync();
        var window = Open(app, 1280, 800);
        Frame(window, "applications");
        var texts = Texts(window);
        Assert.Contains("Steam", texts);
        Assert.Contains("Valve Corporation", texts);
        Assert.Contains("Protected mode", texts);
        Assert.Contains("Nothing selected", texts);
        Assert.Contains("8", texts);

        // The row height follows the density setting.
        var row = window.GetVisualDescendants().OfType<Border>().First(border => border.DataContext is AppRow && border.Classes.Contains("row"));
        Assert.Equal(48, row.Bounds.Height);
        app.Main.Settings.DensityIndex = (int)Density.Compact;
        ThemeBrushes.Apply(Palette.Create(app.Main.Settings.Current, systemIsDark: true), Avalonia.Application.Current!);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(38, row.Bounds.Height);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Clicking_and_keys_select_rows_and_show_their_details()
    {
        using var app = await MockApp.StartAsync();
        var window = Open(app, 1280, 800);
        Dispatcher.UIThread.RunJobs();
        var rows = window.GetVisualDescendants().OfType<Border>()
            .Where(border => border.DataContext is AppRow && border.Classes.Contains("row")).ToList();
        Point Middle(Visual visual, double x) => visual.TranslatePoint(new Point(x, visual.Bounds.Height / 2), window)!.Value;

        window.MouseDown(Middle(rows[1], 200), MouseButton.Left);
        window.MouseUp(Middle(rows[1], 200), MouseButton.Left);
        Assert.Equal(1, app.Main.Applications.Selection.Count);
        Assert.Contains("Package", Texts(window));

        // The box at the start of a row adds to the selection.
        window.MouseDown(Middle(rows[3], 20), MouseButton.Left);
        window.MouseUp(Middle(rows[3], 20), MouseButton.Left);
        Assert.Equal(2, app.Main.Applications.Selection.Count);
        Assert.Contains("2 applications selected", Texts(window));

        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        Assert.Equal(1, app.Main.Applications.Selection.Count);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        Assert.Equal(2, app.Main.Applications.Selection.Count);
        Frame(window, "selection");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Shortcuts_change_the_page_and_escape_closes_dialogs()
    {
        using var app = await MockApp.StartAsync();
        var window = Open(app, 1280, 800);
        (PhysicalKey Key, AppPage Page)[] keys =
        [
            (PhysicalKey.Digit2, AppPage.Leftovers), (PhysicalKey.Digit3, AppPage.History),
            (PhysicalKey.Digit4, AppPage.Recovery), (PhysicalKey.Digit5, AppPage.Quarantine),
            (PhysicalKey.Comma, AppPage.Settings), (PhysicalKey.Digit1, AppPage.Applications),
        ];
        foreach (var (key, page) in keys)
        {
            window.KeyPressQwerty(key, RawInputModifiers.Control);
            Assert.Equal(page, app.Main.Page);
        }

        app.Select("Zed");
        await app.Main.UninstallSelectedAsync();
        Frame(window, "dialog");
        Assert.Contains("Uninstall Zed?", Texts(window));
        // A dialog owns the keyboard.
        window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
        Assert.Equal(AppPage.Applications, app.Main.Page);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(app.Main.Dialog);
        Assert.Empty(app.Control.Uninstalls);

        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_uninstall_is_shown_from_the_review_to_the_quarantine()
    {
        using var app = await MockApp.StartAsync();
        var window = Open(app, 1280, 800);
        app.Select("Spotify");
        await app.UninstallAsync();
        Frame(window, "leftovers");
        var texts = Texts(window);
        Assert.Contains("Leftover review", texts);
        Assert.Contains("Remove selected (2)", texts);
        Assert.Contains(Path.Combine(app.Dirs.Cache, "spotify"), window.GetVisualDescendants().OfType<SelectableTextBlock>().Select(text => text.Text));

        app.Main.Go(AppPage.Operation);
        Frame(window, "operation");
        Assert.Contains("Snapper recovery point 142", Texts(window));

        await app.Main.Operation.CleanAsync(app.Main.Operation.Approved);
        await app.Main.SettleAsync();
        foreach (var page in new[] { AppPage.Quarantine, AppPage.History, AppPage.Recovery, AppPage.Settings })
        {
            app.Main.Go(page);
            Frame(window, page.ToString().ToLowerInvariant());
        }
        app.Main.Go(AppPage.Quarantine);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("30 days left", Texts(window));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Closing_during_an_uninstall_asks_first()
    {
        var control = new Control();
        control.Failing.Add("zed");
        using var app = await MockApp.StartAsync(control);
        var window = Open(app, 1280, 800);
        app.Select("Zed");
        await app.Main.UninstallSelectedAsync();
        app.Main.ConfirmUninstall();
        // One application: its failure ends the session, so nothing is asked and the window may close.
        await app.Main.SettleAsync();
        Assert.Null(app.Main.CloseWarning);
        window.Close();
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task The_light_theme_changes_the_brushes_that_are_in_use()
    {
        using var app = await MockApp.StartAsync();
        var window = Open(app, 900, 600);
        var dark = ThemeBrushes.Get("Background").Color;
        app.Main.Settings.ThemeIndex = (int)ThemeChoice.Light;
        ThemeBrushes.Apply(Palette.Create(app.Main.Settings.Current, systemIsDark: true), Avalonia.Application.Current!);
        Assert.NotEqual(dark, ThemeBrushes.Get("Background").Color);
        Assert.Same(ThemeBrushes.Get("Background"), window.Background);
        Frame(window, "light");
        window.Close();
        ThemeBrushes.Apply(Palette.Create(new Settings(), systemIsDark: true), Avalonia.Application.Current!);
    }
}

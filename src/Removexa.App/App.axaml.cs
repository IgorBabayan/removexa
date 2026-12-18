using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Removexa.App.Controls;
using Removexa.App.Theme;
using Removexa.App.ViewModels;
using Removexa.App.Views;

namespace Removexa.App;

public sealed class App : Avalonia.Application
{
    /// <summary>Set by <see cref="Program"/> before the interface starts.</summary>
    public static Services? Services { get; set; }

    private MainViewModel? _main;

    public override void Initialize()
    {
        // The brushes must exist before the styles that name them are read.
        ThemeBrushes.Apply(ThemeBrushes.Palette, this);
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Services is { } services)
        {
            services.Icons = new IconCache(services.Engine.Platform, services.Storage.Settings().IconCache);
            _main = new MainViewModel(services);
            var window = new MainWindow { DataContext = _main };
            services.Shell = new DesktopShell(window);
            _main.Settings.Changed += ApplyTheme;
            if (PlatformSettings is { } platform)
            {
                platform.ColorValuesChanged += (_, _) => ApplyTheme();
            }
            ApplyTheme();
            desktop.MainWindow = window;
            _main.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyTheme()
    {
        if (_main is null)
        {
            return;
        }
        var settings = _main.Settings.Current;
        var systemIsDark = PlatformSettings?.GetColorValues().ThemeVariant != PlatformThemeVariant.Light;
        ThemeBrushes.Apply(Palette.Create(settings, systemIsDark), this);
        IconView.Animations = settings.Animations;
    }
}

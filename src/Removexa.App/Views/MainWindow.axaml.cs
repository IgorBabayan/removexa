using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Removexa.App.ViewModels;
using Removexa.Core;

namespace Removexa.App.Views;

public sealed partial class MainWindow : Window
{
    private bool _closeConfirmed;
    private bool _drawn;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, Shortcut, RoutingStrategies.Tunnel);
        Closing += ConfirmClose;
        Opened += (_, _) => RequestAnimationFrame(_ =>
        {
            if (!_drawn && DataContext is MainViewModel main)
            {
                _drawn = true;
                Log.Info($"first frame after {(long)Stopwatch.GetElapsedTime(main.Services.Started).TotalMilliseconds} ms");
            }
        });
    }

    private MainViewModel? Main => DataContext as MainViewModel;

    private ApplicationsView? Applications => this.GetVisualDescendants().OfType<ApplicationsView>().FirstOrDefault();

    /// <summary>Closing in the middle of an uninstall could leave an application half removed, so it is asked first.</summary>
    private void ConfirmClose(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || Main is not { CloseWarning: { } warning } main)
        {
            return;
        }
        e.Cancel = true;
        main.OpenDialog(new ConfirmDialog(main, "Close Removexa?", warning, "Close anyway", () =>
        {
            _closeConfirmed = true;
            Close();
        }));
    }

    private void Shortcut(object? sender, KeyEventArgs e)
    {
        if (Main is not { } main)
        {
            return;
        }
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key == Key.Escape)
        {
            e.Handled = main.Dismiss();
            return;
        }
        // A dialog owns the keyboard until it is answered.
        if (main.Dialog is not null)
        {
            return;
        }
        AppPage? page = (control, e.Key) switch
        {
            (true, Key.D1) => AppPage.Applications,
            (true, Key.D2) => AppPage.Leftovers,
            (true, Key.D3) => AppPage.History,
            (true, Key.D4) => AppPage.Recovery,
            (true, Key.D5) => AppPage.Quarantine,
            (true, Key.OemComma) => AppPage.Settings,
            _ => null,
        };
        if (page is { } target)
        {
            main.Go(target);
            e.Handled = true;
        }
        else if (control && e.Key == Key.F)
        {
            main.Go(AppPage.Applications);
            // The page exists after the next layout pass.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Applications?.FocusSearch());
            e.Handled = true;
        }
        else if ((control && e.Key == Key.R) || e.Key == Key.F5)
        {
            main.RefreshCommand.Execute(null);
            e.Handled = true;
        }
        else if (control && e.Key == Key.Q)
        {
            Close();
            e.Handled = true;
        }
    }
}

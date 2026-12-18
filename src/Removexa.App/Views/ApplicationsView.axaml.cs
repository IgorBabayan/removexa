using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Removexa.App.ViewModels;

namespace Removexa.App.Views;

public sealed partial class ApplicationsView : UserControl
{
    private ApplicationsViewModel? _model;

    public ApplicationsView()
    {
        InitializeComponent();
        // Before the scroll viewer, which would use the arrow keys to scroll.
        Scroller.AddHandler(KeyDownEvent, ListKey, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => ShowOrHideDetails();
        DataContextChanged += (_, _) =>
        {
            if (_model is not null)
            {
                _model.Reveal -= Reveal;
                _model.PropertyChanged -= ModelChanged;
            }
            _model = DataContext as ApplicationsViewModel;
            if (_model is not null)
            {
                _model.Reveal += Reveal;
                _model.PropertyChanged += ModelChanged;
            }
            ShowOrHideDetails();
        };
    }

    /// <summary>Below this width the list needs the whole page, unless something is selected.</summary>
    private const double NarrowWidth = 860;

    private void ModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => ShowOrHideDetails();

    private void ShowOrHideDetails()
    {
        var narrow = Bounds.Width < NarrowWidth;
        Classes.Set("narrow", narrow);
        Details.IsVisible = _model is { ShowDetails: true } model && (!narrow || !model.NothingSelected);
    }

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    private void Reveal(int row) => List.ScrollIntoView(row);

    private void CloseMenus(object? sender, RoutedEventArgs e)
    {
        SourceButton.Flyout?.Hide();
        SortButton.Flyout?.Hide();
    }

    private void ToggleAll(object? sender, PointerPressedEventArgs e) => _model?.ToggleAll();

    private void RowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_model is null || e.Source is not Visual source || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }
        if (source.FindAncestorOfType<Border>(includeSelf: true) is not { } first
            || (first.DataContext ?? (source as StyledElement)?.DataContext) is not AppRow row)
        {
            return;
        }
        var onCheck = source.GetSelfAndVisualAncestors().OfType<Border>().Any(border => Equals(border.Tag, "check"));
        if (onCheck)
        {
            _model.Check(row.App.Id);
        }
        else
        {
            _model.Click(
                row.App.Id,
                toggle: e.KeyModifiers.HasFlag(KeyModifiers.Control),
                extend: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
        // The list takes the keyboard, so the arrow keys continue from this row.
        Scroller.Focus();
        e.Handled = true;
    }

    private void ListKey(object? sender, KeyEventArgs e)
    {
        if (_model is null)
        {
            return;
        }
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Down:
                _model.Step(1, shift);
                break;
            case Key.Up:
                _model.Step(-1, shift);
                break;
            case Key.A when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                _model.SelectAllMatching();
                break;
            case Key.Delete:
                _model.UninstallCommand.Execute(null);
                break;
            case Key.Enter:
                _model.ShowDetails = true;
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}

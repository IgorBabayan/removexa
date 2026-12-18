using Avalonia.Headless.XUnit;
using Removexa.App;
using Removexa.App.ViewModels;
using Removexa.Storage;

namespace Removexa.Tests.App;

public class ViewModelTests
{
    private static void SelectDiscordAndObs(MockApp app)
    {
        var page = app.Main.Applications;
        foreach (var name in new[] { "Discord", "OBS Studio" })
        {
            page.Click(page.Rows.Single(row => row.Name == name).App.Id, toggle: true, extend: false);
        }
        Assert.Equal(2, page.Selection.Count);
    }

    [AvaloniaFact]
    public async Task Lists_and_searches_applications()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Applications;
        Assert.Equal(8, app.Names.Count);
        Assert.DoesNotContain("glibc", app.Names);
        Assert.True(app.Main.Inventory.Live);

        page.SearchText = "valve";
        Assert.Equal(["Steam"], app.Names);
        Assert.True(app.Main.Dismiss());
        Assert.Equal(8, app.Names.Count);

        page.SelectAllMatching();
        Assert.Equal(8, page.Selection.Count);
        Assert.True(page.AllSelected);
        page.Filter(filters => filters with { Components = true });
        Assert.Contains("glibc", app.Names);
        Assert.Null(page.AllSelected);
    }

    [AvaloniaFact]
    public async Task Rows_exist_only_for_what_is_shown_and_follow_the_selection()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Applications;
        var row = page.Rows[2];
        Assert.Same(row, page.Rows[2]);
        Assert.False(row.IsSelected);
        page.Check(row.App.Id);
        Assert.True(row.IsSelected);
        Assert.Equal(2, ((System.Collections.IList)page.Rows).IndexOf(row));
        Assert.True(page.OneSelected);
        Assert.Equal(row.Name, page.Selected?.Name);
        Assert.Contains(page.Facts, fact => fact is { Label: "Removal", Value: "snap remove" } or { Label: "Removal" });
    }

    [AvaloniaFact]
    public async Task Arrow_keys_move_and_extend_the_selection()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Applications;
        var revealed = new List<int>();
        page.Reveal += revealed.Add;
        page.Step(1, extend: false);
        Assert.Equal(1, page.Selection.Count);
        page.Step(1, extend: true);
        page.Step(1, extend: true);
        Assert.Equal(3, page.Selection.Count);
        page.Step(-1, extend: true);
        Assert.Equal(2, page.Selection.Count);
        Assert.Equal([0, 1, 2, 1], revealed);
        page.ClearSelection();
        Assert.True(page.NothingSelected);
    }

    [AvaloniaFact]
    public async Task Clicks_select_one_toggle_and_extend()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Applications;
        var ids = page.Rows.Select(row => row.App.Id).ToList();
        page.Click(ids[1], toggle: false, extend: false);
        page.Click(ids[4], toggle: false, extend: true);
        Assert.Equal(4, page.Selection.Count);
        page.Click(ids[2], toggle: true, extend: false);
        Assert.Equal(3, page.Selection.Count);
        Assert.True(page.SeveralSelected);
        Assert.Equal("3 applications selected", page.SelectionTitle);
        page.Click(ids[6], toggle: false, extend: false);
        Assert.Equal(1, page.Selection.Count);
    }

    [AvaloniaFact]
    public async Task Filters_and_refresh_keep_the_selection()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Applications;
        page.SelectAllMatching();
        page.SearchText = "steam";
        Assert.Equal(["Steam"], app.Names);
        Assert.Equal(8, page.Selection.Count);

        // Only what is really gone leaves the selection.
        app.Control.Removed.Add("steam");
        await app.Main.Inventory.RefreshAsync();
        Assert.Equal(7, page.Selection.Count);
        Assert.Empty(app.Names);
        Assert.Equal("Nothing matches", page.EmptyTitle);
    }

    [AvaloniaFact]
    public async Task Sorting_by_a_column_turns_around_on_the_second_click()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Applications;
        page.SortByCommand.Execute("Size");
        Assert.Equal("Steam", app.Names[0]);
        page.SortByCommand.Execute("Size");
        Assert.NotEqual("Steam", app.Names[0]);
        page.SetPresetCommand.Execute("Large");
        Assert.Equal(["Steam"], app.Names);
        Assert.True(page.PresetLarge);
        page.SourceChoices.First(choice => choice.Label.StartsWith("Flatpak", StringComparison.Ordinal)).Command.Execute(null);
        Assert.Empty(app.Names);
    }

    [AvaloniaFact]
    public async Task The_cached_list_is_shown_before_the_live_one()
    {
        using var app = new MockApp();
        app.Services.Storage.CacheInventory(MockApp.Applications().Take(2));
        var seen = new List<(int Count, bool Live)>();
        app.Main.Inventory.Changed += () => seen.Add((app.Main.Inventory.Apps.Count, app.Main.Inventory.Live));
        await app.Main.Inventory.StartAsync();
        Assert.Contains((2, false), seen);
        Assert.Equal((9, true), seen[^1]);
        Assert.Equal(9, app.Services.Storage.CachedInventory().Count);
    }

    [AvaloniaFact]
    public async Task A_complete_uninstall_with_cleanup_and_restore()
    {
        using var app = await MockApp.StartAsync();
        var main = app.Main;
        app.Select("Spotify");
        await app.UninstallAsync();
        Assert.Equal(AppPage.Leftovers, main.Page);
        Assert.Equal(Phase.AwaitingUserReview, main.Operation.Phase);
        Assert.Equal(["removing spotify...", "done"], main.Operation.Output);

        // High confidence and low risk are preselected; settings and personal data are not.
        Assert.Equal(2, main.Operation.Approved.Count);
        Assert.Equal(4, main.Leftovers.Rows.OfType<LeftoverItemRow>().Count());
        Assert.Single(main.Leftovers.Rows.OfType<LeftoverPersonalRow>());
        Assert.Equal("Remove selected (2)", main.Leftovers.RemoveLabel);
        var cache = Path.Combine(app.Dirs.Cache, "spotify");
        var settings = Path.Combine(app.Dirs.Config, "spotify");
        Assert.True(Directory.Exists(cache));

        main.Leftovers.RemoveCommand.Execute(null);
        var dialog = Assert.IsType<CleanupDialog>(main.Dialog);
        Assert.Null(dialog.Personal);
        dialog.ConfirmCommand.Execute(null);
        await MockApp.Until(() => main.Operation is { Running: false, Phase: Phase.Completed });
        await main.SettleAsync();
        Assert.False(Directory.Exists(cache) || Directory.Exists(Path.Combine(settings, "GPUCache")));
        Assert.True(File.Exists(Path.Combine(settings, "file")));
        Assert.NotNull(main.Leftovers.Report);

        Assert.Equal(2, main.Quarantine.Entries.Count);
        Assert.Equal("2", main.Navigation.First(entry => entry.Page == AppPage.Quarantine).Count);
        Assert.Equal((2, 2), main.History.Sessions[0].LeftoverCounts());
        main.History.Rows[0].Toggle.Execute(null);
        Assert.Contains(main.History.Rows[0].Facts, fact => fact is { Label: "Recovery", Value: "Snapper 142" });

        await main.Quarantine.RestoreAsync(main.Quarantine.Entries, overwrite: false);
        await main.SettleAsync();
        Assert.True(File.Exists(Path.Combine(cache, "file")) && File.Exists(Path.Combine(settings, "GPUCache", "file")));
        Assert.Empty(main.Quarantine.Entries);
        main.Applications.SearchText = string.Empty;
        Assert.DoesNotContain("Spotify", app.Names);
    }

    [AvaloniaFact]
    public async Task Restoring_over_something_that_exists_asks_first()
    {
        using var app = await MockApp.StartAsync();
        var main = app.Main;
        app.Select("Zed");
        await app.UninstallAsync();
        await main.Operation.CleanAsync(main.Operation.Approved);
        await main.SettleAsync();
        var cache = Path.Combine(app.Dirs.Cache, "zed");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "new"), "x");

        var entry = main.Quarantine.Entries.First(entry => entry.Origin.ToString() == cache);
        await main.Quarantine.RestoreAsync([entry], overwrite: false);
        var dialog = Assert.IsType<ConfirmDialog>(main.Dialog);
        Assert.Equal("Replace", dialog.ActionLabel);
        Assert.True(File.Exists(Path.Combine(cache, "new")));
        dialog.ConfirmCommand.Execute(null);
        await main.SettleAsync();
        Assert.True(File.Exists(Path.Combine(cache, "file")) && !File.Exists(Path.Combine(cache, "new")));
    }

    [AvaloniaFact]
    public async Task Deleting_from_quarantine_is_confirmed()
    {
        using var app = await MockApp.StartAsync();
        var main = app.Main;
        app.Select("Zed");
        await app.UninstallAsync();
        await main.Operation.CleanAsync(main.Operation.Approved);
        await main.SettleAsync();
        main.Quarantine.Rows[0].Toggle.Execute(null);
        Assert.True(main.Quarantine.HasSelection);
        main.Quarantine.PurgeSelectedCommand.Execute(null);
        Assert.Equal(2, main.Quarantine.Entries.Count);
        Assert.IsType<ConfirmDialog>(main.Dialog).ConfirmCommand.Execute(null);
        await main.SettleAsync();
        Assert.Single(main.Quarantine.Entries);
        Assert.False(main.Quarantine.HasSelection);
    }

    [AvaloniaFact]
    public async Task Selecting_a_directory_includes_what_is_inside()
    {
        using var app = await MockApp.StartAsync();
        var operation = app.Main.Operation;
        app.Select("Spotify");
        await app.UninstallAsync();
        operation.Approve([]);
        int Toggle(uint id)
        {
            operation.Toggle(id);
            return operation.Approved.Count;
        }

        // 1 is the GPUCache inside the settings directory 2.
        Assert.Equal(1, Toggle(1));
        Assert.Equal(0, Toggle(1));
        Assert.Equal(2, Toggle(2));
        Assert.Equal(0, Toggle(1));
        Assert.Equal(1, Toggle(0));
        Assert.Equal(4000, operation.ApprovedBytes);
    }

    [AvaloniaFact]
    public async Task Leftover_groups_fold_and_categories_filter()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Leftovers;
        Assert.False(page.HasLeftovers);
        app.Select("Spotify");
        await app.UninstallAsync();
        Assert.True(page.Reviewing);
        Assert.Equal(6, page.Rows.Count);
        page.Rows.OfType<LeftoverGroupRow>().Single().Toggle.Execute(null);
        Assert.Single(page.Rows);
        page.Rows.OfType<LeftoverGroupRow>().Single().Toggle.Execute(null);
        page.Categories.First(chip => chip.Label == "Cache (2)").Choose.Execute(null);
        Assert.Equal(3, page.Rows.Count);
        var item = page.Rows.OfType<LeftoverItemRow>().First();
        Assert.False(item.Open);
        item.ToggleEvidence.Execute(null);
        Assert.True(page.Rows.OfType<LeftoverItemRow>().First().Open);
        item.Reveal.Execute(null);
        Assert.Single(app.Shell.Revealed);

        await page.KeepAllCommand.ExecuteAsync(null);
        Assert.Equal(Phase.Completed, app.Main.Operation.Phase);
        Assert.Equal((0, 4), app.Main.Operation.Session!.LeftoverCounts());
    }

    [AvaloniaFact]
    public async Task Escape_cancels_before_anything_happens()
    {
        using var app = await MockApp.StartAsync();
        app.Select("Zed");
        await app.Main.UninstallSelectedAsync();
        Assert.NotNull(app.Main.Dialog);
        Assert.True(app.Main.Dismiss());
        Assert.Equal(AppPage.Applications, app.Main.Page);
        Assert.Null(app.Main.Dialog);
        Assert.Equal(Phase.Idle, app.Main.Operation.Phase);
        Assert.Empty(app.Control.Uninstalls);
    }

    [AvaloniaFact]
    public async Task The_confirmation_shows_what_else_goes_and_what_runs()
    {
        using var app = await MockApp.StartAsync();
        var page = app.Main.Applications;
        page.SearchText = "discord";
        page.SelectAllMatching();
        page.SearchText = "vlc";
        page.SelectAllMatching();
        await app.Main.UninstallSelectedAsync();
        var dialog = Assert.IsType<UninstallDialog>(app.Main.Dialog);
        Assert.True(dialog.Allowed);
        Assert.Contains(dialog.Items, item => item.AlsoRemoves == "Also removes: vlc-plugin-extra");
        var discord = dialog.Items.Single(item => item.Name == "Discord");
        Assert.Equal("Discord is running (process 4242)", discord.Processes.Single().Text);

        await discord.Processes.Single().CloseCommand.ExecuteAsync(null);
        dialog = Assert.IsType<UninstallDialog>(app.Main.Dialog);
        Assert.Empty(dialog.Items.Single(item => item.Name == "Discord").Processes);
    }

    [AvaloniaFact]
    public async Task Without_a_recovery_provider_nothing_is_removed()
    {
        using var app = await MockApp.StartAsync(new Control { ProviderReady = false });
        Assert.Equal(Tone.Warning, app.Main.Protection.Tone);
        Assert.NotNull(app.Main.Recovery.Blocked);
        app.Select("Zed");
        await app.Main.UninstallSelectedAsync();
        Assert.False(Assert.IsType<UninstallDialog>(app.Main.Dialog).Allowed);
        app.Main.ConfirmUninstall();
        await app.Main.SettleAsync();
        Assert.Equal(Phase.Failed, app.Main.Operation.Phase);
        Assert.Empty(app.Control.Uninstalls);
        Assert.Equal(Tone.Danger, app.Main.Operation.Outcome?.Tone);
    }

    [AvaloniaFact]
    public async Task Unsupported_applications_open_no_confirmation()
    {
        using var app = await MockApp.StartAsync();
        app.Select("Own Tool");
        Assert.False(app.Main.Applications.CanUninstall);
        Assert.NotNull(app.Main.Applications.Blocker);
        await app.Main.UninstallSelectedAsync();
        Assert.Null(app.Main.Dialog);
        Assert.Equal(Tone.Danger, app.Main.Toast?.Tone);
    }

    [AvaloniaFact]
    public async Task A_failed_uninstall_asks_whether_to_go_on()
    {
        var control = new Control();
        control.Failing.Add("discord");
        using var app = await MockApp.StartAsync(control);
        var main = app.Main;
        SelectDiscordAndObs(app);
        await main.UninstallSelectedAsync();
        main.ConfirmUninstall();

        await MockApp.Until(() => main.Dialog is FailureQuestionDialog);
        var question = (FailureQuestionDialog)main.Dialog!;
        Assert.Equal("Discord was not removed", question.Title);
        // The engine waits for a real answer.
        Assert.True(main.Dismiss());
        Assert.Same(question, main.Dialog);
        Assert.NotNull(main.CloseWarning);
        question.SkipCommand.Execute(null);
        await main.SettleAsync();
        Assert.Equal(["discord", "obs-studio"], control.Uninstalls);
        Assert.Equal(Phase.AwaitingUserReview, main.Operation.Phase);
        Assert.Null(main.CloseWarning);
        Assert.Equal(Tone.Danger, main.Operation.Items.Single(item => item.Name == "Discord").Status.Tone);
    }

    [AvaloniaFact]
    public async Task Stopping_a_batch_at_the_question_removes_nothing_more()
    {
        var control = new Control();
        control.Failing.Add("discord");
        using var app = await MockApp.StartAsync(control);
        var main = app.Main;
        SelectDiscordAndObs(app);
        await main.UninstallSelectedAsync();
        main.ConfirmUninstall();
        await MockApp.Until(() => main.Dialog is FailureQuestionDialog);
        ((FailureQuestionDialog)main.Dialog!).StopCommand.Execute(null);
        await main.SettleAsync();
        Assert.Equal(["discord"], control.Uninstalls);
        Assert.Null(main.Dialog);
        Assert.True(main.Operation.Phase.IsFinal());
    }

    [AvaloniaFact]
    public async Task A_second_operation_waits_for_the_review_of_the_first()
    {
        using var app = await MockApp.StartAsync();
        app.Select("Zed");
        await app.UninstallAsync();
        app.Main.Go(AppPage.Applications);
        app.Select("Steam");
        await app.Main.UninstallSelectedAsync();
        Assert.Null(app.Main.Dialog);
        Assert.Contains("Finish the current operation first", app.Main.Toast?.Text, StringComparison.Ordinal);
        Assert.Equal(["zed"], app.Control.Uninstalls);
    }

    [AvaloniaFact]
    public async Task An_unfinished_operation_is_offered_again_after_a_restart()
    {
        using var app = await MockApp.StartAsync();
        app.Select("Zed");
        await app.UninstallAsync();
        Assert.Equal(Phase.AwaitingUserReview, app.Main.History.Resumable()?.Phase);

        // A new start of the program with the same data.
        var second = new MainViewModel(app.Services);
        second.Start();
        await second.SettleAsync();
        Assert.Contains("Zed", second.Applications.ResumeHint, StringComparison.Ordinal);
        await second.Applications.ResumeCommand.ExecuteAsync(null);
        Assert.Equal(Phase.AwaitingUserReview, second.Operation.Phase);
        Assert.Equal(4, second.Operation.Leftovers().Count());
        Assert.Equal(2, second.Operation.Approved.Count);
    }

    [AvaloniaFact]
    public async Task History_is_cleared_only_after_a_confirmation()
    {
        using var app = await MockApp.StartAsync();
        app.Select("Zed");
        await app.UninstallAsync();
        await app.Main.Operation.CleanAsync(new HashSet<uint>());
        await app.Main.SettleAsync();
        Assert.True(app.Main.History.CanClear);
        app.Main.History.ClearCommand.Execute(null);
        Assert.Single(app.Main.History.Sessions);
        Assert.IsType<ConfirmDialog>(app.Main.Dialog).ConfirmCommand.Execute(null);
        await app.Main.SettleAsync();
        Assert.True(app.Main.History.IsEmpty);
    }

    [AvaloniaFact]
    public async Task Recovery_points_are_listed_on_request()
    {
        using var app = await MockApp.StartAsync();
        var card = Assert.Single(app.Main.Recovery.Cards);
        Assert.Equal("In use", card.State.Text);
        Assert.Null(card.Points);
        await card.List.ExecuteAsync(null);
        card = Assert.Single(app.Main.Recovery.Cards);
        Assert.Equal("142", Assert.Single(card.Points!).Id);
        await card.Copy.ExecuteAsync(null);
        Assert.Equal(["1. Compare first: snapper -c root status <number>..0"], app.Shell.Copied);
        Assert.Null(RecoveryViewModel.RestoreProgram(RecoveryKind.Btrfs));
    }

    [AvaloniaFact]
    public async Task Settings_are_applied_and_saved()
    {
        using var app = await MockApp.StartAsync();
        var settings = app.Main.Settings;
        var changes = 0;
        settings.Changed += () => changes++;
        settings.ThemeIndex = (int)ThemeChoice.Light;
        settings.ScanModeIndex = 1;
        settings.ScanModeIndex = 1;
        Assert.Equal(2, changes);
        Assert.True(app.Services.ScanOptions.Value.Extended);
        Assert.Equal(ThemeChoice.Light, app.Services.Storage.Settings().Theme);

        // Values stay inside their limits.
        for (var i = 0; i < 40; i++)
        {
            settings.StepWorkersCommand.Execute("1");
        }
        Assert.Equal(16, settings.Current.ScanWorkers);
        Assert.Equal(16, app.Services.ScanOptions.Value.Workers);
        settings.StepIconsCommand.Execute("1");
        Assert.Equal("512", settings.Icons);
        settings.StepRetentionCommand.Execute("-1");
        Assert.Equal("29 days", settings.RetentionText);

        app.Shell.Folders.Add(app.Dirs.Home);
        await settings.AddExcludedCommand.ExecuteAsync(null);
        await settings.AddExcludedCommand.ExecuteAsync(null);
        Assert.Equal([app.Dirs.Home], app.Services.ScanOptions.Value.Excluded);
        settings.ExcludedDirs.Single().Remove.Execute(null);
        Assert.Empty(app.Services.Storage.Settings().ExcludedDirs);

        await settings.ChangeLocationCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(app.Dirs.Home, "Removexa Quarantine"), settings.QuarantineLocation);
        settings.DefaultLocationCommand.Execute(null);
        Assert.False(settings.HasCustomLocation);
    }

    [AvaloniaFact]
    public async Task Updates_are_checked_on_request_and_downloads_are_verified()
    {
        using var app = await MockApp.StartAsync();
        var settings = app.Main.Settings;
        Assert.Equal(UpdateStage.Idle, settings.Stage);
        await settings.CheckUpdatesAsync(quiet: false);
        Assert.Equal("Version 0.1.0 is the latest", settings.UpdateText);

        app.Control.Update = new Update("9.9.9", "https://github.com/IgorBabayan/removexa/releases/tag/v9.9.9");
        await settings.CheckUpdatesAsync(quiet: true);
        Assert.True(settings.UpdateAvailable);
        Assert.Contains("9.9.9", app.Main.Toast?.Text, StringComparison.Ordinal);
        await settings.DownloadAsync();
        Assert.True(settings.UpdateDownloaded);
        settings.ShowDownloadCommand.Execute(null);
        Assert.EndsWith("removexa-update", app.Shell.Revealed.Single(), StringComparison.Ordinal);

        app.Control.Update = new Update("9.9.8", "https://example.invalid");
        await settings.CheckUpdatesAsync(quiet: false);
        await settings.DownloadAsync();
        Assert.Equal(UpdateStage.Failed, settings.Stage);
        Assert.Equal("The signature of the download is not valid", settings.UpdateText);
    }

    [AvaloniaFact]
    public async Task Reports_do_not_contain_the_home_directory()
    {
        using var app = await MockApp.StartAsync();
        Directory.CreateDirectory(app.Services.Logs);
        var home = app.Dirs.Home;
        File.WriteAllLines(
            Path.Combine(app.Services.Logs, "removexa.log"),
            Enumerable.Range(0, 500).Select(i => $"{i} read {home}/.config/x"));
        app.Shell.SaveTarget = Path.Combine(home, "report.txt");
        await app.Main.Settings.ExportCommand.ExecuteAsync(null);
        var report = File.ReadAllText(app.Shell.SaveTarget);
        Assert.Contains("499 read ~/.config/x", report, StringComparison.Ordinal);
        Assert.DoesNotContain("\n99 read", report, StringComparison.Ordinal);
        Assert.DoesNotContain(home, report, StringComparison.Ordinal);
        Assert.Contains("Snapper: ready = True", report, StringComparison.Ordinal);
        Assert.Contains("Pacman: 5", report, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Pages_and_messages()
    {
        using var app = await MockApp.StartAsync();
        var main = app.Main;
        foreach (var page in Enum.GetValues<AppPage>())
        {
            main.ShowCommand.Execute(page.ToString());
            Assert.Equal(page, main.Page);
            Assert.NotNull(main.Current);
        }
        Assert.Same(main.Settings, main.Current);
        Assert.Equal("Settings", main.Navigation.Single(entry => entry.Active).Label);
        Assert.Equal("Protected mode", main.Protection.Text);
        Assert.False(main.Running);
        Assert.False(main.Operation.HasSession);

        main.ShowToast(Tone.Accent, "saved");
        Assert.Equal(IconKind.CircleCheck, main.Toast?.Icon);
        Assert.True(main.Dismiss());
        Assert.Null(main.Toast);
        Assert.False(main.Dismiss());
    }
}

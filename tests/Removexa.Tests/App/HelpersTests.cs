using System.Security.Cryptography;
using System.Text;
using Avalonia.Headless.XUnit;
using Removexa.App;
using Removexa.App.Controls;
using Removexa.App.Theme;
using Removexa.App.ViewModels;
using Removexa.Storage;

namespace Removexa.Tests.App;

public class HelpersTests
{
    [Fact]
    public void Text_and_warnings_are_readable_in_every_theme()
    {
        foreach (var theme in new[] { ThemeChoice.Dark, ThemeChoice.Light })
        {
            foreach (var accent in Enum.GetValues<Accent>())
            {
                var palette = Palette.Create(new Settings { Theme = theme, Accent = accent }, systemIsDark: false);
                foreach (var background in new[] { palette.Background, palette.Surface, palette.Sidebar })
                {
                    foreach (var color in new[] { palette.Text, palette.Muted, palette.Accent, palette.Danger, palette.Warning })
                    {
                        Assert.True(Palette.Contrast(color, background) >= 4.5, $"{theme} {accent}: {color} on {background}");
                    }
                }
                Assert.True(Palette.Contrast(palette.OnFill, palette.DangerButton) >= 4.5);
            }
        }
    }

    [Fact]
    public void The_system_theme_follows_the_desktop_and_density_sets_the_row_height()
    {
        Assert.True(Palette.Create(new Settings(), systemIsDark: true).Dark);
        Assert.False(Palette.Create(new Settings(), systemIsDark: false).Dark);
        Assert.True(Palette.Create(new Settings { Theme = ThemeChoice.Dark }, systemIsDark: false).Dark);
        Assert.Equal(38, Palette.Create(new Settings { Density = Density.Compact }, true).RowHeight);
        Assert.Equal(15, Palette.Create(new Settings(), true).Named().Count());
    }

    [Fact]
    public void Small_texts()
    {
        Assert.Equal("2:05", Ui.Elapsed(125));
        Assert.Equal("0:00", Ui.Elapsed(0));
        Assert.Equal("-2.0 MB", Ui.SignedSize(-2_000_000));
        Assert.Equal(Util.FormatSize(3_000), Ui.SignedSize(3_000));
        Assert.Equal("Z", Ui.Letter("zed"));
        Assert.Equal("7", Ui.Letter("(7-Zip)"));
        Assert.Equal("?", Ui.Letter("--"));
        Assert.Equal(Ui.AvatarColor("Steam"), Ui.AvatarColor("Steam"));
        Assert.Equal(Tone.Danger, Ui.StatusTone(ItemStatus.Failed));
    }

    [Fact]
    public void Days_left_in_quarantine()
    {
        const long Day = 86_400;
        Assert.Equal("30 days left", QuarantineViewModel.DaysLeft(1000, 1000, 30));
        Assert.Equal("1 day left", QuarantineViewModel.DaysLeft(0, 29 * Day + 5, 30));
        Assert.Equal("Expired", QuarantineViewModel.DaysLeft(0, 30 * Day, 30));
        Assert.Equal("Expired", QuarantineViewModel.DaysLeft(0, 90 * Day, 30));
    }

    [Theory]
    [InlineData(Phase.AnalyzingApplications, 0)]
    [InlineData(Phase.CreatingRecoveryPoint, 1)]
    [InlineData(Phase.Uninstalling, 2)]
    [InlineData(Phase.RebootRequired, 2)]
    [InlineData(Phase.ScanningLeftovers, 3)]
    [InlineData(Phase.AwaitingUserReview, 4)]
    [InlineData(Phase.Cleaning, 4)]
    [InlineData(Phase.Completed, 5)]
    [InlineData(Phase.PartiallyCompleted, 5)]
    [InlineData(Phase.Failed, 1)]
    public void Every_phase_has_its_step(Phase phase, int expected) =>
        Assert.Equal(expected, OperationViewModel.Step(new Session { Phase = phase }));

    [Fact]
    public void A_failure_after_the_recovery_point_belongs_to_the_uninstall_step()
    {
        var point = new RecoveryPoint { Reference = new RecoveryRef(RecoveryKind.Snapper, "1") };
        Assert.Equal(2, OperationViewModel.Step(new Session { Phase = Phase.Cancelled, Recovery = point }));
    }

    [AvaloniaFact]
    public void Every_icon_of_the_interface_is_there_and_has_shapes()
    {
        foreach (var kind in Enum.GetValues<IconKind>().Where(kind => kind != IconKind.None))
        {
            var geometry = IconShapes.Get(kind);
            Assert.True(geometry is not null, $"{kind} ({IconShapes.FileName(kind)}.svg) is missing");
            Assert.True(geometry.Bounds is { Right: <= 24, Bottom: <= 24 } bounds && Math.Max(bounds.Width, bounds.Height) > 6, kind.ToString());
        }
        Assert.Equal("trash-2", IconShapes.FileName(IconKind.Trash2));
        Assert.Equal("layout-grid", IconShapes.FileName(IconKind.LayoutGrid));
        Assert.Null(IconShapes.Get(IconKind.None));
    }

    [AvaloniaFact]
    public void Icon_shapes_are_read_from_every_element_that_the_icons_use()
    {
        const string Svg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
              <path d="M4 4h4" /><circle cx="12" cy="12" r="3" /><rect x="2" y="2" width="20" height="8" rx="2" />
              <line x1="1" y1="1" x2="5" y2="5" /><polyline points="1 2 3 4 5 6" />
            </svg>
            """;
        var group = Assert.IsType<Avalonia.Media.GeometryGroup>(IconShapes.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Svg))));
        Assert.Equal(5, group.Children.Count);
    }

    [Fact]
    public void The_icon_cache_drops_what_was_not_used_for_the_longest_time()
    {
        var cache = new LruCache<string, int>(2);
        Assert.Empty(cache.Set("a", 1));
        Assert.Empty(cache.Set("b", 2));
        Assert.True(cache.TryGet("a", out var value) && value == 1);
        Assert.Equal([2], cache.Set("c", 3));
        Assert.False(cache.TryGet("b", out _));
        cache.Capacity = 1;
        Assert.Equal([1], cache.Trim());
        Assert.Equal([3], cache.RemoveWhere(key => key == "c"));
        Assert.Equal(0, cache.Count);
    }

    [AvaloniaFact]
    public void Icons_are_decoded_from_png_and_svg_and_broken_files_are_ignored()
    {
        using var temp = new TempDir();
        var png = temp.Path("icon.png");
        File.WriteAllBytes(png, Removexa.Windows.Png.Encode(new byte[8 * 8 * 4], 8, 8));
        using var bitmap = IconCache.Decode(png);
        Assert.NotNull(bitmap);
        var svg = temp.Write("icon.svg", """<svg xmlns="http://www.w3.org/2000/svg" width="48" height="24"><rect width="48" height="24" fill="red"/></svg>""");
        using var vector = IconCache.Decode(svg);
        Assert.Equal(96, vector?.PixelSize.Width);
        Assert.Null(IconCache.Decode(temp.Write("icon.xpm", "/* XPM */")));
        Assert.Null(IconCache.Decode(temp.Path("missing.png")));
    }

    [Fact]
    public void Versions_and_package_names_of_updates()
    {
        Assert.Equal((1u, 2u, 3u), GitHubUpdater.ParseVersion("1.2.3"));
        Assert.Equal((0u, 10u, 0u), GitHubUpdater.ParseVersion("0.10.0"));
        Assert.Null(GitHubUpdater.ParseVersion("1.2"));
        Assert.Null(GitHubUpdater.ParseVersion("1.2.x"));
        Assert.True(GitHubUpdater.ParseVersion("0.10.0")!.Value.CompareTo(GitHubUpdater.ParseVersion("0.9.9")!.Value) > 0);
        Assert.Equal("win-x64-setup.exe", GitHubUpdater.PackageSuffix(Family.Windows, false));
        Assert.Equal("linux-x64.AppImage", GitHubUpdater.PackageSuffix(Family.Debian, true));
        Assert.Equal("linux-x64.deb", GitHubUpdater.PackageSuffix(Family.Debian, false));
        Assert.Equal("linux-x64.rpm", GitHubUpdater.PackageSuffix(Family.Fedora, false));
        Assert.Equal("linux-x64.tar.gz", GitHubUpdater.PackageSuffix(Family.Arch, false));
    }

    [Fact]
    public void Checksums_are_found_by_the_exact_file_name()
    {
        var hash = new string('a', 64);
        var sums = Encoding.UTF8.GetBytes($"{new string('b', 64)}  other-removexa.deb\n{hash} *removexa.deb\n");
        Assert.Equal(hash, GitHubUpdater.Checksum(sums, "removexa.deb"));
        Assert.Null(GitHubUpdater.Checksum(sums, "removexa.rpm"));
    }

    [Fact]
    public void Signatures_of_updates_are_verified_with_the_public_key()
    {
        var message = "sums"u8.ToArray();
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        // The form that `openssl dgst -sha256 -sign` and `base64` write.
        var signature = Encoding.ASCII.GetBytes(Convert.ToBase64String(
            ecdsa.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), Base64FormattingOptions.InsertLineBreaks) + "\n");
        GitHubUpdater.Verify(key, message, signature);
        Assert.Throws<UpdateException>(() => GitHubUpdater.Verify(key, "other"u8, signature));

        using var rsa = RSA.Create(2048);
        var rsaKey = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        var rsaSignature = Encoding.ASCII.GetBytes(Convert.ToBase64String(
            rsa.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
        GitHubUpdater.Verify(rsaKey, message, rsaSignature);
        Assert.Throws<UpdateException>(() => GitHubUpdater.Verify(rsaKey, message, signature));
        Assert.Throws<UpdateException>(() => GitHubUpdater.Verify("not a key", message, signature));
        Assert.Throws<UpdateException>(() => GitHubUpdater.Verify(key, message, "not base64!"u8));
    }

    [Fact]
    public void The_log_is_rotated_when_it_is_large()
    {
        using var temp = new TempDir();
        var log = temp.Write("removexa.log", "small");
        Logging.Rotate(log);
        var old = temp.Path("removexa.old.log");
        Assert.False(File.Exists(old));
        File.WriteAllBytes(log, new byte[2_000_001]);
        Logging.Rotate(log);
        Assert.True(File.Exists(old) && !File.Exists(log));
        Assert.True(Logging.IsEnabled(LogLevel.Debug, verbose: true));
        Assert.False(Logging.IsEnabled(LogLevel.Debug, verbose: false));
        Assert.True(Logging.IsEnabled(LogLevel.Warn, verbose: false));
    }

    [Fact]
    public void A_second_copy_does_not_get_the_lock()
    {
        using var temp = new TempDir();
        using var first = Program.Lock(temp.Path("lock"));
        Assert.NotNull(first);
        Assert.Null(Program.Lock(temp.Path("lock")));
        first.Dispose();
        using var again = Program.Lock(temp.Path("lock"));
        Assert.NotNull(again);
    }

    [Fact]
    public void The_version_is_three_numbers() => Assert.NotNull(GitHubUpdater.ParseVersion(Program.Version));
}

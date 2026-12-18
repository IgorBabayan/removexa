// The parts of the Windows support that only read text and bytes. They run on every system.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Removexa.Windows;

namespace Removexa.Tests.Windows;

public class WindowsLogicTests
{
    private const string Code = "{23170f69-40c1-2702-2501-000001000000}";

    [Fact]
    public void Product_codes()
    {
        Assert.Equal(Code.ToUpperInvariant(), WinCommand.MsiCommand($"MsiExec.exe /X{Code}"));
        Assert.Equal(Code.ToUpperInvariant(), WinCommand.MsiCommand($"\"C:\\Windows\\System32\\msiexec.exe\" /i {Code}"));
        Assert.Null(WinCommand.MsiCommand($@"C:\x\setup.exe /msiexec {Code}"));
        Assert.Null(WinCommand.MsiCommand("MsiExec.exe /X{nonsense}"));
        Assert.Null(WinCommand.ProductCode("{23170F69-40C1-2702-2501-00000100000Z}"));
        Assert.Null(WinCommand.ProductCode("23170F69-40C1-2702-2501-000001000000"));
    }

    [Fact]
    public void Exit_codes_keep_their_meaning()
    {
        Assert.True(WinRemoval.Report(3010).RebootRequired);
        Assert.True(WinRemoval.Report(1641).RebootRequired);
        Assert.False(WinRemoval.Report(0).RebootRequired);
        Assert.Equal(PlatformErrorKind.Cancelled, Assert.Throws<PlatformException>(() => WinRemoval.Report(1602)).Kind);
        Assert.Equal(PlatformErrorKind.Locked, Assert.Throws<PlatformException>(() => WinRemoval.Report(1618)).Kind);
        Assert.Equal(5, WinRemoval.Report(5).ExitCode);
    }

    [Fact]
    public void Families_include_orphans_but_not_browsers()
    {
        var family = new WinProcesses.Family(10);
        family.Update(
        [
            new ProcessEntry(11, 10, "Au_.exe"),
            new ProcessEntry(12, 11, "msedge.exe"),
            new ProcessEntry(13, 11, "helper.exe"),
            new ProcessEntry(20, 1, "x"),
        ]);
        family.Update([new ProcessEntry(14, 13, "late.exe")]);
        Assert.Equal([11, 13, 14], family.WaitList().Order());
    }

    [Fact]
    public void Programs_and_commands_below_a_directory()
    {
        Assert.False(WinProcesses.IsBelow(@"C:\AppX\a.exe", @"C:\App"));
        Assert.True(WinProcesses.IsBelow(@"C:\APP\a.exe", @"C:\App\"));
        const string directory = @"C:\Program Files\Foo";
        Assert.True(WinTraces.StartsBelow("\"C:\\program files\\foo\\a.exe\" -x", directory));
        Assert.True(WinTraces.StartsBelow(@"\??\C:\Program Files\Foo\driver.sys", directory));
        Assert.False(WinTraces.StartsBelow(@"C:\Program Files\Foobar\a.exe", directory));
        Assert.False(WinTraces.StartsBelow("cmd /c \"C:\\Program Files\\Foo\\a.exe\"", directory));
    }

    [Fact]
    public void Registry_paths_round_trip()
    {
        foreach (var wow64 in new[] { false, true })
        {
            var path = new RegistryPath(Hive.LocalMachine, $@"{Arp.Uninstall}\x", wow64);
            Assert.Equal(path, Arp.ParsePath(Arp.PathText(path)));
        }
        Assert.Null(Arp.ParsePath(@"HKCR\x"));
        Assert.Equal(Hive.CurrentUser, Arp.ParsePath(@"HKEY_CURRENT_USER\Software\X")!.Hive);
    }

    [Fact]
    public void Uninstall_entries_are_read_carefully()
    {
        Assert.Equal(Util.UnixFromDate(2024, 11, 5), Arp.ParseDate("20241105"));
        Assert.Null(Arp.ParseDate("11/5/2024"));
        Assert.Null(Arp.ParseDate("20241345"));
        Assert.Equal("Discord", Arp.ProgramName(@"C:\x\Discord.exe,0"));
        Assert.Null(Arp.ProgramName(@"C:\x\unins000.exe"));
        Assert.Null(Arp.ProgramName(@"C:\x\icon.ico"));
        Assert.True(Arp.IsRuntime("Microsoft Visual C++ 2022 X64 Minimum Runtime"));
        Assert.False(Arp.IsRuntime("Microsoft .NET SDK 10.0.100"));
        Assert.False(Arp.IsRuntime("VLC media player"));
        Assert.Equal(@"C:\Program Files\VLC", Arp.CleanPath("\"C:\\Program Files\\VLC\\\""));
        Assert.Equal(("C:\\x\\a.exe", -101), IconExtractor.Split("C:\\x\\a.exe,-101"));
        Assert.Equal(("C:\\x\\a, b.exe", 0), IconExtractor.Split("C:\\x\\a, b.exe"));
    }

    [Fact]
    public void Reads_chocolatey_packages_and_their_registration()
    {
        static string Nuspec(string id, string title, string more) =>
            $"<package><metadata><id>{id}</id><version>3.0.21</version><title>{title}</title><authors>A &amp; B</authors>{more}</metadata></package>";

        using var temp = new TempDir();
        temp.Write("lib/vlc.install/vlc.install.nuspec", Nuspec("vlc.install", "VLC media player (Install)", ""));
        temp.Write("lib/vlc/vlc.nuspec", Nuspec("vlc", "VLC", "<dependency id=\"vlc.install\" />"));
        temp.Write("lib/broken/other.nuspec", "");
        temp.Write(
            ".chocolatey/vlc.install.3.0.21/.registry",
            @"<keys><key><KeyPath><![CDATA[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VLC media player]]></KeyPath></key></keys>");
        var apps = Chocolatey.List(temp.Root).OrderBy(app => app.PackageId, StringComparer.Ordinal).ToList();
        Assert.Equal(2, apps.Count);
        Assert.Equal(AppKind.Component, apps[0].Kind);
        Assert.Equal(("VLC media player", "A & B"), (apps[1].Name, apps[1].Publisher));
        Assert.Equal(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VLC media player", apps[1].RegistryKey);
        Assert.Null(Chocolatey.Parse("--force", Nuspec("x", "x", "")));
        Assert.NotNull(Chocolatey.Parse("chocolatey", Nuspec("chocolatey", "Chocolatey", ""))!.Protected);
    }

    [Fact]
    public void Reads_scoop_manifests()
    {
        using var temp = new TempDir();
        temp.Dir("apps/scoop/current");
        temp.Write(
            "apps/vlc/current/manifest.json",
            """{"version":"3.0.21","bin":["vlc.exe",["x\\y.exe","z"]],"shortcuts":[["vlc.exe","VideoLAN\\VLC media player"]]}""");
        var apps = Scoop.List(temp.Root, global: false);
        var app = Assert.Single(apps);
        Assert.Equal("VLC media player", app.Name);
        Assert.Equal(["vlc", "y"], app.Executables);
        Assert.True(app.IsRemovable);
        Assert.False(Scoop.List(temp.Root, global: true)[0].IsRemovable);
        using var single = JsonDocument.Parse("\"bin\\\\tool.exe\"");
        Assert.Equal(["tool"], Scoop.Programs(single.RootElement));
    }

    [Fact]
    public void Store_packages_come_with_the_names_of_their_manifest()
    {
        const string manifest =
            "<Package><Properties><DisplayName>ms-resource:AppName</DisplayName>"
            + "<PublisherDisplayName>Contoso</PublisherDisplayName><Logo>Assets\\Logo.png</Logo></Properties></Package>";
        var line = "Contoso.Notes\tContoso.Notes_8wekyb\tContoso.Notes_1.2.0.0_x64__8wekyb\t1.2.0.0\t\tFalse\tFalse\tFalse\tStore";
        var app = Msix.ParseLine(line, _ => manifest, (_, _, _) => "Notes")!;
        Assert.Equal(("Contoso.Notes", "Contoso.Notes_8wekyb", "1.2.0.0"), (app.Name, app.PackageId, app.Version));
        Assert.Equal(new UninstallMethod.Msix("Contoso.Notes_1.2.0.0_x64__8wekyb"), app.Method);
        Assert.True(app.IsRemovable && !app.NeedsElevation && app.Kind == AppKind.Application);

        using var temp = new TempDir();
        var located = line.Replace("\t\tFalse", $"\t{temp.Root}\tFalse", StringComparison.Ordinal);
        var named = Msix.ParseLine(located, _ => manifest, (_, _, key) => key == "ms-resource:AppName" ? "Notes" : null)!;
        Assert.Equal(("Notes", "Contoso", temp.Root), (named.Name, named.Publisher, named.InstallPath));
        Assert.NotNull(named.InstalledAt);
        // A text that cannot be resolved is not shown as it is.
        Assert.Equal("Contoso.Notes", Msix.ParseLine(located, _ => manifest, (_, _, _) => null)!.Name);

        var system = Msix.ParseLine("Windows.Shell\tf\tn\t1\t\tFalse\tFalse\tFalse\tSystem", _ => null, (_, _, _) => null)!;
        Assert.True(system.Protected is not null && system.Kind == AppKind.Component);
        var framework = Msix.ParseLine("Microsoft.VCLibs\tf\tn\t1\t\tTrue\tFalse\tFalse\tStore", _ => null, (_, _, _) => null)!;
        Assert.Equal(AppKind.Component, framework.Kind);
        Assert.Null(Msix.ParseLine("", _ => null, (_, _, _) => null));

        var logo = temp.Write(Path.Combine("Assets", "Logo.scale-200.png"));
        Assert.Equal(logo, Msix.LogoFile(temp.Path(Path.Combine("Assets", "Logo.png"))));
        Assert.Null(Msix.LogoFile(temp.Path(Path.Combine("Assets", "Missing.png"))));
    }

    [Fact]
    public void System_restore_configuration_is_explained()
    {
        Assert.True(SystemRestore.Readiness(null, 1).Ready);
        Assert.Contains("policy", SystemRestore.Readiness(1, 1).Detail);
        Assert.Contains("System Protection is off", SystemRestore.Readiness(null, 0).Detail);
        Assert.False(SystemRestore.Readiness(null, null).Ready);
        Assert.Equal(RecoveryErrorKind.NotConfigured, SystemRestore.Classify("The service cannot be started because it is disabled").Kind);
        Assert.Equal(RecoveryErrorKind.Failed, SystemRestore.Classify("Access is denied\nat line 1").Kind);
    }

    [Fact]
    public void Restore_points_are_listed_with_their_time()
    {
        Assert.Equal(3723, SystemRestore.ParseCimTime("19700101010203.000000-000"));
        Assert.Equal(0, SystemRestore.ParseCimTime("19700101010000.000000+060"));
        Assert.Null(SystemRestore.ParseCimTime("nonsense"));
        var points = SystemRestore.ParseList(
            "12\t20261217190105.000000-000\tRemovexa: before removing VLC\r\n\r\nheader\twithout\tnumber\r\n13\t20261218000000.000000-000\tWindows Update\r\n");
        Assert.Equal(["12", "13"], points.Select(point => point.Reference.Id));
        Assert.Equal("Removexa: before removing VLC", points[0].Description);
        Assert.Equal(Util.UnixFromDate(2026, 12, 17) + 19 * 3600 + 65, points[0].CreatedAt);
    }

    [Fact]
    public void Task_definitions_name_their_programs()
    {
        const string xml = "<Task><Actions><Exec><Command>C:\\App\\update.exe</Command></Exec><Exec><Command>\"C:\\Other\\x.exe\"</Command></Exec></Actions></Task>";
        string[] expected = ["C:\\App\\update.exe", "\"C:\\Other\\x.exe\""];
        Assert.Equal(expected, WinTraces.TaskCommands(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(expected, WinTraces.TaskCommands([0xff, 0xfe, .. Encoding.Unicode.GetBytes(xml)]));
    }

    /// <summary>A shortcut as the documented format describes it, with or without the UTF-16 copy of the path.</summary>
    private static byte[] Shortcut(string path, bool unicode, bool withIdList = true)
    {
        var data = new MemoryStream();
        var header = new byte[0x4C];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x4C);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (withIdList ? 0x1u : 0u) | 0x2u | 0x80u);
        data.Write(header);
        if (withIdList)
        {
            data.Write([6, 0, 4, 0, 1, 2, 0, 0]);
        }
        var narrow = Encoding.Latin1.GetBytes(unicode ? "C:\\SHORT~1\\a.exe" : path).Append((byte)0).ToArray();
        var wide = unicode ? Encoding.Unicode.GetBytes(path + "\0") : [];
        var headerSize = unicode ? 0x24 : 0x1C;
        var info = new byte[headerSize + narrow.Length + 1 + wide.Length + (unicode ? 2 : 0)];
        BinaryPrimitives.WriteUInt32LittleEndian(info, (uint)info.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(4), (uint)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(16), (uint)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(24), (uint)(headerSize + narrow.Length));
        narrow.CopyTo(info, headerSize);
        if (unicode)
        {
            var start = headerSize + narrow.Length + 1;
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(28), (uint)start);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(32), (uint)(start + wide.Length));
            wide.CopyTo(info, start);
        }
        data.Write(info);
        return data.ToArray();
    }

    [Fact]
    public void Shortcuts_tell_their_target_without_being_resolved()
    {
        Assert.Equal(@"C:\Program Files\Foo\a.exe", ShellLink.Target(Shortcut(@"C:\Program Files\Foo\a.exe", unicode: false)));
        Assert.Equal(@"C:\Programme\Füße\a.exe", ShellLink.Target(Shortcut(@"C:\Programme\Füße\a.exe", unicode: true)));
        Assert.Equal(@"C:\x\a.exe", ShellLink.Target(Shortcut(@"C:\x\a.exe", unicode: false, withIdList: false)));
        Assert.Null(ShellLink.Target("not a shortcut"u8));
        Assert.Null(ShellLink.Target(new byte[0x4C]));
        var cut = Shortcut(@"C:\x\a.exe", unicode: false);
        Assert.Null(ShellLink.Target(cut.AsSpan(0, cut.Length - 8)));
        using var temp = new TempDir();
        Assert.Null(ShellLink.Target(temp.Path("missing.lnk")));
    }

    [Fact]
    public void Icons_are_written_as_valid_png_files()
    {
        byte[] pixels = [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 0, 9, 8, 7, 6];
        var png = Png.Encode(pixels, 2, 2);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], png.Take(8));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        // The data chunk follows the header chunk of 13 bytes: length, name, content, checksum.
        var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        Assert.Equal("IDAT", Encoding.ASCII.GetString(png, 37, 4));
        using var data = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
        var rows = new MemoryStream();
        data.CopyTo(rows);
        Assert.Equal([0, .. pixels[..8], 0, .. pixels[8..]], rows.ToArray());
        Assert.Equal("IEND", Encoding.ASCII.GetString(png, png.Length - 8, 4));
        Assert.Throws<ArgumentException>(() => Png.Encode(pixels, 3, 2));
    }

    [WindowsFact]
    public void Splits_program_and_arguments()
    {
        string[] existing = [@"C:\Program Files\VLC\uninstall.exe", @"C:\x\u.exe"];
        var system = WinCommand.SystemDirectory();
        CommandLine Run(string line) =>
            WinCommand.Parse(line, path => existing.Contains(path) || path.StartsWith(system, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(new CommandLine(existing[0], @"/S _?=C:\a b"), Run("\"C:\\Program Files\\VLC\\uninstall.exe\" /S _?=C:\\a b"));
        Assert.Equal(new CommandLine(existing[0], "/S"), Run(@"C:\Program Files\VLC\uninstall.exe /S"));
        Assert.Equal(new CommandLine(existing[1], ""), Run(@"C:\x\u.exe"));
        var tool = Run("rundll32.exe shell32.dll,Control");
        Assert.EndsWith(@"system32\rundll32.exe", tool.Program.ToLowerInvariant());
        Assert.Equal("shell32.dll,Control", tool.Arguments);
        Assert.Contains("does not exist", Assert.Throws<FormatException>(() => Run(@"C:\gone\u.exe /S")).Message);
        Assert.Throws<FormatException>(() => Run(@"relative\u.exe"));
        Assert.Throws<FormatException>(() => Run("\"C:\\x\\u.exe"));
        Assert.Throws<FormatException>(() => Run(""));
        Assert.Equal($@"{Environment.GetEnvironmentVariable("SystemRoot")}\x", WinCommand.Expand(@"%SystemRoot%\x"));
    }

    [WindowsFact]
    public void Registry_keys_and_values_survive_a_round_trip()
    {
        var path = new RegistryPath(Hive.CurrentUser, $@"Software\RemovexaTest{Environment.ProcessId}\App", false);
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path.Key))
        {
            key.SetValue("text", "väl");
            key.SetValue("number", 7);
            key.SetValue("list", new[] { "a", "b" });
            using var sub = key.CreateSubKey("Sub");
            sub.SetValue("raw", new byte[] { 1, 2, 3 });
        }
        try
        {
            static string Json(Removexa.Quarantine.RegistryBackup backup) =>
                JsonSerializer.Serialize(backup, CoreJson.Default.RegistryBackup);

            var location = new Location.RegistryKey(path);
            var backup = Removexa.Quarantine.RegistryStore.Export(location);
            Removexa.Quarantine.RegistryStore.Remove(location);
            Assert.False(Removexa.Quarantine.RegistryStore.CanExport(location));
            Removexa.Quarantine.RegistryStore.Import(location, backup);
            Assert.Equal(Json(backup), Json(Removexa.Quarantine.RegistryStore.Export(location)));

            var value = new Location.RegistryValue(path, "text");
            var text = Removexa.Quarantine.RegistryStore.Export(value);
            Removexa.Quarantine.RegistryStore.Remove(value);
            Assert.False(Removexa.Quarantine.RegistryStore.CanExport(value));
            Assert.True(Removexa.Quarantine.RegistryStore.CanExport(location));
            Removexa.Quarantine.RegistryStore.Import(value, text);
            using var opened = Removexa.Quarantine.RegistryStore.Open(path);
            Assert.Equal("väl", opened!.GetValue("text"));
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree($@"Software\RemovexaTest{Environment.ProcessId}", false);
        }
    }

    [WindowsFact]
    public void A_vendor_uninstaller_removes_its_registration()
    {
        var name = $"RemovexaTest-{Util.NewId()}";
        var path = $@"{Arp.Uninstall}\{name}";
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path))
        {
            key.SetValue("DisplayName", name);
            var reg = Path.Combine(WinCommand.SystemDirectory(), "reg.exe");
            key.SetValue("UninstallString", $"\"{reg}\" delete \"HKCU\\{path}\" /f");
        }
        var app = Arp.List().Single(found => found.Name == name);
        Assert.Equal((PackageSource.Win32, Scope.User), (app.Source, app.Scope));
        Assert.True(WinRemoval.IsInstalled(app));
        Assert.Equal(0, WinRemoval.Run(app, silent: false, _ => { }).ExitCode);
        Assert.False(WinRemoval.IsInstalled(app));
    }

    [WindowsFact]
    public void Runs_a_program_and_finds_processes_by_directory()
    {
        var cmd = Path.Combine(WinCommand.SystemDirectory(), "cmd.exe");
        Assert.Equal(7, WinProcesses.Run(cmd, "/c exit 7"));
        Assert.Throws<PlatformException>(() => WinProcesses.Run(@"C:\does\not\exist.exe", ""));
        var own = Win32.ProcessImage(Environment.ProcessId)!;
        Assert.True(WinProcesses.IsBelow(own, Path.GetDirectoryName(own)!));
        Assert.DoesNotContain(WinProcesses.Find(Path.GetDirectoryName(own)!), process => process.Pid == Environment.ProcessId);
        Assert.Contains(WinProcesses.Snapshot(), process => process.Pid == Environment.ProcessId);
    }

    [WindowsFact]
    public void Extracts_an_icon_once_and_then_uses_the_cache()
    {
        using var temp = new TempDir();
        Assert.Null(IconExtractor.File(@"C:\missing.exe,0", temp.Root));
        var png = temp.Write("a.png", "x");
        Assert.Equal(png, IconExtractor.File(png, temp.Root));
        var program = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot")!, "explorer.exe");
        // Not every Windows image has an icon in this program.
        if (IconExtractor.File($"{program},0", temp.Path("cache")) is { } first)
        {
            Assert.True(new FileInfo(first).Length > 100);
            Assert.Equal(first, IconExtractor.File($"{program},0", temp.Path("cache")));
        }
    }
}

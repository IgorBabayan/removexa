using Removexa.Linux;

namespace Removexa.Tests.Linux;

public class RecoveryTests
{
    private const string Create =
        "snapper -c root create --type single --cleanup-algorithm number --print-number --description D";
    private const string List = "snapper --csvout --separator \t --iso -c root list --columns number,date,description";

    private static TempDir Root(string mounts)
    {
        var temp = new TempDir();
        temp.Write("proc/self/mounts", mounts);
        temp.Write("etc/snapper/configs/root", "SUBVOLUME=\"/\"\nFSTYPE=\"btrfs\"\n");
        return temp;
    }

    private static RecoveryErrorKind Kind(Action action) => Assert.Throws<RecoveryException>(action).Kind;

    [LinuxFact]
    public void Snapper_points_are_verified_in_a_new_listing()
    {
        using var root = Root("/dev/sda2 / btrfs rw 0 0\n");
        const string listing = "number\tdate\tdescription\n0\t\tcurrent\n41\t2026-12-01 10:00:00\ttimeline\n42\t2026-12-17 19:01:05\tD\n";
        var good = new LinuxRecovery.Snapper(root.Root, new FakeRunner().With(Create, 0, "42\n").With(List, 0, listing));
        Assert.True(good.Status().Ready);
        Assert.Equal("42", good.Create("D").Reference.Id);
        var points = good.List();
        Assert.Equal(2, points.Count);
        Assert.Equal(Util.UnixFromDate(2026, 12, 17) + 19 * 3600 + 60 + 5, points[1].CreatedAt);
        var lost = new LinuxRecovery.Snapper(root.Root, new FakeRunner().With(Create, 0, "43\n").With(List, 0, listing));
        Assert.Equal(RecoveryErrorKind.Unverified, Kind(() => lost.Create("D")));
        var odd = new LinuxRecovery.Snapper(root.Root, new FakeRunner().With(Create, 0, "Permission denied\n").With(List, 0, listing));
        Assert.Equal(RecoveryErrorKind.Failed, Kind(() => odd.Create("D")));
    }

    [LinuxFact]
    public void A_separate_var_makes_root_snapshots_useless()
    {
        using var root = Root("/dev/sda2 / btrfs rw 0 0\n/dev/sda3 /var btrfs rw 0 0\n/dev/sda4 /home btrfs rw 0 0\n");
        var status = new LinuxRecovery.Snapper(root.Root, new FakeRunner().With(List, 0, "")).Status();
        Assert.False(status.Ready);
        Assert.Contains("/var", status.Detail);
        Assert.Contains(status.Limitations, text => text.Contains("/home", StringComparison.Ordinal));
        Assert.Empty(status.Coverage);
    }

    [LinuxFact]
    public void Timeshift_needs_a_device_and_a_new_entry()
    {
        using var root = Root("");
        const string listing = "Num     Name                 Tags  Description\n---\n0    >  2026-12-17_19-01-05  O  Removexa: before removing VLC\n";
        static FakeRunner Runner() => new FakeRunner().With("timeshift --list --scripted", 0, listing);
        Assert.False(new LinuxRecovery.Timeshift(root.Root, Runner()).Status().Ready);
        root.Write("etc/timeshift/timeshift.json", """{"backup_device_uuid":"abc","btrfs_mode":"false"}""");
        var status = new LinuxRecovery.Timeshift(root.Root, Runner()).Status();
        Assert.True(status.Ready);
        Assert.Contains("rsync", status.Detail);
        var points = new LinuxRecovery.Timeshift(root.Root, Runner()).List();
        Assert.Equal("2026-12-17_19-01-05", points[0].Reference.Id);
        Assert.Equal("Removexa: before removing VLC", points[0].Description);
        // It claims success, but the list did not change.
        var liar = new LinuxRecovery.Timeshift(root.Root, Runner().With("timeshift --create --scripted --comments D", 0, "Done"));
        Assert.Equal(RecoveryErrorKind.Unverified, Kind(() => liar.Create("D")));
    }

    [LinuxFact]
    public void Plain_btrfs_is_opt_in()
    {
        using var root = Root("");
        var btrfs = new LinuxRecovery.Btrfs(root.Root, new FakeRunner().With("btrfs x", 0, ""));
        var status = btrfs.Status();
        Assert.False(status.Ready);
        Assert.Contains("recovery.conf", status.Detail);
        Assert.Equal(RecoveryErrorKind.NotConfigured, Kind(() => btrfs.Create("D")));

        root.Write("etc/removexa/recovery.conf", $"# comment\nbtrfs_snapshot_dir = {root.Dir("snapshots")}\n");
        // The temporary directory is not a Btrfs subvolume, which the provider has to notice itself.
        Assert.Contains("Btrfs", btrfs.Status().Detail);
    }

    [Fact]
    public void Snapshot_times()
    {
        Assert.Equal(Util.UnixFromDate(2026, 12, 17) + 19 * 3600 + 60 + 5, LinuxRecovery.ParseTime("2026-12-17_19-01-05"));
        Assert.Equal(Util.UnixFromDate(2026, 12, 17), LinuxRecovery.ParseTime("2026-12-17"));
        Assert.Null(LinuxRecovery.ParseTime("nonsense"));
        Assert.Null(LinuxRecovery.ParseTime("2026-13-40 00:00:00"));
    }
}

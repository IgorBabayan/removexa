using Removexa.Scanner;

namespace Removexa.Tests.Scanner;

public class IdentityTests
{
    private static Identity Identity()
    {
        var traces = new Traces
        {
            Identifiers = ["com.discordapp.Discord", "discord", "code"],
            Names = ["VLC media player", "Go"],
        };
        var other = new Application(PackageSource.Snap, Scope.System, "discord-canary", "Discord Canary");
        return new Identity(traces, [other]);
    }

    [Fact]
    public void Exact_matches()
    {
        var id = Identity();
        Assert.Equal(MatchKind.Identifier, id.Matches("com.discordapp.Discord", false)?.Kind);
        Assert.Equal(MatchKind.Identifier, id.Matches(".Discord", false)?.Kind);
        Assert.Equal(new Match(MatchKind.Name, "VLC media player"), id.Matches("vlc-media-player", false));
        Assert.Null(id.Matches("discord-ptb", false));
    }

    [Fact]
    public void Generic_and_short_names_never_match()
    {
        var id = Identity();
        Assert.All(new[] { "code", "Code", "go", "cache" }, name => Assert.Null(id.Matches(name, true)));
    }

    [Fact]
    public void Partial_matches_start_at_a_word()
    {
        var id = Identity();
        Assert.Equal(MatchKind.Partial, id.Matches("my-discord-themes", true)?.Kind);
        Assert.Null(id.Matches("mydiscord", true));
    }

    [Fact]
    public void Installed_applications_claim_their_names()
    {
        Assert.Equal("Discord Canary", Identity().ClaimedBy("DiscordCanary"));
        Assert.Null(Identity().ClaimedBy("discord"));
    }

    [Fact]
    public void Decorating_extensions_are_ignored_and_others_are_not()
    {
        var id = Identity();
        Assert.NotNull(id.Matches("discord.desktop", false));
        Assert.NotNull(id.Matches("discord.conf", false));
        Assert.Null(id.Matches("discord.zip", false));
    }
}

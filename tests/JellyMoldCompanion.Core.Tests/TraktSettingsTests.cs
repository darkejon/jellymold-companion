using JellyMoldCompanion.Model;

namespace JellyMoldCompanion.Tests;

/// <summary>
/// Design §16 idea 17: who is linked to Jellyfin's Trakt plugin, read from its settings. The shapes below copy the Trakt
/// plugin's own (<c>Trakt/Configuration/PluginConfiguration.cs</c> and <c>Trakt/Model/TraktUser.cs</c>, versions 26 and 33).
/// </summary>
public class TraktSettingsTests
{
    private static readonly Guid Jon = Harness.Jon.Id;
    private static readonly Guid Sam = Harness.Sam.Id;

    // As the Trakt plugin has it, from version 26 (Jellyfin 10.10) to 33 (12.1).
    private sealed class TraktUser
    {
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public Guid LinkedMbUserId { get; set; }
        public bool Scrobble { get; set; } = true;
        public DateTime AccessTokenExpiration { get; set; }
    }

    private sealed class PluginConfiguration
    {
        public TraktUser[] TraktUsers { get; set; } = [];
    }

    // A Trakt plugin of some other day, with its ids as text.
    private sealed class TextIdUser
    {
        public string? AccessToken { get; set; }
        public string? LinkedMbUserId { get; set; }
    }

    private sealed class TextIdConfiguration
    {
        public List<TextIdUser> TraktUsers { get; set; } = [];
    }

    private sealed class SomethingElse
    {
        public string[] Accounts { get; set; } = [];
    }

    private sealed class Renamed
    {
        public object[] TraktUsers { get; set; } = [new { UserId = Guid.Empty, Token = "x" }];
    }

    [Fact]
    public void LinkedIsAnEntryForThePersonWithAnAccessToken()
    {
        var settings = new PluginConfiguration
        {
            TraktUsers =
            [
                new TraktUser { LinkedMbUserId = Jon, AccessToken = "secret", RefreshToken = "also secret" },
                new TraktUser { LinkedMbUserId = Sam }, // added on the settings page, never authorised
            ],
        };

        Assert.True(TraktSettings.IsLinked(settings, Jon, out var unknown));
        Assert.Null(unknown);
        Assert.False(TraktSettings.IsLinked(settings, Sam, out _));
        Assert.False(TraktSettings.IsLinked(settings, Guid.NewGuid(), out _));
    }

    [Fact]
    public void AnEmptyOrBlankTokenIsNotLinked()
    {
        var settings = new PluginConfiguration { TraktUsers = [new TraktUser { LinkedMbUserId = Jon, AccessToken = "  " }] };
        Assert.False(TraktSettings.IsLinked(settings, Jon, out _));
        Assert.False(TraktSettings.IsLinked(new PluginConfiguration(), Jon, out var unknown));
        Assert.Null(unknown);
    }

    [Fact]
    public void IdsKeptAsTextAreReadToo()
    {
        var settings = new TextIdConfiguration { TraktUsers = [new TextIdUser { LinkedMbUserId = Jon.ToString(), AccessToken = "t" }] };
        Assert.True(TraktSettings.IsLinked(settings, Jon, out _));
    }

    [Fact]
    public void SettingsOfAnotherShapeAreNotGuessedAt()
    {
        Assert.Null(TraktSettings.IsLinked(new SomethingElse(), Jon, out var why));
        Assert.NotNull(why);
        Assert.Null(TraktSettings.IsLinked(new Renamed(), Jon, out why));
        Assert.NotNull(why);
        Assert.Null(TraktSettings.IsLinked(null, Jon, out _));
    }

    [Fact]
    public void NoReasonEverCarriesWhatWasRead()
    {
        var settings = new Renamed { TraktUsers = [new { LinkedMbUserId = Jon, Token = "secret" }] };
        Assert.Null(TraktSettings.IsLinked(settings, Jon, out var why));
        Assert.DoesNotContain("secret", why!, StringComparison.Ordinal);
    }
}

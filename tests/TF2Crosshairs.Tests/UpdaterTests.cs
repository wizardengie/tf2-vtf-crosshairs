using System.Diagnostics;
using System.Text.Json;
using TF2Crosshairs;

namespace TF2Crosshairs.Tests;

public class UpdaterTests
{
    const string Slim = "TF2Crosshairs-slim.exe";
    static readonly Version Current = new(1, 4, 0);

    static JsonElement Release(string tag, string? slimDigest = "sha256:ABCDEF", string slimState = "uploaded") =>
        JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            tag_name = tag,
            html_url = "https://example.invalid/release",
            assets = new object[]
            {
                new { name = "TF2Crosshairs.exe", state = "uploaded", size = 10, digest = "sha256:111111", browser_download_url = "https://example.invalid/full" },
                new { name = Slim, state = slimState, size = 2, digest = slimDigest, browser_download_url = "https://example.invalid/slim" },
            },
        })).RootElement;

    [Fact]
    public void A_newer_tag_offers_the_matching_download_with_its_checksum()
    {
        var update = Updater.ParseRelease(Release("v1.4.1"), Current, Slim);

        Assert.NotNull(update);
        Assert.Equal(new Version(1, 4, 1), update.Version);
        Assert.Equal("v1.4.1", update.Tag);
        Assert.Equal("https://example.invalid/slim", update.DownloadUrl);
        Assert.Equal(2, update.Size);
        Assert.Equal("abcdef", update.Sha256);
        Assert.True(update.CanInstall);
        Assert.Equal("https://example.invalid/release", update.PageUrl);
    }

    [Theory]
    [InlineData("v1.4.0")]   // the same version
    [InlineData("v1.4.0.0")] // the same version, written out
    [InlineData("1.4")]      // the same version, shortened
    [InlineData("1.3.9")]    // older, without the v
    [InlineData("nightly")]  // not a version
    public void Same_older_or_unreadable_tags_offer_nothing(string tag) =>
        Assert.Null(Updater.ParseRelease(Release(tag), Current, Slim));

    [Theory]
    [InlineData("v1.4.0.1", "1.4.0", "1.4.0.1")]
    [InlineData("v1.4.0.2", "1.4.0.1", "1.4.0.2")]
    [InlineData("v1.4.1", "1.4.0.9", "1.4.1")]
    [InlineData("v1.4.0.1", "1.4.0.1", null)]
    [InlineData("v1.4.0", "1.4.0.1", null)]
    public void The_fourth_part_of_a_version_counts(string tag, string current, string? offered) =>
        Assert.Equal(offered, Updater.ParseRelease(Release(tag), Version.Parse(current), Slim)?.Version.ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("md5:abcdef")]
    [InlineData("sha256:")]
    public async Task A_release_without_a_checksum_is_announced_but_cannot_be_installed(string? digest)
    {
        var update = Updater.ParseRelease(Release("v2.0.0", digest), Current, Slim);

        Assert.NotNull(update);
        Assert.False(update.CanInstall);
        Assert.Equal("v2.0.0", update.Tag);
        Assert.Equal("https://example.invalid/release", update.PageUrl);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Updater.DownloadAsync(update, new Progress<double>(), CancellationToken.None));
        Assert.Contains("checksum", refused.Message); // a test run cannot update itself either, which throws the same type
    }

    [Fact]
    public void A_release_whose_download_is_still_uploading_is_not_announced_yet() =>
        Assert.Null(Updater.ParseRelease(Release("v2.0.0", slimDigest: null, slimState: "starter"), Current, Slim));

    [Fact]
    public void A_release_without_this_builds_download_is_not_offered() =>
        Assert.Null(Updater.ParseRelease(Release("v2.0.0"), Current, "Other.exe"));

    // The handshake with the new copy, using PowerShell as a stand-in child process.
    static ProcessStartInfo PowerShell(string command) =>
        new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command]) { UseShellExecute = false, CreateNoWindow = true };

    static string EventName() => "TF2Crosshairs.Tests." + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task A_child_that_signals_counts_as_started()
    {
        string name = EventName();
        var child = PowerShell($"[System.Threading.EventWaitHandle]::OpenExisting('{name}').Set() | Out-Null; Start-Sleep 5");
        Assert.True(await Updater.StartAndWaitUntilReady(child, name, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task A_child_that_exits_without_signalling_counts_as_failed()
    {
        var watch = Stopwatch.StartNew();
        Assert.False(await Updater.StartAndWaitUntilReady(PowerShell("exit 1"), EventName(), TimeSpan.FromSeconds(30)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "should not wait for the timeout when the child exits");
    }

    [Fact]
    public async Task A_child_that_stays_silent_is_ended_after_the_timeout()
    {
        var child = PowerShell("Start-Sleep 60");
        Assert.False(await Updater.StartAndWaitUntilReady(child, EventName(), TimeSpan.FromSeconds(3)));
    }
}

public class Tf2LocatorTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "tf2crosshairs-tests-" + Guid.NewGuid().ToString("N"));
    readonly string tf;

    public Tf2LocatorTests()
    {
        tf = Path.Combine(root, "Team Fortress 2", "tf");
        Directory.CreateDirectory(Path.Combine(tf, "custom", "some_hud", "resource"));
        File.WriteAllText(Path.Combine(tf, "gameinfo.txt"), "");
        Directory.CreateDirectory(Path.Combine(root, "elsewhere"));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void The_game_folder_the_tf_folder_and_folders_inside_it_all_give_the_tf_folder()
    {
        Assert.Equal(tf, Tf2Locator.NormalizeTfFolder(Path.Combine(root, "Team Fortress 2")));
        Assert.Equal(tf, Tf2Locator.NormalizeTfFolder(tf));
        Assert.Equal(tf, Tf2Locator.NormalizeTfFolder(tf + Path.DirectorySeparatorChar));
        Assert.Equal(tf, Tf2Locator.NormalizeTfFolder(Path.Combine(tf, "custom")));
        Assert.Equal(tf, Tf2Locator.NormalizeTfFolder(Path.Combine(tf, "custom", "some_hud", "resource")));
    }

    [Fact]
    public void A_tf_folder_counts_by_its_vpk_when_gameinfo_is_missing()
    {
        File.Delete(Path.Combine(tf, "gameinfo.txt"));
        File.WriteAllText(Path.Combine(tf, "tf2_misc_dir.vpk"), "");
        Assert.Equal(tf, Tf2Locator.NormalizeTfFolder(Path.Combine(tf, "custom")));
    }

    [Fact]
    public void Folders_outside_a_TF2_install_give_nothing()
    {
        Assert.Null(Tf2Locator.NormalizeTfFolder(Path.Combine(root, "elsewhere")));
        Assert.Null(Tf2Locator.NormalizeTfFolder(""));
        Assert.Null(Tf2Locator.NormalizeTfFolder(null));
    }
}

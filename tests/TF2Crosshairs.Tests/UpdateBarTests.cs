using System.Windows.Forms;
using TF2Crosshairs;

namespace TF2Crosshairs.Tests;

public class UpdateBarTests
{
    /// <summary>The visible buttons after the bar is offered this release.</summary>
    static string[] ButtonsFor(UpdateInfo update, string? skipped = null)
    {
        string[] buttons = [];
        Ui.Run(() =>
        {
            using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new(-32000, -32000) };
            var bar = new UpdateBar(new Profile { SkippedUpdate = skipped }, () => { });
            form.Controls.Add(bar);
            form.Show();
            bar.Offer(update);
            buttons = [.. bar.Controls.OfType<Button>().Where(b => b.Visible).Select(b => b.Text)];
        });
        return buttons;
    }

    [Fact]
    public void A_release_with_a_checksum_can_be_installed_from_the_bar() =>
        Assert.Equal(["Update", "What's new", "Skip this version", "Later"],
            ButtonsFor(new UpdateInfo { Version = new(9, 0, 0), Tag = "v9.0.0", Sha256 = "abcdef" }));

    [Fact]
    public void A_release_without_a_checksum_only_links_to_its_page() =>
        Assert.Equal(["Open release page", "Skip this version", "Later"],
            ButtonsFor(new UpdateInfo { Version = new(9, 0, 0), Tag = "v9.0.0" }));

    [Fact]
    public void A_skipped_release_is_not_shown() =>
        Assert.Empty(ButtonsFor(new UpdateInfo { Version = new(9, 0, 0), Tag = "v9.0.0" }, skipped: "v9.0.0"));
}

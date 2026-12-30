using TF2Crosshairs;

namespace TF2Crosshairs.Tests;

public class ProfileTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "tf2crosshairs-tests-" + Guid.NewGuid().ToString("N"));
    readonly string file;

    public ProfileTests()
    {
        Directory.CreateDirectory(folder);
        file = Path.Combine(folder, "profile.txt");
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    string[] Backups => Directory.GetFiles(folder, "*.bak");

    /// <summary>One start of the app followed by a change that saves: load the profile and crosshairs, build the loadout, save it.</summary>
    Loadout OpenAndSave()
    {
        var profile = Profile.LoadOrStartEmpty(file);
        var library = CrosshairLibrary.LoadBundled(Path.Combine(folder, "custom"));
        library.LoadImported(profile.CustomCrosshairs);
        var loadout = new Loadout(WeaponInfo.LoadBundled(), library.Contains, profile.Assignments);
        var assignments = loadout.Assignments;
        profile.Assignments.Clear();
        profile.Assignments.AddRange(assignments);
        profile.Save(file);
        return loadout;
    }

    [Fact]
    public void Assignments_survive_a_start_without_their_custom_vtf()
    {
        string vtf = Path.Combine(folder, "my_custom.vtf"), away = vtf + ".away";
        File.WriteAllBytes(vtf, Assets.Crosshair("tf2_crosshair1OL"));
        var saved = new Assignment { Script = "tf_weapon_minigun", Crosshair = "my_custom", Size = 40 };
        var profile = new Profile();
        profile.CustomCrosshairs.Add(new("my_custom", vtf));
        profile.Assignments.Add(saved);
        profile.Save(file);

        File.Move(vtf, away); // the drive is not plugged in
        var without = OpenAndSave();
        Assert.Equal([saved], without.Assignments);
        Assert.Empty(without.Ready);

        File.Move(away, vtf); // and it is back
        Assert.Equal([saved], OpenAndSave().Ready);
    }

    [Fact]
    public void An_unreadable_profile_is_moved_aside_instead_of_overwritten()
    {
        File.WriteAllText(file, "team\tBLU\r\nweapon\ttf_weapon_minigun\tdot\t40\t\r\n");
        string original = File.ReadAllText(file);

        Profile profile;
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // another program has it locked
        {
            profile = Profile.LoadOrStartEmpty(file);
            Assert.True(profile.Unreadable);
            Assert.False(profile.SaveFailed); // nothing changed yet, so closing now has nothing to save
            Assert.ThrowsAny<IOException>(() => profile.Save(file)); // still locked: nothing is written or lost
            Assert.True(profile.Unreadable);
            Assert.True(profile.SaveFailed); // closing has to try again
        }
        Assert.Equal(original, File.ReadAllText(file));

        profile.Team = "RED";
        profile.Save(file);
        profile.Save(file); // only the first save moves the old file

        Assert.False(profile.Unreadable);
        Assert.False(profile.SaveFailed);
        Assert.Equal(original, File.ReadAllText(Assert.Single(Backups)));
        Assert.Equal("RED", Profile.Load(file).Team);
    }

    [Fact]
    public void Custom_crosshairs_remember_whether_they_were_copied()
    {
        var profile = new Profile();
        profile.CustomCrosshairs.Add(new("old", @"C:\a b\old.vtf"));
        profile.CustomCrosshairs.Add(new("new", @"C:\a b\new.vtf", copied: true));
        profile.Save(file);

        Assert.Equal([("old", @"C:\a b\old.vtf", false), ("new", @"C:\a b\new.vtf", true)],
            Profile.Load(file).CustomCrosshairs.Select(c => (c.Name, c.Path, c.Copied)));
    }

    [Fact]
    public void Only_a_profile_the_user_emptied_says_so()
    {
        Assert.False(Profile.LoadOrStartEmpty(file).Emptied); // no profile yet

        new Profile().Save(file); // nothing assigned yet, for example after only choosing the TF2 folder
        Assert.False(Profile.LoadOrStartEmpty(file).Emptied);

        File.WriteAllText(file, "team\tBLU\r\n"); // from 1.4.1, which could lose the assignments
        Assert.False(Profile.LoadOrStartEmpty(file).Emptied);

        new Profile { Emptied = true }.Save(file); // "Reset all weapons"
        Assert.True(Profile.LoadOrStartEmpty(file).Emptied);
    }

    [Fact]
    public void A_readable_or_absent_profile_is_saved_in_place()
    {
        var fresh = Profile.LoadOrStartEmpty(file);
        Assert.False(fresh.Unreadable);
        fresh.Save(file);
        Profile.LoadOrStartEmpty(file).Save(file);

        Assert.Empty(Backups);
    }
}

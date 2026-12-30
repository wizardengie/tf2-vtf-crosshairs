using TF2Crosshairs;

namespace TF2Crosshairs.Tests;

public class CrosshairLibraryTests : IDisposable
{
    static readonly byte[] Cross = Assets.Crosshair("tf2_crosshair1OL"), Dot = Assets.Crosshair("tf2_crosshair5OL");

    readonly string root = Path.Combine(Path.GetTempPath(), "tf2crosshairs-tests-" + Guid.NewGuid().ToString("N"));
    readonly string original, copy, tfCustom;
    CustomCrosshair entry; // the line about "mine" in the profile

    public CrosshairLibraryTests()
    {
        original = Path.Combine(root, "downloads", "mine.vtf");
        copy = Path.Combine(root, "app", "custom", "mine.vtf");
        tfCustom = Path.Combine(root, "tf", "custom");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        entry = new("mine", original); // as 1.4.1 writes it
    }

    /// <summary>What "Add custom .vtf" does.</summary>
    void Import(string path)
    {
        Assert.Equal("mine", NewLibrary().Import(path));
        entry = new("mine", path, copied: true);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    CrosshairLibrary NewLibrary() => CrosshairLibrary.LoadBundled(Path.GetDirectoryName(copy)!);

    /// <summary>The next start of the app: what "mine" looks like then, or null when it is reported missing.</summary>
    byte[]? NextStart()
    {
        var library = NewLibrary();
        var missing = library.LoadImported([entry], name => Packager.InstalledVtf(tfCustom, name));
        Assert.Equal(library.Contains("mine") ? [] : ["mine"], missing);
        return library.Find("mine")?.Vtf;
    }

    /// <summary>Installs a package that uses only a bundled crosshair, or also this one.</summary>
    void Install(byte[]? mine = null)
    {
        var files = Packager.BuildFiles(
            [new() { Script = "tf_weapon_minigun", Crosshair = mine != null ? "mine" : "tf2_crosshair3OL" }],
            name => name == "mine" ? mine! : Assets.Crosshair(name), Assets.Script);
        Packager.WriteToCustom(files, tfCustom);
    }

    [Fact]
    public void An_imported_crosshair_survives_losing_its_original()
    {
        File.WriteAllBytes(original, Dot);
        Import(original);
        File.Delete(original);

        Assert.Equal(Dot, NextStart());
    }

    [Fact]
    public void A_crosshair_from_a_version_without_copies_gets_one_at_the_next_start()
    {
        File.WriteAllBytes(original, Dot);
        Assert.Equal(Dot, NextStart());
        Assert.True(entry.Copied);
        File.Delete(original);

        Assert.Equal(Dot, NextStart());
    }

    [Fact]
    public void What_an_older_version_imported_since_replaces_the_copy()
    {
        File.WriteAllBytes(original, Dot);
        Assert.Equal(Dot, NextStart()); // makes the copy
        File.WriteAllBytes(original, Cross);
        entry = new("mine", original); // back on 1.4.1, which imported it again and wrote the line without the mark

        Assert.Equal(Cross, NextStart());
        Assert.Equal(Cross, File.ReadAllBytes(copy));

        entry = new("mine", original);
        File.Delete(original);
        Assert.Equal(Cross, NextStart()); // without the original the copy still counts
    }

    [Fact]
    public void Without_copy_and_original_the_installed_texture_is_rescued_before_an_install_deletes_it()
    {
        Install(mine: Dot);

        Assert.Equal(Dot, NextStart());
        Install(); // no weapon uses it any more, so this clears it from the TF2 folder
        Assert.False(File.Exists(Packager.InstalledVtf(tfCustom, "mine")));
        Assert.Equal(Dot, NextStart());
    }

    [Fact]
    public void A_crosshair_imported_from_the_TF2_folder_survives_the_next_install()
    {
        Install(mine: Dot);
        Import(Packager.InstalledVtf(tfCustom, "mine"));
        Install();

        Assert.Equal(Dot, NextStart());
    }

    [Fact]
    public void A_changed_original_counts_only_after_importing_it_again()
    {
        File.WriteAllBytes(original, Dot);
        Import(original);
        File.WriteAllBytes(original, Cross); // edited, or another download with the same name
        Assert.Equal(Dot, NextStart());

        Import(original);
        Assert.Equal(Cross, NextStart());
    }

    [Fact]
    public void A_damaged_copy_is_replaced_from_the_original()
    {
        File.WriteAllBytes(original, Dot);
        Import(original);
        File.WriteAllText(copy, "cut off");

        Assert.Equal(Dot, NextStart());
        Assert.Equal(Dot, File.ReadAllBytes(copy));
    }

    [Fact]
    public void An_import_that_fails_leaves_the_earlier_copy_whole()
    {
        File.WriteAllBytes(original, Dot);
        Import(original);
        File.WriteAllBytes(original, Cross);
        Directory.CreateDirectory(copy + ".new"); // the new copy cannot be written

        Assert.ThrowsAny<Exception>(() => NewLibrary().Import(original));
        Assert.Equal(Dot, NextStart());
    }

    [Fact]
    public void Different_files_do_not_replace_each_other_when_their_safe_names_match()
    {
        string Vtf(string name, byte[] bytes)
        {
            string path = Path.Combine(Path.GetDirectoryName(original)!, name + ".vtf");
            File.WriteAllBytes(path, bytes);
            return path;
        }
        var library = NewLibrary();

        Assert.Equal("my_dot", library.Import(Vtf("my dot", Dot)));
        Assert.Equal("my_dot_2", library.Import(Vtf("my_dot", Cross)));
        Assert.Equal(Dot, library.Find("my_dot")!.Vtf);

        Assert.Equal("my_dot", library.Import(Vtf("my dot", Cross))); // the same file, changed
        Assert.Equal("my_dot_2", library.Import(Vtf("my_dot", Dot)));
        Assert.Equal(Cross, library.Find("my_dot")!.Vtf);
    }

    [Fact]
    public void A_crosshair_found_nowhere_is_reported_missing() => Assert.Null(NextStart());

    [Fact]
    public void A_name_that_would_leave_the_copies_folder_is_not_loaded()
    {
        File.WriteAllBytes(original, Dot);
        const string name = "../outside"; // from a manifest someone else made, say
        Assert.Equal([name], NewLibrary().LoadImported([new(name, original)]));
        Assert.False(File.Exists(Path.Combine(root, "app", "outside.vtf")));
    }

    [Fact]
    public void Importing_adds_nothing_when_the_file_is_unusable_or_the_copy_cannot_be_written()
    {
        var library = NewLibrary();
        File.WriteAllText(original, "not a texture");
        Assert.ThrowsAny<Exception>(() => library.Import(original));
        Assert.False(File.Exists(copy));

        File.WriteAllBytes(original, Dot);
        File.WriteAllText(Path.Combine(root, "app"), ""); // a file where the folder should go
        Assert.ThrowsAny<IOException>(() => library.Import(original));
        Assert.False(library.Contains("mine"));
    }
}

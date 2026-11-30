using TF2Crosshairs;

namespace TF2Crosshairs.Tests;

public class LoadoutTests
{
    // Real bundled script names, because the stock preset reads the scripts themselves.
    static readonly WeaponInfo Scattergun = new() { Group = "Scout", Script = "tf_weapon_scattergun", Names = "Scattergun" };
    static readonly WeaponInfo RocketLauncher = new() { Group = "Soldier", Script = "tf_weapon_rocketlauncher", Names = "Rocket Launcher", Explosive = true };
    static readonly WeaponInfo Minigun = new() { Group = "Heavy", Script = "tf_weapon_minigun", Names = "Minigun" };
    static readonly WeaponInfo BuildPda = new() { Group = "Engineer", Script = "tf_weapon_pda_engineer_build", Names = "Build PDA" };

    static readonly string[] Bundled =
        ["dot", "circle", "tf2_default_bracketsOL", "tf2_default_circleOL", "tf2_default_bigcircleOL", "tf2_default_plusOL", "tf2_default_mediccrossOL"];

    static Loadout Make(params string[] crosshairs)
    {
        var known = new HashSet<string>(crosshairs.Length > 0 ? crosshairs : Bundled, StringComparer.OrdinalIgnoreCase);
        return new Loadout([Scattergun, RocketLauncher, Minigun, BuildPda], known.Contains);
    }

    static Assignment Saved(string script, string crosshair, int size = 64, string explosion = "") =>
        new() { Script = script, Crosshair = crosshair, Size = size, Explosion = explosion };

    [Fact]
    public void Restore_keeps_only_known_weapons_with_existing_crosshairs()
    {
        var loadout = Make();
        loadout.Restore([
            Saved("tf_weapon_scattergun", "dot"),
            Saved("tf_weapon_not_in_catalogue", "dot"),
            Saved("tf_weapon_minigun", "deleted_custom_crosshair"),
        ]);

        Assert.Equal(1, loadout.Count);
        Assert.Equal("dot", loadout.For(Scattergun)?.Crosshair);
        Assert.Null(loadout.For(Minigun));
    }

    [Fact]
    public void Restore_drops_explosions_from_weapons_that_are_not_explosive()
    {
        var loadout = Make();
        loadout.Restore([Saved("tf_weapon_scattergun", "dot", explosion: "sapper"), Saved("tf_weapon_rocketlauncher", "dot", explosion: "sapper")]);

        Assert.Equal("", loadout.For(Scattergun)?.Explosion);
        Assert.Equal("sapper", loadout.For(RocketLauncher)?.Explosion);
    }

    [Fact]
    public void Restore_does_not_count_as_a_change()
    {
        var loadout = Make();
        int changes = 0;
        loadout.Changed += (s, e) => changes++;
        loadout.Restore([Saved("tf_weapon_scattergun", "dot")]);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Assign_puts_the_explosion_only_on_explosive_weapons_and_raises_Changed_once()
    {
        var loadout = Make();
        int changes = 0;
        loadout.Changed += (s, e) => changes++;

        loadout.Assign([Scattergun, RocketLauncher], "circle", 48, "electric");

        Assert.Equal(1, changes);
        Assert.Equal(new[] { "circle", "circle" }, new[] { loadout.For(Scattergun)!.Crosshair, loadout.For(RocketLauncher)!.Crosshair });
        Assert.Equal(48, loadout.For(Scattergun)!.Size);
        Assert.Equal("", loadout.For(Scattergun)!.Explosion);
        Assert.Equal("electric", loadout.For(RocketLauncher)!.Explosion);
    }

    [Fact]
    public void Assign_refuses_a_crosshair_that_does_not_exist()
    {
        var loadout = Make();
        Assert.Throws<ArgumentException>(() => loadout.Assign([Scattergun], "missing", 64, ""));
        Assert.Equal(0, loadout.Count);
    }

    [Fact]
    public void SetSize_changes_only_weapons_that_have_a_crosshair()
    {
        var loadout = Make();
        loadout.Assign([Scattergun], "dot", 64, "");
        int changes = 0;
        loadout.Changed += (s, e) => changes++;

        loadout.SetSize([Scattergun, Minigun], 100);

        Assert.Equal(100, loadout.For(Scattergun)!.Size);
        Assert.Null(loadout.For(Minigun));
        Assert.Equal(1, changes);

        loadout.SetSize([Minigun], 120);
        Assert.Equal(1, changes); // nothing assigned, nothing changed
    }

    [Fact]
    public void SetExplosion_leaves_weapons_that_are_not_explosive_alone()
    {
        var loadout = Make();
        loadout.Assign([Scattergun, RocketLauncher], "dot", 64, "");

        loadout.SetExplosion([Scattergun, RocketLauncher], "muzzle");

        Assert.Equal("", loadout.For(Scattergun)!.Explosion);
        Assert.Equal("muzzle", loadout.For(RocketLauncher)!.Explosion);
    }

    [Fact]
    public void Reset_returns_weapons_to_stock_and_only_raises_Changed_when_something_was_assigned()
    {
        var loadout = Make();
        loadout.Assign([Scattergun, Minigun], "dot", 64, "");
        int changes = 0;
        loadout.Changed += (s, e) => changes++;

        loadout.Reset([Scattergun]);
        Assert.Null(loadout.For(Scattergun));
        Assert.Equal(1, loadout.Count);
        Assert.Equal(1, changes);

        loadout.Reset([Scattergun]);
        Assert.Equal(1, changes);

        loadout.ResetAll();
        Assert.Equal(0, loadout.Count);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Stock_preset_gives_each_weapon_its_outlined_stock_crosshair_and_keeps_explosions()
    {
        var loadout = Make();
        loadout.Assign([RocketLauncher, BuildPda], "dot", 64, "pyropool");

        var (set, missing) = loadout.ApplyStockPreset();

        Assert.Equal((3, 0), (set, missing));
        Assert.Equal(("tf2_default_bracketsOL", 64), (loadout.For(Scattergun)!.Crosshair, loadout.For(Scattergun)!.Size));
        Assert.Equal(("tf2_default_circleOL", 64), (loadout.For(RocketLauncher)!.Crosshair, loadout.For(RocketLauncher)!.Size));
        Assert.Equal(("tf2_default_bigcircleOL", 128), (loadout.For(Minigun)!.Crosshair, loadout.For(Minigun)!.Size));
        Assert.Equal("pyropool", loadout.For(RocketLauncher)!.Explosion);
        Assert.Null(loadout.For(BuildPda)); // the build PDA draws no crosshair, so it goes back to stock
    }

    [Fact]
    public void Stock_preset_counts_and_skips_weapons_whose_outlined_texture_is_missing()
    {
        var loadout = Make("dot", "tf2_default_bracketsOL", "tf2_default_circleOL");
        loadout.Assign([Minigun], "dot", 40, "");

        var (set, missing) = loadout.ApplyStockPreset();

        Assert.Equal((2, 1), (set, missing));
        Assert.Equal("dot", loadout.For(Minigun)!.Crosshair); // left as it was
    }

    [Fact]
    public void Assignments_are_copies_in_script_order()
    {
        var loadout = Make();
        loadout.Assign([Minigun, Scattergun], "dot", 64, "");

        var copies = loadout.Assignments;
        copies[0].Size = 999;

        Assert.Equal(new[] { "tf_weapon_minigun", "tf_weapon_scattergun" }, copies.Select(a => a.Script));
        Assert.Equal(64, loadout.For(Minigun)!.Size);
    }
}

public class WeaponInfoTests
{
    [Fact]
    public void Names_split_at_commas_outside_brackets()
    {
        var w = new WeaponInfo { Names = "Scattergun, Force-A-Nature, Back Scatter (+ festive, botkiller and decorated reskins)" };
        Assert.Equal("Scattergun", w.Title);
        Assert.Null(w.Note);
        Assert.Equal(new[] { "Force-A-Nature", "Back Scatter (+ festive, botkiller and decorated reskins)" }, w.OtherNames);
    }

    [Fact]
    public void Title_drops_the_bracketed_note_even_when_it_contains_a_comma()
    {
        var w = new WeaponInfo { Names = "B.A.S.E. Jumper (generic script, normally replaced by the class-specific one)" };
        Assert.Equal("B.A.S.E. Jumper", w.Title);
        Assert.Equal("generic script, normally replaced by the class-specific one", w.Note);
        Assert.Empty(w.OtherNames);
    }

    [Fact]
    public void Bundled_catalogue_marks_explosive_weapons_from_their_scripts()
    {
        var weapons = WeaponInfo.LoadBundled();
        Assert.True(weapons.Single(w => w.Script == "tf_weapon_rocketlauncher").Explosive);
        Assert.False(weapons.Single(w => w.Script == "tf_weapon_scattergun").Explosive);
    }
}

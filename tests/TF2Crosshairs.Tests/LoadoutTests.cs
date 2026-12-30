using TF2Crosshairs;

namespace TF2Crosshairs.Tests;

public class LoadoutTests
{
    static readonly WeaponInfo Scattergun = new() { Script = "scattergun", Names = "Scattergun", StockOutline = ("brackets", 64) };
    static readonly WeaponInfo RocketLauncher = new() { Script = "rocketlauncher", Names = "Rocket Launcher", Explosive = true, StockOutline = ("circle", 64) };
    static readonly WeaponInfo Minigun = new() { Script = "minigun", Names = "Minigun", StockOutline = ("bigcircle", 128) };
    static readonly WeaponInfo BuildPda = new() { Script = "pda", Names = "Build PDA", StockOutline = null };

    static readonly string[] AllCrosshairs = ["dot", "brackets", "circle", "bigcircle"];

    static Loadout Make(IEnumerable<Assignment>? saved = null, params string[] crosshairs)
    {
        var known = new HashSet<string>(crosshairs.Length > 0 ? crosshairs : AllCrosshairs, StringComparer.OrdinalIgnoreCase);
        return new Loadout([Scattergun, RocketLauncher, Minigun, BuildPda], known.Contains, saved ?? []);
    }

    static Assignment Saved(string script, string crosshair, int size = 64, string explosion = "") =>
        new() { Script = script, Crosshair = crosshair, Size = size, Explosion = explosion };

    [Fact]
    public void Starts_with_only_saved_assignments_whose_weapon_exists()
    {
        var loadout = Make([Saved("scattergun", "dot"), Saved("not_in_catalogue", "dot")]);

        Assert.Equal(1, loadout.Count);
        Assert.Equal("dot", loadout.For(Scattergun)?.Crosshair);
    }

    [Fact]
    public void A_saved_assignment_whose_crosshair_is_missing_is_kept_but_not_ready()
    {
        var waiting = Saved("rocketlauncher", "my_custom", 40, "sapper");
        var loadout = Make([Saved("scattergun", "dot"), waiting]);

        Assert.Equal(2, loadout.Count);
        Assert.Equal(waiting, loadout.For(RocketLauncher));
        Assert.True(loadout.IsMissing(waiting));
        Assert.Contains(waiting, loadout.Assignments);
        Assert.Equal([Saved("scattergun", "dot")], loadout.Ready);
    }

    [Fact]
    public void A_missing_crosshair_that_comes_back_makes_its_assignments_ready_again()
    {
        var known = new HashSet<string> { "dot" };
        var waiting = Saved("minigun", "my_custom", 40);
        var loadout = new Loadout([Scattergun, Minigun], known.Contains, [waiting]);
        Assert.Empty(loadout.Ready);

        loadout.Assign([Scattergun], "dot", 64, ""); // editing something else must not drop it
        known.Add("my_custom");

        Assert.False(loadout.IsMissing(waiting));
        Assert.Equal([waiting, Saved("scattergun", "dot")], loadout.Ready);
    }

    [Fact]
    public void Restore_adds_saved_assignments_under_the_same_rules()
    {
        var loadout = Make();
        int changes = 0;
        loadout.Changed += (s, e) => changes++;

        loadout.Restore([Saved("not_in_catalogue", "dot")]);
        Assert.Equal((0, 0), (loadout.Count, changes));

        loadout.Restore([Saved("scattergun", "dot", explosion: "sapper"), Saved("not_in_catalogue", "dot")]);
        Assert.Equal([Saved("scattergun", "dot")], loadout.Assignments);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_weapon_with_a_missing_crosshair_can_get_another_one_or_go_back_to_stock()
    {
        var loadout = Make([Saved("rocketlauncher", "my_custom", 40, "sapper"), Saved("minigun", "my_custom")]);

        loadout.Pick([RocketLauncher], "circle", 64, "");
        loadout.Reset([Minigun]);

        Assert.Equal([Saved("rocketlauncher", "circle", 64, "sapper")], loadout.Assignments);
        Assert.Equal(loadout.Assignments, loadout.Ready);
    }

    [Fact]
    public void Pick_keeps_the_size_of_weapons_that_already_use_the_crosshair()
    {
        // The first weapon uses another crosshair, so its size (or the texture's) must not reach the Minigun.
        var loadout = Make([Saved("scattergun", "circle", 100), Saved("minigun", "DOT", 40)]);
        int changes = 0;
        loadout.Changed += (s, e) => changes++;

        loadout.Pick([Scattergun, Minigun, RocketLauncher], "dot", 64, "muzzle");

        Assert.Equal(Saved("scattergun", "dot", 64), loadout.For(Scattergun));               // new crosshair: starts at the texture's size
        Assert.Equal(Saved("minigun", "dot", 40), loadout.For(Minigun));                     // same crosshair: keeps its own
        Assert.Equal(Saved("rocketlauncher", "dot", 64, "muzzle"), loadout.For(RocketLauncher)); // first crosshair
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Pick_does_not_spread_the_first_weapons_size()
    {
        var loadout = Make([Saved("scattergun", "dot", 100), Saved("minigun", "dot", 40)]);

        loadout.Pick([Scattergun, Minigun, RocketLauncher], "dot", 64, "");

        Assert.Equal([40, 64, 100], loadout.Assignments.Select(a => a.Size)); // minigun, rocketlauncher, scattergun
    }

    [Fact]
    public void Pick_refuses_a_crosshair_that_does_not_exist()
    {
        var loadout = Make([Saved("minigun", "my_custom", 40)]);
        Assert.Throws<ArgumentException>(() => loadout.Pick([Scattergun], "my_custom", 64, ""));
        Assert.Null(loadout.For(Scattergun));
    }

    [Fact]
    public void Starts_without_explosions_on_weapons_that_are_not_explosive()
    {
        var loadout = Make([Saved("scattergun", "dot", explosion: "sapper"), Saved("rocketlauncher", "dot", explosion: "sapper")]);

        Assert.Equal("", loadout.For(Scattergun)?.Explosion);
        Assert.Equal("sapper", loadout.For(RocketLauncher)?.Explosion);
    }

    [Fact]
    public void Assign_puts_the_explosion_only_on_explosive_weapons_and_raises_Changed_once()
    {
        var loadout = Make();
        int changes = 0;
        loadout.Changed += (s, e) => changes++;

        loadout.Assign([Scattergun, RocketLauncher], "circle", 48, "electric");

        Assert.Equal(1, changes);
        Assert.Equal(Saved("scattergun", "circle", 48), loadout.For(Scattergun));
        Assert.Equal(Saved("rocketlauncher", "circle", 48, "electric"), loadout.For(RocketLauncher));
    }

    [Fact]
    public void Assign_keeps_the_explosion_of_weapons_that_already_had_a_crosshair()
    {
        // Picking a crosshair with several weapons selected: the explosion box shows the first weapon's
        // "Default explosion", which must not wipe a later weapon's own choice.
        var loadout = Make([Saved("rocketlauncher", "dot", 64, "sapper")]);

        loadout.Assign([Scattergun, RocketLauncher], "circle", 48, "");

        Assert.Equal(Saved("rocketlauncher", "circle", 48, "sapper"), loadout.For(RocketLauncher));
        Assert.Equal(Saved("scattergun", "circle", 48), loadout.For(Scattergun));
    }

    [Fact]
    public void Assigning_to_every_weapon_keeps_existing_explosions_and_gives_new_ones_the_chosen_one()
    {
        var directHit = new WeaponInfo { Script = "directhit", Names = "Direct Hit", Explosive = true };
        var loadout = new Loadout([RocketLauncher, directHit, Scattergun], _ => true, [Saved("rocketlauncher", "dot", 64, "sapper")]);

        loadout.Assign(loadout.Weapons, "circle", 64, "muzzle");

        Assert.Equal("sapper", loadout.For(RocketLauncher)!.Explosion); // kept
        Assert.Equal("muzzle", loadout.For(directHit)!.Explosion);      // first crosshair: takes the chosen one
        Assert.Equal("", loadout.For(Scattergun)!.Explosion);           // not explosive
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
        var loadout = Make([Saved("scattergun", "dot")]);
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
        var loadout = Make([Saved("scattergun", "dot"), Saved("rocketlauncher", "dot")]);

        loadout.SetExplosion([Scattergun, RocketLauncher], "muzzle");

        Assert.Equal("", loadout.For(Scattergun)!.Explosion);
        Assert.Equal("muzzle", loadout.For(RocketLauncher)!.Explosion);
    }

    [Fact]
    public void Reset_returns_weapons_to_stock_and_only_raises_Changed_when_something_was_assigned()
    {
        var loadout = Make([Saved("scattergun", "dot"), Saved("minigun", "dot")]);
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
    public void Stock_preset_gives_each_weapon_its_stock_outline_and_keeps_explosions()
    {
        var loadout = Make([Saved("rocketlauncher", "dot", 40, "pyropool"), Saved("pda", "dot")]);

        var (set, missing) = loadout.ApplyStockPreset();

        Assert.Equal((3, 0), (set, missing));
        Assert.Equal(Saved("scattergun", "brackets", 64), loadout.For(Scattergun));
        Assert.Equal(Saved("rocketlauncher", "circle", 64, "pyropool"), loadout.For(RocketLauncher));
        Assert.Equal(Saved("minigun", "bigcircle", 128), loadout.For(Minigun));
        Assert.Null(loadout.For(BuildPda)); // draws no crosshair, so it goes back to stock
    }

    [Fact]
    public void Stock_preset_counts_and_skips_weapons_whose_outlined_texture_is_missing()
    {
        var loadout = Make([Saved("minigun", "dot", 40)], "dot", "brackets", "circle");

        var (set, missing) = loadout.ApplyStockPreset();

        Assert.Equal((2, 1), (set, missing));
        Assert.Equal(Saved("minigun", "dot", 40), loadout.For(Minigun)); // left as it was
    }

    [Fact]
    public void Assignments_come_in_script_order()
    {
        var loadout = Make([Saved("scattergun", "dot"), Saved("minigun", "dot")]);
        Assert.Equal(["minigun", "scattergun"], loadout.Assignments.Select(a => a.Script));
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
        Assert.Equal(["Force-A-Nature", "Back Scatter (+ festive, botkiller and decorated reskins)"], w.OtherNames);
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
    public void Bundled_catalogue_reads_explosions_and_stock_crosshairs_from_the_scripts()
    {
        // some scripts are listed under several classes (the Half-Zatoichi's katana), so take the first row of each
        var weapons = WeaponInfo.LoadBundled().GroupBy(w => w.Script).ToDictionary(g => g.Key, g => g.First());

        Assert.True(weapons["tf_weapon_rocketlauncher"].Explosive);
        Assert.False(weapons["tf_weapon_scattergun"].Explosive);
        Assert.Equal(("tf2_default_bracketsOL", 64), weapons["tf_weapon_scattergun"].StockOutline);
        Assert.Equal(("tf2_default_circleOL", 64), weapons["tf_weapon_rocketlauncher"].StockOutline);
        Assert.Equal(("tf2_default_bigcircleOL", 128), weapons["tf_weapon_minigun"].StockOutline);
        Assert.Null(weapons["tf_weapon_pda_engineer_build"].StockOutline);
    }
}

# Glossary

The words this codebase uses for the things it works with. Code and reviews use these names.

**Weapon script.** A TF2 file such as `tf_weapon_scattergun.txt` that defines a weapon, including the
crosshair it draws and its explosion particles. One script often covers several weapons (the
Scattergun script also covers the Force-A-Nature and the Back Scatter).

**Weapon.** One row of `assets/weapons.tsv`: a class tab, a weapon script, and the in-game names it
covers (`WeaponInfo` in code).

**Explosive weapon.** A weapon whose stock explosion is the smoky `ExplosionCore` effect. Only these
can swap in a "no smoke" explosion.

**Crosshair.** A `.vtf` texture the player can pick: bundled in the exe, or a **custom crosshair**
imported from disk. The profile remembers its name, and the app keeps its own copy of the `.vtf` in
`%APPDATA%\TF2Crosshairs\custom`.

**Stock crosshair.** What a weapon draws when it has no assignment. The "stock, outlined" preset gives
each weapon an outlined copy of its stock crosshair.

**Assignment.** One weapon script's chosen crosshair, drawn size and explosion effect.

**Loadout.** The full set of assignments the player is building, together with the rules they must
follow: every assignment names a weapon in the catalogue, and only explosive weapons carry an
explosion effect. Owned by the `Loadout` module.

**Missing crosshair.** One that an assignment names but the app cannot load right now, for example because
both the app's copy and the original `.vtf` are gone. The assignment is kept in the profile but left out
of the package until the crosshair is back; the other assignments are **ready**.

**Package.** The files written into `tf/custom/crosshairs` (or a ZIP): patched weapon scripts, the
assigned crosshair textures and their materials, and the manifest.

**Manifest.** `tf2crosshairs.txt` inside the package, listing its assignments, so the app can reload
an install it wrote.

**Profile.** `%APPDATA%\TF2Crosshairs\profile.txt`: the last loadout, the tf folder, the team colour,
the custom crosshairs and a skipped update.

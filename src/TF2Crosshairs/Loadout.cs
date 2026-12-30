using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TF2Crosshairs
{
    /// <summary>One row of weapons.tsv: a class tab, a weapon script and the in-game names it covers.</summary>
    sealed class WeaponInfo
    {
        static readonly Regex TopLevelComma = new(@",\s*(?![^()]*\))");
        static readonly Regex BracketNote = new(@"^(.*?)\s*\((.*)\)$");

        public string Group = "";
        public string Script = "";
        /// <summary>Comma-separated names; a bracketed note may follow a name, e.g. "Scattergun, Back Scatter (+ reskins)".</summary>
        public string Names = "";
        public bool Explosive;
        /// <summary>The outlined copy of the crosshair this weapon draws by default, or null when it draws none (PDAs, sapper, lunchboxes).</summary>
        public (string Crosshair, int Size)? StockOutline;

        /// <summary>The names split at commas outside brackets, so "(+ festive, botkiller)" stays in one piece.</summary>
        string[] NameList => TopLevelComma.Split(Names);

        /// <summary>The first name without its bracketed note, e.g. "B.A.S.E. Jumper".</summary>
        public string Title => BracketNote.Match(NameList[0]) is { Success: true } m ? m.Groups[1].Value : NameList[0];

        /// <summary>The bracketed note on the first name, if any.</summary>
        public string? Note => BracketNote.Match(NameList[0]) is { Success: true } m ? m.Groups[2].Value : null;

        public IEnumerable<string> OtherNames => NameList.Skip(1);

        /// <summary>The weapons in the bundled catalogue whose script is bundled too, with what their scripts say about them.</summary>
        public static List<WeaponInfo> LoadBundled()
        {
            var list = new List<WeaponInfo>();
            foreach (var p in Assets.TsvRows(Assets.Text("weapons.tsv")))
            {
                if (p.Length < 3 || !Assets.HasScript(p[1])) continue;
                string script = Assets.Script(p[1]);
                list.Add(new WeaponInfo
                {
                    Group = p[0],
                    Script = p[1],
                    Names = p[2],
                    Explosive = Packager.IsExplosive(script),
                    StockOutline = StockOutlinePreset.TryGet(script, out var crosshair, out int size) ? (crosshair, size) : null,
                });
            }
            return list;
        }
    }

    /// <summary>
    /// The loadout being built: which weapon scripts get which crosshair, at what size, with which explosion.
    /// It keeps two rules so callers never check them again: every assignment names a weapon in the catalogue,
    /// and only explosive weapons carry an explosion effect.
    /// </summary>
    /// <remarks>
    /// A saved assignment can name a crosshair that is missing for now, because its .vtf could not be read. It is
    /// kept, so saving the profile does not lose it, but it is not
    /// <see cref="Ready"/>. It becomes ready as soon as a crosshair with that name is imported.
    /// </remarks>
    sealed class Loadout
    {
        readonly IReadOnlyList<WeaponInfo> weapons;
        readonly Func<string, bool> crosshairExists;
        readonly Dictionary<string, Assignment> byScript = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Starts from saved assignments, dropping those whose weapon is not in the catalogue.</summary>
        public Loadout(IReadOnlyList<WeaponInfo> weapons, Func<string, bool> crosshairExists, IEnumerable<Assignment> saved)
        {
            this.weapons = weapons;
            this.crosshairExists = crosshairExists;
            Take(saved);
        }

        /// <summary>Adds saved assignments later on, under the same rules as at the start.</summary>
        public void Restore(IEnumerable<Assignment> saved)
        {
            if (Take(saved)) Changed?.Invoke(this, EventArgs.Empty);
        }

        bool Take(IEnumerable<Assignment> saved)
        {
            bool any = false;
            foreach (var a in saved)
            {
                var weapon = weapons.FirstOrDefault(w => w.Script.Equals(a.Script, StringComparison.OrdinalIgnoreCase));
                if (weapon == null) continue;
                byScript[weapon.Script] = weapon.Explosive ? a : a with { Explosion = "" };
                any = true;
            }
            return any;
        }

        public IReadOnlyList<WeaponInfo> Weapons => weapons;

        /// <summary>Raised after every change.</summary>
        public event EventHandler? Changed;

        public int Count => byScript.Count;

        /// <summary>Every assignment, ordered by script. This is what the profile keeps.</summary>
        public List<Assignment> Assignments => [.. byScript.Values.OrderBy(a => a.Script, StringComparer.OrdinalIgnoreCase)];

        /// <summary>The assignments whose crosshair is there, ordered by script. This is what goes into a package.</summary>
        public List<Assignment> Ready => Assignments.FindAll(a => !IsMissing(a));

        /// <summary>True while the assignment's crosshair is missing, so it cannot be shown or packaged.</summary>
        public bool IsMissing(Assignment a) => !crosshairExists(a.Crosshair);

        /// <summary>The weapon's assignment, or null while it keeps its stock crosshair.</summary>
        public Assignment? For(WeaponInfo weapon) => byScript.GetValueOrDefault(weapon.Script);

        /// <summary>
        /// Gives the weapons this crosshair and size. Weapons that already had a crosshair keep their explosion
        /// (it changes only through <see cref="SetExplosion"/>); explosive weapons getting their first crosshair
        /// start with <paramref name="explosionForNew"/>.
        /// </summary>
        public void Assign(IEnumerable<WeaponInfo> targets, string crosshair, int size, string explosionForNew) =>
            Assign(targets, crosshair, _ => size, explosionForNew);

        /// <summary>
        /// Gives the weapons this crosshair, each at its own size: a weapon that already uses it keeps the size it
        /// has, the others start at <paramref name="startSize"/>. Explosions follow the same rule as in
        /// <see cref="Assign(IEnumerable{WeaponInfo}, string, int, string)"/>.
        /// </summary>
        public void Pick(IEnumerable<WeaponInfo> targets, string crosshair, int startSize, string explosionForNew) =>
            Assign(targets, crosshair, a => a.Crosshair.Equals(crosshair, StringComparison.OrdinalIgnoreCase) ? a.Size : startSize, explosionForNew);

        void Assign(IEnumerable<WeaponInfo> targets, string crosshair, Func<Assignment, int> sizeFor, string explosionForNew)
        {
            if (!crosshairExists(crosshair)) throw new ArgumentException("Unknown crosshair: " + crosshair, nameof(crosshair));
            foreach (var w in targets)
            {
                var start = For(w) ?? new Assignment { Script = w.Script, Explosion = w.Explosive ? explosionForNew : "" };
                byScript[w.Script] = start with { Crosshair = crosshair, Size = sizeFor(start) };
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Changes the drawn size of those weapons that have a crosshair.</summary>
        public void SetSize(IEnumerable<WeaponInfo> targets, int size) => Edit(targets, a => a with { Size = size });

        /// <summary>Changes the explosion of those weapons that have a crosshair and are explosive.</summary>
        public void SetExplosion(IEnumerable<WeaponInfo> targets, string explosion) =>
            Edit(targets.Where(w => w.Explosive), a => a with { Explosion = explosion });

        /// <summary>Sends the weapons back to their stock crosshair.</summary>
        public void Reset(IEnumerable<WeaponInfo> targets)
        {
            bool changed = false;
            foreach (var w in targets) changed |= byScript.Remove(w.Script);
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }

        public void ResetAll()
        {
            if (byScript.Count == 0) return;
            byScript.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Gives every weapon the outlined copy of its stock crosshair at the stock drawn size. Weapons that draw no
        /// crosshair go back to stock. Explosion choices stay as they were.
        /// </summary>
        /// <returns>How many weapons got a crosshair, and how many were left alone because the outlined texture is missing.</returns>
        public (int Set, int Missing) ApplyStockPreset()
        {
            int set = 0, missing = 0;
            foreach (var w in weapons)
            {
                if (w.StockOutline is not { } stock)
                {
                    byScript.Remove(w.Script);
                    continue;
                }
                if (!crosshairExists(stock.Crosshair))
                {
                    missing++;
                    continue;
                }
                byScript[w.Script] = (For(w) ?? new Assignment { Script = w.Script }) with { Crosshair = stock.Crosshair, Size = stock.Size };
                set++;
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return (set, missing);
        }

        void Edit(IEnumerable<WeaponInfo> targets, Func<Assignment, Assignment> edit)
        {
            bool changed = false;
            foreach (var w in targets)
            {
                if (!byScript.TryGetValue(w.Script, out var a)) continue;
                byScript[w.Script] = edit(a);
                changed = true;
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

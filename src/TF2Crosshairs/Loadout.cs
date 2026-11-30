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

        /// <summary>The names split at commas outside brackets, so "(+ festive, botkiller)" stays in one piece.</summary>
        string[] NameList => TopLevelComma.Split(Names);

        /// <summary>The first name without its bracketed note, e.g. "B.A.S.E. Jumper".</summary>
        public string Title => BracketNote.Match(NameList[0]) is { Success: true } m ? m.Groups[1].Value : NameList[0];

        /// <summary>The bracketed note on the first name, if any.</summary>
        public string? Note => BracketNote.Match(NameList[0]) is { Success: true } m ? m.Groups[2].Value : null;

        public IEnumerable<string> OtherNames => NameList.Skip(1);

        /// <summary>The weapons in the bundled catalogue whose script is bundled too.</summary>
        public static List<WeaponInfo> LoadBundled() =>
        [
            .. Assets.TsvRows(Assets.Text("weapons.tsv"))
                .Where(p => p.Length >= 3 && Assets.HasScript(p[1]))
                .Select(p => new WeaponInfo { Group = p[0], Script = p[1], Names = p[2], Explosive = Packager.IsExplosive(Assets.Script(p[1])) }),
        ];
    }

    /// <summary>
    /// The loadout being built: which weapon scripts get which crosshair, at what size, with which explosion.
    /// It keeps two rules so callers never check them again: every assignment names a weapon in the catalogue
    /// and a crosshair that exists, and only explosive weapons carry an explosion effect.
    /// </summary>
    /// <remarks>
    /// Crosshairs are only ever added during a session, never removed, so checking a crosshair when it is
    /// assigned or restored is enough.
    /// </remarks>
    sealed class Loadout(IReadOnlyList<WeaponInfo> weapons, Func<string, bool> crosshairExists)
    {
        readonly Dictionary<string, Assignment> byScript = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<WeaponInfo> Weapons => weapons;

        /// <summary>Raised after every change made through this class except <see cref="Restore"/>.</summary>
        public event EventHandler? Changed;

        public int Count => byScript.Count;

        /// <summary>Copies of every assignment, ordered by script.</summary>
        public List<Assignment> Assignments =>
            [.. byScript.Values.OrderBy(a => a.Script, StringComparer.OrdinalIgnoreCase).Select(a => a.Clone())];

        /// <summary>A copy of the weapon's assignment, or null while it keeps its stock crosshair.</summary>
        public Assignment? For(WeaponInfo weapon) => byScript.TryGetValue(weapon.Script, out var a) ? a.Clone() : null;

        /// <summary>
        /// Replaces the loadout with saved assignments, dropping those whose weapon or crosshair is gone.
        /// Loading is not a change, so this does not raise <see cref="Changed"/>.
        /// </summary>
        public void Restore(IEnumerable<Assignment> saved)
        {
            byScript.Clear();
            foreach (var a in saved)
            {
                var weapon = weapons.FirstOrDefault(w => w.Script.Equals(a.Script, StringComparison.OrdinalIgnoreCase));
                if (weapon == null || !crosshairExists(a.Crosshair)) continue;
                var copy = a.Clone();
                if (!weapon.Explosive) copy.Explosion = "";
                byScript[weapon.Script] = copy;
            }
        }

        /// <summary>Gives the weapons this crosshair, size and explosion; the explosion only sticks to explosive weapons.</summary>
        public void Assign(IEnumerable<WeaponInfo> targets, string crosshair, int size, string explosion)
        {
            if (!crosshairExists(crosshair)) throw new ArgumentException("Unknown crosshair: " + crosshair, nameof(crosshair));
            foreach (var w in targets)
            {
                var a = GetOrAdd(w);
                a.Crosshair = crosshair;
                a.Size = size;
                a.Explosion = w.Explosive ? explosion : "";
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Changes the drawn size of those weapons that have a crosshair.</summary>
        public void SetSize(IEnumerable<WeaponInfo> targets, int size) => Edit(targets, a => a.Size = size);

        /// <summary>Changes the explosion of those weapons that have a crosshair and are explosive.</summary>
        public void SetExplosion(IEnumerable<WeaponInfo> targets, string explosion) => Edit(targets.Where(w => w.Explosive), a => a.Explosion = explosion);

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
        /// Gives every weapon an outlined copy of its stock crosshair at the stock drawn size. Weapons that draw no
        /// crosshair (PDAs, sapper, lunchboxes) go back to stock. Explosion choices stay as they were.
        /// </summary>
        /// <returns>How many weapons got a crosshair, and how many were left alone because the outlined texture is missing.</returns>
        public (int Set, int Missing) ApplyStockPreset()
        {
            int set = 0, missing = 0;
            foreach (var w in weapons)
            {
                if (!StockOutlinePreset.TryGet(Assets.Script(w.Script), out var crosshair, out int size))
                {
                    byScript.Remove(w.Script);
                    continue;
                }
                if (!crosshairExists(crosshair))
                {
                    missing++;
                    continue;
                }
                var a = GetOrAdd(w);
                a.Crosshair = crosshair;
                a.Size = size;
                set++;
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return (set, missing);
        }

        Assignment GetOrAdd(WeaponInfo w)
        {
            if (!byScript.TryGetValue(w.Script, out var a)) byScript[w.Script] = a = new Assignment { Script = w.Script };
            return a;
        }

        void Edit(IEnumerable<WeaponInfo> targets, Action<Assignment> edit)
        {
            bool changed = false;
            foreach (var w in targets)
            {
                if (!byScript.TryGetValue(w.Script, out var a)) continue;
                edit(a);
                changed = true;
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

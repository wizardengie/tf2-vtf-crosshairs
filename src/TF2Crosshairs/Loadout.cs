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
    /// It keeps two rules so callers never check them again: every assignment names a weapon in the catalogue
    /// and a crosshair that exists, and only explosive weapons carry an explosion effect.
    /// </summary>
    /// <remarks>
    /// Crosshairs are only ever added during a session, never removed (see <see cref="CrosshairLibrary"/>), so
    /// checking a crosshair when it is assigned or loaded is enough.
    /// </remarks>
    sealed class Loadout
    {
        readonly IReadOnlyList<WeaponInfo> weapons;
        readonly Func<string, bool> crosshairExists;
        readonly Dictionary<string, Assignment> byScript = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Starts from saved assignments, dropping those whose weapon or crosshair is gone.</summary>
        public Loadout(IReadOnlyList<WeaponInfo> weapons, Func<string, bool> crosshairExists, IEnumerable<Assignment> saved)
        {
            this.weapons = weapons;
            this.crosshairExists = crosshairExists;
            foreach (var a in saved)
            {
                var weapon = weapons.FirstOrDefault(w => w.Script.Equals(a.Script, StringComparison.OrdinalIgnoreCase));
                if (weapon == null || !crosshairExists(a.Crosshair)) continue;
                byScript[weapon.Script] = weapon.Explosive ? a : a with { Explosion = "" };
            }
        }

        public IReadOnlyList<WeaponInfo> Weapons => weapons;

        /// <summary>Raised after every change.</summary>
        public event EventHandler? Changed;

        public int Count => byScript.Count;

        /// <summary>Every assignment, ordered by script.</summary>
        public List<Assignment> Assignments => [.. byScript.Values.OrderBy(a => a.Script, StringComparer.OrdinalIgnoreCase)];

        /// <summary>The weapon's assignment, or null while it keeps its stock crosshair.</summary>
        public Assignment? For(WeaponInfo weapon) => byScript.GetValueOrDefault(weapon.Script);

        /// <summary>
        /// Gives the weapons this crosshair and size. Weapons that already had a crosshair keep their explosion
        /// (it changes only through <see cref="SetExplosion"/>); explosive weapons getting their first crosshair
        /// start with <paramref name="explosionForNew"/>.
        /// </summary>
        public void Assign(IEnumerable<WeaponInfo> targets, string crosshair, int size, string explosionForNew)
        {
            if (!crosshairExists(crosshair)) throw new ArgumentException("Unknown crosshair: " + crosshair, nameof(crosshair));
            foreach (var w in targets)
            {
                var start = For(w) ?? new Assignment { Script = w.Script, Explosion = w.Explosive ? explosionForNew : "" };
                byScript[w.Script] = start with { Crosshair = crosshair, Size = size };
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

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TF2Crosshairs
{
    sealed class CrosshairInfo
    {
        public string Name = "";
        public string Pack = "";
        public byte[] Vtf = [];
        public Bitmap Image = null!;
        public string? SourcePath;   // set for crosshairs the user imported
    }

    /// <summary>
    /// The crosshairs the player can pick: the bundled ones in catalogue order, then the imported ones.
    /// Crosshairs are added or have their texture replaced, never removed; <see cref="Loadout"/> relies on that.
    /// </summary>
    sealed class CrosshairLibrary
    {
        const string CustomPack = "Custom";

        readonly List<CrosshairInfo> items = [];

        public IReadOnlyList<CrosshairInfo> Items => items;

        public CrosshairInfo? Find(string? name) =>
            string.IsNullOrEmpty(name) ? null : items.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public bool Contains(string name) => Find(name) != null;

        /// <summary>The crosshairs embedded in the exe, in the order and packs crosshairs.tsv gives, then any it does not list.</summary>
        public static CrosshairLibrary LoadBundled()
        {
            var library = new CrosshairLibrary();
            var packs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (var parts in Assets.TsvRows(Assets.Text("crosshairs.tsv")))
            {
                if (parts.Length < 2) continue;
                packs[parts[0]] = parts[1];
                order.Add(parts[0]);
            }
            var names = Assets.CrosshairNames().ToList();
            foreach (var name in order.Where(n => names.Contains(n, StringComparer.OrdinalIgnoreCase))
                                     .Concat(names.Where(n => !packs.ContainsKey(n))))
            {
                if (library.Contains(name)) continue;
                byte[] vtf = Assets.Crosshair(name);
                try
                {
                    library.items.Add(new CrosshairInfo { Name = name, Pack = packs.GetValueOrDefault(name, "Other"), Vtf = vtf, Image = Vtf.Decode(vtf) });
                }
                catch (Exception)
                {
                    // a broken bundled file should not take the whole app down
                }
            }
            return library;
        }

        /// <summary>Reloads crosshairs imported in an earlier session; returns the names that could not be read.</summary>
        public List<string> LoadImported(IEnumerable<KeyValuePair<string, string>> saved)
        {
            var missing = new List<string>();
            foreach (var (name, path) in saved)
            {
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    AddOrReplace(name, bytes, Vtf.Decode(bytes), path);
                }
                catch (Exception)
                {
                    missing.Add(name);
                }
            }
            return missing;
        }

        /// <summary>
        /// Loads one .vtf as a custom crosshair and returns the name it got: the file name made safe for a material
        /// path, with "_custom" added when a bundled crosshair already has that name. Importing a file with the name
        /// of an earlier import replaces that one's texture.
        /// </summary>
        public string Import(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var image = Vtf.Decode(bytes);
            string name = Regex.Replace(Path.GetFileNameWithoutExtension(path), "[^A-Za-z0-9_\\-]", "_");
            if (name.Length == 0) name = "custom";
            if (Find(name) is { SourcePath: null }) name += "_custom";
            AddOrReplace(name, bytes, image, path);
            return name;
        }

        void AddOrReplace(string name, byte[] vtf, Bitmap image, string sourcePath)
        {
            if (Find(name) is { } existing)
            {
                existing.Vtf = vtf;
                existing.Image.Dispose();
                existing.Image = image;
                existing.SourcePath = sourcePath;
                return;
            }
            items.Add(new CrosshairInfo { Name = name, Pack = CustomPack, Vtf = vtf, Image = image, SourcePath = sourcePath });
        }
    }
}

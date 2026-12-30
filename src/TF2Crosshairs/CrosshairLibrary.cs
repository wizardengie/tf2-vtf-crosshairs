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
        public string? SourcePath;   // where the user imported it from; null for bundled crosshairs
    }

    /// <summary>
    /// The crosshairs the player can pick: the bundled ones in catalogue order, then the imported ones.
    /// Crosshairs are added or have their texture replaced, never removed.
    /// </summary>
    /// <remarks>
    /// Every imported .vtf is copied into a folder of the app's own, and that copy is what later starts read. So the
    /// user can move or delete the original, and installing can clear the TF2 folder without losing a texture.
    /// </remarks>
    sealed class CrosshairLibrary
    {
        const string CustomPack = "Custom";
        static readonly Regex UnsafeInName = new("[^A-Za-z0-9_\\-]");

        readonly List<CrosshairInfo> items = [];
        readonly string copiesFolder;

        CrosshairLibrary(string copiesFolder) => this.copiesFolder = copiesFolder;

        string CopyOf(string name) => Path.Combine(copiesFolder, name + ".vtf");

        public IReadOnlyList<CrosshairInfo> Items => items;

        public CrosshairInfo? Find(string? name) =>
            string.IsNullOrEmpty(name) ? null : items.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public bool Contains(string name) => Find(name) != null;

        /// <summary>The crosshairs embedded in the exe, in the order and packs crosshairs.tsv gives, then any it does not list.</summary>
        /// <param name="copiesFolder">Where the library keeps its copies of imported crosshairs.</param>
        public static CrosshairLibrary LoadBundled(string copiesFolder)
        {
            var library = new CrosshairLibrary(copiesFolder);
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

        /// <summary>
        /// Reloads crosshairs imported in an earlier session; returns the names that could not be read. The app's copy
        /// counts once the entry is marked as copied. Before that the original file does, as in versions up to 1.4.1.
        /// What is left is the texture the last install put into TF2. Whatever was read becomes the copy.
        /// </summary>
        /// <param name="installedVtf">Gives the path an installed crosshair has in the TF2 folder, if that is known.</param>
        public List<string> LoadImported(IEnumerable<CustomCrosshair> saved, Func<string, string>? installedVtf = null)
        {
            var missing = new List<string>();
            foreach (var custom in saved)
            {
                string name = custom.Name;
                if (name.Length == 0 || UnsafeInName.IsMatch(name)) // never written by the app, and it becomes a file name here
                {
                    missing.Add(name);
                    continue;
                }
                string copy = CopyOf(name);
                List<string> places = custom.Copied ? [copy, custom.Path] : [custom.Path, copy];
                if (installedVtf != null) places.Add(installedVtf(name));
                string? found = places.Find(file => TryLoad(name, file, custom.Path));
                if (found == null)
                {
                    missing.Add(name);
                    continue;
                }
                try
                {
                    if (found != copy) KeepCopy(name, Find(name)!.Vtf);
                    custom.Copied = true;
                }
                catch (Exception)
                {
                    // it is loaded; the next start tries to copy it again
                }
            }
            return missing;
        }

        bool TryLoad(string name, string file, string importedFrom)
        {
            try
            {
                var bytes = File.ReadAllBytes(file);
                AddOrReplace(name, bytes, Vtf.Decode(bytes), importedFrom);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        void KeepCopy(string name, byte[] vtf)
        {
            Directory.CreateDirectory(copiesFolder);
            string copy = CopyOf(name), unfinished = copy + ".new";
            try
            {
                File.WriteAllBytes(unfinished, vtf);
                File.Move(unfinished, copy, overwrite: true); // so a failed write leaves an earlier copy whole
            }
            catch
            {
                try { File.Delete(unfinished); } catch { /* the first error is the one to report */ }
                throw;
            }
        }

        /// <summary>
        /// Loads one .vtf as a custom crosshair and returns the name it got: the file name made safe for a material
        /// path, with "_custom" added when a bundled crosshair already has that name. Importing a file with the same
        /// file name as an earlier import replaces that one's texture; a different file gets a number. Throws, with nothing added, when the file is not a
        /// readable .vtf or the app's copy cannot be written.
        /// </summary>
        public string Import(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var image = Vtf.Decode(bytes);
            string name = NameFor(path);
            KeepCopy(name, bytes);
            AddOrReplace(name, bytes, image, path);
            return name;
        }

        string NameFor(string path)
        {
            string safe = UnsafeInName.Replace(Path.GetFileNameWithoutExtension(path), "_");
            if (safe.Length == 0) safe = "custom";
            if (Find(safe) is { SourcePath: null }) safe += "_custom";
            string name = safe;
            for (int n = 2; Find(name) is { } taken && !SameFileName(taken.SourcePath, path); n++) name = safe + "_" + n;
            return name;
        }

        static bool SameFileName(string? a, string b) =>
            string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);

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

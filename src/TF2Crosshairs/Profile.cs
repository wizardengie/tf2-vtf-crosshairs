using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TF2Crosshairs
{
    /// <summary>A crosshair the user imported, as the profile remembers it.</summary>
    public sealed class CustomCrosshair(string name, string path, bool copied = false)
    {
        public string Name { get; } = name;
        /// <summary>The .vtf it was imported from.</summary>
        public string Path { get; } = path;
        /// <summary>
        /// True once the app has its own copy of this import. Versions up to 1.4.1 neither make copies nor keep this
        /// mark, so without it a copy may be older than the file at <see cref="Path"/>.
        /// </summary>
        public bool Copied { get; set; } = copied;
    }

    /// <summary>What the user set up last time, saved under %APPDATA%\TF2Crosshairs so it survives restarts.</summary>
    public sealed class Profile
    {
        public string? TfFolder;
        public string Team = Theme.Red.Team;
        /// <summary>The release tag the user chose to skip, so the update bar stays hidden until a newer one.</summary>
        public string? SkippedUpdate;
        public readonly List<Assignment> Assignments = [];
        public readonly List<CustomCrosshair> CustomCrosshairs = [];
        /// <summary>
        /// True while this profile is empty because the file on disk could not be read. The first
        /// <see cref="Save"/> then moves that file aside instead of writing over it.
        /// </summary>
        public bool Unreadable { get; private set; }
        /// <summary>True when the last <see cref="Save"/> failed, so the file on disk is behind this profile.</summary>
        public bool SaveFailed { get; private set; }
        /// <summary>
        /// True when the user sent every weapon back to stock. Without it, a profile that has no assignments just has
        /// none yet (or lost them to a version before 1.4.2), and the app starts from what is installed in TF2.
        /// </summary>
        public bool Emptied;

        /// <summary>%APPDATA%\TF2Crosshairs, which also gets the crash log and the copies of custom crosshairs.</summary>
        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TF2Crosshairs");

        public static string DefaultPath => Path.Combine(Folder, "profile.txt");

        /// <summary>Where the app keeps its own copy of every imported .vtf.</summary>
        public static string CustomCrosshairFolder => Path.Combine(Folder, "custom");

        /// <summary>Loads the profile, or starts an empty <see cref="Unreadable"/> one when the file cannot be read.</summary>
        public static Profile LoadOrStartEmpty(string path)
        {
            try { return Load(path); }
            catch (Exception) { return new Profile { Unreadable = true }; }
        }

        public static Profile Load(string path)
        {
            var p = new Profile();
            if (!File.Exists(path)) return p;
            foreach (var raw in File.ReadAllLines(path))
            {
                var parts = raw.Split('\t');
                switch (parts[0])
                {
                    case "tf":
                        if (parts.Length > 1) p.TfFolder = parts[1];
                        break;
                    case "team":
                        if (parts.Length > 1) p.Team = parts[1];
                        break;
                    case "emptied":
                        p.Emptied = true;
                        break;
                    case "skipupdate":
                        if (parts.Length > 1) p.SkippedUpdate = parts[1];
                        break;
                    case "custom":
                        if (parts.Length > 2) p.CustomCrosshairs.Add(new(parts[1], parts[2], copied: parts.Length > 3 && parts[3] == "copied"));
                        break;
                    case "weapon":
                        if (parts.Length > 2)
                        {
                            p.Assignments.Add(new Assignment
                            {
                                Script = parts[1],
                                Crosshair = parts[2],
                                Size = parts.Length > 3 && int.TryParse(parts[3], out int size) && size > 0 ? size : 64,
                                Explosion = parts.Length > 4 && ExplosionEffects.IsKnown(parts[4]) ? parts[4] : "",
                            });
                        }
                        break;
                }
            }
            return p;
        }

        public void Save(string path)
        {
            SaveFailed = true; // until the file is written
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(TfFolder)) sb.Append("tf\t").Append(TfFolder).Append("\r\n");
            sb.Append("team\t").Append(Team).Append("\r\n");
            if (!string.IsNullOrEmpty(SkippedUpdate)) sb.Append("skipupdate\t").Append(SkippedUpdate).Append("\r\n");
            foreach (var c in CustomCrosshairs) sb.Append("custom\t").Append(c.Name).Append('\t').Append(c.Path).Append(c.Copied ? "\tcopied" : "").Append("\r\n");
            if (Emptied) sb.Append("emptied\r\n");
            foreach (var a in Assignments) sb.Append("weapon\t").Append(a.ToTsv()).Append("\r\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (Unreadable)
            {
                if (File.Exists(path)) File.Move(path, path + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak");
                Unreadable = false;
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            SaveFailed = false;
        }
    }
}

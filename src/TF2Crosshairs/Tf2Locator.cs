using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.RegularExpressions;

namespace TF2Crosshairs
{
    /// <summary>Finds the Team Fortress 2 "tf" folder through Steam's registry keys and library list.</summary>
    public static class Tf2Locator
    {
        public static string? FindTfFolder()
        {
            foreach (var steam in SteamRoots())
            {
                var libraries = new List<string> { steam };
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    string text;
                    try { text = File.ReadAllText(vdf); } catch { continue; }
                    foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                        libraries.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
                }
                foreach (var lib in libraries)
                {
                    string tf = Path.Combine(lib, "steamapps", "common", "Team Fortress 2", "tf");
                    if (IsTfFolder(tf)) return Path.GetFullPath(tf);
                }
            }
            return null;
        }

        static IEnumerable<string> SteamRoots()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string?[] candidates =
            [
                ReadRegistry(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                ReadRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                ReadRegistry(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"),
            ];
            foreach (var c in candidates)
            {
                if (string.IsNullOrEmpty(c)) continue;
                string p = c.Replace('/', '\\');
                if (Directory.Exists(p) && seen.Add(p)) yield return p;
            }
        }

        static string? ReadRegistry(RegistryKey hive, string key, string name)
        {
            try
            {
                using var k = hive.OpenSubKey(key);
                return k?.GetValue(name) as string;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Accepts the "Team Fortress 2" folder, its "tf" folder, or any folder inside "tf" (such as
        /// "tf\custom" or a mod folder in it). Returns the "tf" folder.
        /// </summary>
        /// <remarks>
        /// The folder picker returns the subfolder that is highlighted when "Select Folder" is clicked, not the
        /// folder being shown, so someone looking inside tf\custom easily ends up with tf\custom\some_hud.
        /// Walking up to the tf folder accepts that instead of rejecting it.
        /// </remarks>
        public static string? NormalizeTfFolder(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())); } catch { return null; }
            string child = Path.Combine(full, "tf");
            if (IsTfFolder(child)) return child;
            for (string? p = full; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                if (IsTfFolder(p)) return p;
            return null;
        }

        /// <summary>
        /// A folder named "tf" with gameinfo.txt, or tf2_misc_dir.vpk when gameinfo.txt is missing
        /// (a half-verified install or a cleanup tool can remove it).
        /// </summary>
        public static bool IsTfFolder([NotNullWhen(true)] string? path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                return string.Equals(Path.GetFileName(path.TrimEnd('\\', '/')), "tf", StringComparison.OrdinalIgnoreCase) &&
                       (File.Exists(Path.Combine(path, "gameinfo.txt")) || File.Exists(Path.Combine(path, "tf2_misc_dir.vpk")));
            }
            catch
            {
                return false;
            }
        }

        public static string CustomFolder(string tf) => Path.Combine(tf, "custom");

        /// <summary>Value of cl_crosshair_file saved in cfg/config.cfg, or null when it is not there.</summary>
        public static string? ReadCrosshairFileCvar(string tf)
        {
            try
            {
                string cfg = Path.Combine(tf, "cfg", "config.cfg");
                if (!File.Exists(cfg)) return null;
                var m = Regex.Match(File.ReadAllText(cfg), "^\\s*cl_crosshair_file\\s+\"?([^\"\\r\\n]*)\"?",
                    RegexOptions.Multiline | RegexOptions.IgnoreCase);
                return m.Success ? m.Groups[1].Value.Trim() : null;
            }
            catch
            {
                return null;
            }
        }
    }
}

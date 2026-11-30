using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TF2Crosshairs
{
    /// <summary>A newer release on GitHub and the download that matches the running exe.</summary>
    sealed class UpdateInfo
    {
        public Version Version = new();
        public string Tag = "";
        public string PageUrl = "";
        public string DownloadUrl = "";
        public long Size;
        /// <summary>Lowercase hex SHA-256 that GitHub reports for the download.</summary>
        public string Sha256 = "";
    }

    /// <summary>
    /// Checks the GitHub releases for a newer version, downloads it next to the running exe and swaps it in.
    /// </summary>
    /// <remarks>
    /// Windows will not let a running exe be overwritten, but it does let it be renamed. So the swap renames the
    /// running exe to .old, moves the download into its place, starts it with --updated &lt;pid&gt;, and exits; the
    /// new copy waits for the old process to end and deletes the .old file.
    /// </remarks>
    static class Updater
    {
        const string Repo = "wizardengie/tf2-vtf-crosshairs";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
        const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";

        /// <summary>The release download that matches this build: the self-contained or the slim exe.</summary>
#if SELF_CONTAINED
        const string AssetName = "TF2Crosshairs.exe";
#else
        const string AssetName = "TF2Crosshairs-slim.exe";
#endif

        /// <summary>The version from the project file, as major.minor.patch.</summary>
        /// <remarks>Declared before <see cref="Http"/>: static fields are initialised in source order and the client reads this.</remarks>
        public static Version CurrentVersion { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));

        static readonly HttpClient Http = CreateClient();

        static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // each call sets its own deadline
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TF2Crosshairs/" + CurrentVersion); // GitHub requires one
            return http;
        }

        /// <summary>The running exe, or null when it cannot update itself (a dev build run from bin, not a published single file).</summary>
#pragma warning disable IL3000 // an empty Location is exactly the signal: it is only empty inside a single-file bundle
        static string? ExePath =>
            string.IsNullOrEmpty(typeof(Updater).Assembly.Location) ? Environment.ProcessPath : null;
#pragma warning restore IL3000

        public static bool CanUpdate => ExePath != null;

        /// <summary>The newer release, or null when this is the latest, the check failed, or this build cannot update.</summary>
        public static async Task<UpdateInfo?> CheckAsync()
        {
            if (!CanUpdate) return null;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                return ParseRelease(doc.RootElement);
            }
            catch
            {
                return null; // offline, rate limited or GitHub changed: try again next start
            }
        }

        static UpdateInfo? ParseRelease(JsonElement release)
        {
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
            version = Normalize(version);
            if (version <= CurrentVersion) return null;

            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(asset.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                // Without GitHub's checksum the download cannot be checked, so leave it to the releases page.
                string digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
                if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
                return new UpdateInfo
                {
                    Version = version,
                    Tag = tag,
                    PageUrl = release.TryGetProperty("html_url", out var page) ? page.GetString() ?? ReleasesPage : ReleasesPage,
                    DownloadUrl = asset.GetProperty("browser_download_url").GetString() ?? "",
                    Size = asset.GetProperty("size").GetInt64(),
                    Sha256 = digest["sha256:".Length..].ToLowerInvariant(),
                };
            }
            return null;
        }

        /// <summary>
        /// Downloads the update to "&lt;exe&gt;.new" and checks its size and SHA-256. Reports progress from 0 to 1.
        /// Throws <see cref="UnauthorizedAccessException"/> when the exe's folder is not writable.
        /// </summary>
        public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double> progress, CancellationToken cancel)
        {
            string exe = ExePath ?? throw new InvalidOperationException("This build cannot update itself.");
            string target = exe + ".new";
            try
            {
                using var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
                await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    int read;
                    while ((read = await ReadWithIdleTimeout(source, buffer, cancel).ConfigureAwait(false)) > 0)
                    {
                        await file.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                        hash.AppendData(buffer, 0, read);
                        done += read;
                        if (done > update.Size) throw new InvalidDataException("The download is larger than GitHub says it should be.");
                        progress.Report(update.Size > 0 ? (double)done / update.Size : 0);
                    }
                    if (done != update.Size) throw new InvalidDataException("The download stopped before it finished.");
                }
                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != update.Sha256)
                    throw new InvalidDataException("The download does not match the checksum GitHub lists for it.");
                return target;
            }
            catch
            {
                TryDelete(target);
                throw;
            }
        }

        /// <summary>One read from the network, given up when no data arrives for 30 seconds.</summary>
        static async Task<int> ReadWithIdleTimeout(Stream source, byte[] buffer, CancellationToken cancel)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                return await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new TimeoutException("The download stalled.");
            }
        }

        /// <summary>Puts the downloaded exe in place of the running one and starts it. The caller then closes the app.</summary>
        public static void InstallAndRestart(string downloaded)
        {
            string exe = ExePath ?? throw new InvalidOperationException("This build cannot update itself.");
            string old = exe + ".old";
            TryDelete(old);
            File.Move(exe, old); // allowed while the exe runs
            try
            {
                File.Move(downloaded, exe);
            }
            catch
            {
                File.Move(old, exe); // put the running version back
                throw;
            }
            try
            {
                Process.Start(new ProcessStartInfo(exe, ["--updated", Environment.ProcessId.ToString()]) { UseShellExecute = false });
            }
            catch
            {
                // The new exe is in place but would not start; go back so the user is not left with neither.
                File.Move(exe, downloaded, overwrite: true);
                File.Move(old, exe);
                throw;
            }
        }

        /// <summary>
        /// Run at startup with the arguments after "--updated": waits for the old copy to exit and deletes its
        /// .old file. Also removes a .old or .new left behind by an update that was interrupted.
        /// </summary>
        public static void CleanUp(string? oldPid)
        {
            string? exe = ExePath;
            if (exe == null) return;
            if (int.TryParse(oldPid, out int pid))
            {
                try
                {
                    using var previous = Process.GetProcessById(pid);
                    previous.WaitForExit(10_000); // it is saving the profile on its way out
                }
                catch
                {
                    // already gone
                }
            }
            TryDelete(exe + ".old");
            TryDelete(exe + ".new");
        }

        public static void OpenReleasesPage(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { /* no browser: nothing more to do */ }
        }

        static Version Normalize(Version v) => new(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { /* still locked or read-only: try again next start */ }
        }
    }
}

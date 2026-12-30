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
        /// <summary>Lowercase hex SHA-256 that GitHub reports for the download, or "" when it lists none.</summary>
        public string Sha256 = "";
        /// <summary>False when the download has no checksum: the app then only points to the release page.</summary>
        public bool CanInstall => Sha256.Length > 0;
    }

    /// <summary>
    /// Checks the GitHub releases for a newer version, downloads it next to the running exe and swaps it in.
    /// </summary>
    /// <remarks>
    /// Windows will not let a running exe be overwritten, but it does let it be renamed. So the swap renames the
    /// running exe to .old, moves the download into its place and starts it with --updated &lt;pid&gt;. The new copy
    /// signals once its window is up (<see cref="ConfirmStarted"/>); if it exits or stays silent instead, the old
    /// copy undoes the swap. Only a new copy that started deletes the .old file.
    /// </remarks>
    static class Updater
    {
        const string Repo = "wizardengie/tf2-vtf-crosshairs";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
        const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
        static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(30);
        static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

        /// <summary>The release download that matches this build: the self-contained or the slim exe.</summary>
#if SELF_CONTAINED
        const string AssetName = "TF2Crosshairs.exe";
#else
        const string AssetName = "TF2Crosshairs-slim.exe";
#endif

        /// <summary>The version from the project file, as major.minor.patch, with a fourth part only when it has one.</summary>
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

        /// <summary>The newer release, or null when this is the latest, the check failed, or this build cannot update. Never throws.</summary>
        public static async Task<UpdateInfo?> CheckAsync()
        {
            try
            {
                if (ExePath == null) return null;
                using var cts = new CancellationTokenSource(ResponseTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
                return ParseRelease(doc.RootElement, CurrentVersion, AssetName);
            }
            catch
            {
                return null; // offline, rate limited or GitHub changed: try again next start
            }
        }

        /// <summary>
        /// Reads a GitHub "latest release" response: the release and its <paramref name="assetName"/> download when the
        /// tag is newer than <paramref name="current"/>, otherwise null. Without a SHA-256 for the download the
        /// release is still returned, but <see cref="UpdateInfo.CanInstall"/> is false.
        /// </summary>
        internal static UpdateInfo? ParseRelease(JsonElement release, Version current, string assetName)
        {
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
            version = Normalize(version);
            if (version <= current) return null;

            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(asset.GetProperty("name").GetString(), assetName, StringComparison.OrdinalIgnoreCase)) continue;
                // an asset whose upload has not finished has no checksum yet: wait for it instead of announcing it
                if (asset.TryGetProperty("state", out var state) && state.GetString() != "uploaded") return null;
                string digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
                return new UpdateInfo
                {
                    Version = version,
                    Tag = tag,
                    PageUrl = release.TryGetProperty("html_url", out var page) ? page.GetString() ?? ReleasesPage : ReleasesPage,
                    DownloadUrl = asset.GetProperty("browser_download_url").GetString() ?? "",
                    Size = asset.GetProperty("size").GetInt64(),
                    Sha256 = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest["sha256:".Length..].ToLowerInvariant() : "",
                };
            }
            return null;
        }

        /// <summary>
        /// Downloads the update to "&lt;exe&gt;.new" and checks its size and SHA-256. Reports progress from 0 to 1.
        /// Throws <see cref="UnauthorizedAccessException"/> when the exe's folder is not writable and
        /// <see cref="TimeoutException"/> when GitHub stops answering.
        /// </summary>
        public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double> progress, CancellationToken cancel)
        {
            if (!update.CanInstall) throw new InvalidOperationException("GitHub lists no checksum for this download, so it cannot be checked.");
            string exe = ExePath ?? throw new InvalidOperationException("This build cannot update itself.");
            string target = exe + ".new";
            try
            {
                using var response = await WithTimeout(t => Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, t), cancel).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var source = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
                await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    int read;
                    while ((read = await WithTimeout(t => source.ReadAsync(buffer, t).AsTask(), cancel).ConfigureAwait(false)) > 0)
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

        /// <summary>Runs one network step, giving up with a <see cref="TimeoutException"/> when GitHub sends nothing for 30 seconds.</summary>
        static async Task<T> WithTimeout<T>(Func<CancellationToken, Task<T>> step, CancellationToken cancel)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(ResponseTimeout);
            try
            {
                return await step(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new TimeoutException("GitHub stopped answering.");
            }
        }

        /// <summary>
        /// Puts the downloaded exe in place of the running one, starts it and waits until its window is up. If it
        /// exits or does not confirm in time, the swap is undone and this throws; the running version stays.
        /// </summary>
        public static async Task SwapAndStartAsync(string downloaded)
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

            bool started;
            try
            {
                var start = new ProcessStartInfo(exe, ["--updated", Environment.ProcessId.ToString()]) { UseShellExecute = false };
                started = await StartAndWaitUntilReady(start, ReadyEventName(Environment.ProcessId), StartTimeout).ConfigureAwait(false);
            }
            catch
            {
                started = false;
            }
            if (started) return;

            File.Move(exe, downloaded, overwrite: true); // a running image can still be renamed
            File.Move(old, exe);
            TryDelete(downloaded);
            throw new InvalidOperationException("The new version did not start, so the update was undone.");
        }

        /// <summary>
        /// Starts a process and waits for it to set the named event. False, with the process ended, when it exits
        /// first or the timeout passes.
        /// </summary>
        internal static async Task<bool> StartAndWaitUntilReady(ProcessStartInfo start, string readyEventName, TimeSpan timeout)
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyEventName);
            var signalled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var wait = ThreadPool.RegisterWaitForSingleObject(ready, (_, timedOut) => signalled.TrySetResult(!timedOut), null, timeout, executeOnlyOnce: true);
            try
            {
                using var child = Process.Start(start) ?? throw new InvalidOperationException("The new version did not start.");
                var first = await Task.WhenAny(signalled.Task, child.WaitForExitAsync()).ConfigureAwait(false);
                if (first == signalled.Task && signalled.Task.Result) return true;
                try
                {
                    if (!child.HasExited) child.Kill();
                    child.WaitForExit(5_000);
                }
                catch
                {
                    // already gone
                }
                return false;
            }
            finally
            {
                wait.Unregister(null);
            }
        }

        static string ReadyEventName(int oldPid) => "TF2Crosshairs.UpdateStarted." + oldPid;

        /// <summary>
        /// Called once the window is up. Tells the copy that started this one (if any) that the update worked, then,
        /// once that copy has exited, deletes the .old and .new files an update leaves behind.
        /// </summary>
        public static void ConfirmStarted(int? oldPid)
        {
            if (ExePath is not { } exe) return;
            if (oldPid is int pid && EventWaitHandle.TryOpenExisting(ReadyEventName(pid), out var ready))
            {
                using (ready) ready.Set();
            }
            _ = Task.Run(() =>
            {
                if (oldPid is int id)
                {
                    try
                    {
                        using var previous = Process.GetProcessById(id);
                        previous.WaitForExit(30_000);
                    }
                    catch
                    {
                        // already gone
                    }
                }
                TryDelete(exe + ".old");
                TryDelete(exe + ".new");
            });
        }

        public static void OpenReleasesPage(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { /* no browser: nothing more to do */ }
        }

        /// <summary>Makes versions comparable: 1.4 and 1.4.0.0 both become 1.4.0, while 1.4.1.1 keeps its fourth part.</summary>
        static Version Normalize(Version v)
        {
            int minor = Math.Max(v.Minor, 0), patch = Math.Max(v.Build, 0);
            return v.Revision > 0 ? new(v.Major, minor, patch, v.Revision) : new(v.Major, minor, patch);
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch { /* still locked or read-only: try again next start */ }
        }
    }
}

using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TF2Crosshairs
{
    /// <summary>
    /// The bar under the title that offers a newer release. It owns the whole update flow, from the check at
    /// startup to handing over to the new copy: hidden, offering a release, or downloading it. A release whose
    /// download has no checksum is only announced, with a button to its page.
    /// </summary>
    sealed class UpdateBar : RaisedPanel
    {
        readonly Profile profile;
        readonly Action saveProfile;
        readonly TfLabel label = new() { Role = TfTextRole.Accent, TextStyle = FontStyle.Bold, AutoSize = true, Anchor = AnchorStyles.Left };
        readonly TfButton update, whatsNew, skip, later;
        UpdateInfo? offer;
        CancellationTokenSource? download;

        /// <param name="profile">Remembers a skipped release.</param>
        /// <param name="saveProfile">Saves everything the window holds, to remember a skip or to retry a failed save before the new copy starts.</param>
        public UpdateBar(Profile profile, Action saveProfile)
        {
            this.profile = profile;
            this.saveProfile = saveProfile;
            AutoSize = true;
            Dock = DockStyle.Top;
            Visible = false;
            Padding = new Padding(LogicalToDeviceUnits(10), LogicalToDeviceUnits(6), LogicalToDeviceUnits(6), LogicalToDeviceUnits(6));
            Margin = new Padding(0, 0, 0, LogicalToDeviceUnits(6));

            update = TfButton.Create("Update", Download, TfButtonKind.Primary);
            whatsNew = TfButton.Create("What's new", () => Updater.OpenReleasesPage(offer?.PageUrl ?? Updater.ReleasesPage));
            skip = TfButton.Create("Skip this version", Skip);
            later = TfButton.Create("Later", LaterOrCancel);
            Control[] cells = [label, update, whatsNew, skip, later];
            ColumnCount = cells.Length;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 1; i < cells.Length; i++) ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int i = 0; i < cells.Length; i++) Controls.Add(cells[i], i, 0);
        }

        /// <summary>Asks GitHub for a newer release and shows the bar if there is one the user has not skipped.</summary>
        public async Task CheckAsync() => Offer(await Updater.CheckAsync());

        /// <summary>Shows the bar for this release, unless there is none or the user skipped it.</summary>
        internal void Offer(UpdateInfo? found)
        {
            if (found == null || IsDisposed || string.Equals(found.Tag, profile.SkippedUpdate, StringComparison.OrdinalIgnoreCase)) return;
            offer = found;
            ShowOffer();
        }

        void ShowOffer()
        {
            bool canInstall = offer is { CanInstall: true };
            label.Text = "Version " + offer?.Version + " is available. You have " + Updater.CurrentVersion + "." +
                (canInstall ? "" : " Download it by hand: GitHub lists no checksum for it.");
            update.Visible = canInstall;
            whatsNew.Text = canInstall ? "What's new" : "Open release page";
            update.Enabled = whatsNew.Enabled = skip.Enabled = later.Enabled = true;
            later.Text = "Later";
            Visible = true;
        }

        void LaterOrCancel()
        {
            if (download != null) download.Cancel();
            else Visible = false;
        }

        void Skip()
        {
            profile.SkippedUpdate = offer?.Tag;
            Visible = false;
            saveProfile();
        }

        /// <summary>A button handler, so async void; every failure ends in the catch blocks.</summary>
        async void Download()
        {
            if (offer is not { CanInstall: true } release || download != null) return;
            var form = FindForm();
            download = new CancellationTokenSource();
            update.Enabled = whatsNew.Enabled = skip.Enabled = false;
            later.Text = "Cancel";
            string downloading = "Downloading version " + release.Version + "... ";
            label.Text = downloading;
            int shown = -1;
            var progress = new Progress<double>(f =>
            {
                int percent = (int)(f * 100);
                if (percent != shown) label.Text = downloading + (shown = percent) + "%";
            });
            try
            {
                string file = await Updater.DownloadAsync(release, progress, download.Token);
                label.Text = "Starting version " + release.Version + "...";
                later.Enabled = false;
                if (profile.SaveFailed) saveProfile(); // every change saved itself; only a failed save is left to do
                form?.Hide(); // the new copy's window takes over; this one comes back if it does not start
                await Updater.SwapAndStartAsync(file);
                form?.Close();
                return;
            }
            catch (OperationCanceledException) when (download.IsCancellationRequested)
            {
                // the user clicked Cancel, or the window is closing
            }
            catch (UnauthorizedAccessException)
            {
                form?.Show();
                Notify(form, "The app cannot replace itself in this folder:\n" + Path.GetDirectoryName(Environment.ProcessPath) +
                    "\n\nThe download page will open instead. Save the new exe over this one, or move the app to a folder you can write to, such as your Desktop.");
                Updater.OpenReleasesPage(release.PageUrl);
            }
            catch (Exception ex)
            {
                form?.Show();
                Notify(form, "The update did not finish:\n" + ex.Message + "\n\nYou still have version " + Updater.CurrentVersion +
                    ". You can try again, or download the new version from the releases page.");
            }
            finally
            {
                download.Dispose();
                download = null;
            }
            if (!IsDisposed) ShowOffer();
        }

        static void Notify(Form? owner, string text) =>
            MessageBox.Show(owner, text, owner?.Text ?? "TF2 Weapon Crosshairs", MessageBoxButtons.OK, MessageBoxIcon.Warning);

        protected override void Dispose(bool disposing)
        {
            if (disposing) download?.Cancel(); // the window is closing mid-download
            base.Dispose(disposing);
        }
    }
}

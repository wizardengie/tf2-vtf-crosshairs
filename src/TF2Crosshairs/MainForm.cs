using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TF2Crosshairs
{
    public sealed class MainForm : Form
    {
        static readonly string[] GroupOrder = ["Scout", "Soldier", "Pyro", "Demoman", "Heavy", "Engineer", "Medic", "Sniper", "Spy", "All classes", "Custom"];
        const int Cell = 64;

        readonly CrosshairLibrary library;
        readonly Loadout loadout;
        readonly Dictionary<string, Image> thumbs = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, TfButton> classTabs = [];
        readonly Profile profile;
        string? tfFolder;
        string currentClass = "";
        bool updatingUi;

        readonly WeaponCards cards = new() { Dock = DockStyle.Fill };
        readonly TfLabel classLabel = new() { IsHeading = true, Points = 14f, Role = TfTextRole.Accent, AutoSize = true, Anchor = AnchorStyles.Left };
        readonly TextBox filterBox = new() { Dock = DockStyle.Fill, PlaceholderText = "Search", Margin = new Padding(8, 5, 8, 0) };
        readonly Gallery gallery = new() { Dock = DockStyle.Fill };
        readonly PreviewPanel preview = new() { Dock = DockStyle.Fill };
        readonly TfSlider sizeSlider = new() { Dock = DockStyle.Fill, Minimum = 8, Maximum = 512, Value = 64 }; // same range as sizeBox
        readonly NumericUpDown sizeBox = new() { Minimum = 8, Maximum = 512, Value = 64, Width = 64 };
        readonly TfComboBox explosionBox = new() { Dock = DockStyle.Fill };
        readonly TfComboBox zoomBox = new() { Width = 60 };
        readonly TfLabel selectedLabel = new() { TextStyle = FontStyle.Bold, Points = 11f, AutoSize = false, Dock = DockStyle.Fill };
        readonly TextBox tfBox = new() { ReadOnly = true, Dock = DockStyle.Fill, Margin = new Padding(3, 5, 8, 0) };
        readonly TfLabel warnLabel = new() { AutoSize = true, Dock = DockStyle.Fill, Visible = false, Padding = new Padding(8, 6, 8, 6), Margin = new Padding(0, 0, 0, 6) };
        readonly TfLabel statusLabel = new() { Role = TfTextRole.Muted, AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(10, 0, 10, 0) };
        readonly TfButton redButton = new() { Text = "RED", Width = 58, Margin = new Padding(0), SelectedFill = Theme.Red.Accent };
        readonly TfButton bluButton = new() { Text = "BLU", Width = 58, Margin = new Padding(0), SelectedFill = Theme.Blu.Accent };
        readonly UpdateBar updateBar;

        /// <param name="updatedFrom">The process id of the copy that just updated to this one, if any.</param>
        public MainForm(int? updatedFrom = null)
        {
            Text = "TF2 Weapon Crosshairs";
            Icon = Assets.AppIcon();
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            var screen = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(S(1300), S(760));
            ClientSize = new Size(Math.Min(S(1300), screen.Width), Math.Min(S(760), screen.Height - S(40)));
            MinimumSize = new Size(S(1000), S(640));

            profile = Profile.LoadOrStartEmpty(Profile.DefaultPath);
            tfFolder = Tf2Locator.NormalizeTfFolder(profile.TfFolder) ?? Tf2Locator.FindTfFolder();
            library = CrosshairLibrary.LoadBundled(Profile.CustomCrosshairFolder);
            // without assignments that the user removed on purpose, start from what is installed in TF2
            var installed = profile.Emptied || profile.Assignments.Count > 0 ? null : InstalledAssignments();
            if (installed != null) AddInstalledCustomCrosshairs(installed);
            int copiedBefore = profile.CustomCrosshairs.Count(c => c.Copied);
            var unreadable = library.LoadImported(profile.CustomCrosshairs, tfFolder == null ? null : InstalledVtf);
            Tf2Fonts.Load(tfFolder);
            loadout = new Loadout(WeaponInfo.LoadBundled(), library.Contains, installed ?? profile.Assignments);
            // keep what came from the TF2 folder or was copied, unless the user's own setup may be readable again next time
            bool restored = installed != null && !profile.Unreadable;
            if (restored || (!profile.Unreadable && profile.CustomCrosshairs.Count(c => c.Copied) != copiedBefore)) SaveProfile();
            loadout.Changed += (s, e) =>
            {
                profile.Emptied = loadout.Count == 0;
                RefreshRows();
                UpdateStatusCount();
                SaveProfile();
            };
            currentClass = loadout.Weapons.Select(w => w.Group).OrderBy(GroupRank).First();
            updateBar = new UpdateBar(profile, SaveProfile);

            BuildLayout();
            PopulateGallery();
            PopulateWeapons();
            ApplyTheme(Theme.ForTeam(profile.Team));
            UpdateStatusCount();
            string warning =
                profile.Unreadable ? "Could not read your saved setup, so this is " + (loadout.Count > 0 ? "what is installed in TF2" : "an empty one") + ". The old file is kept."
                : unreadable.Count > 0 ? "Could not reload custom crosshair(s): " + string.Join(", ", unreadable) + "." +
                    (MissingCount > 0 ? " Weapons using them stay assigned; add the .vtf again to get them back." : "")
                : "";
            if (warning.Length > 0) SetStatus(warning);
            Shown += (s, e) =>
            {
                Theme.ApplyNative(this, Theme.Current); // the child controls have their handles by now
                cards.SelectFirst();
                cards.Focus();
                if (updatedFrom != null) SetStatus(("Updated to version " + Updater.CurrentVersion + ". " + warning).TrimEnd());
                Updater.ConfirmStarted(updatedFrom);
                _ = updateBar.CheckAsync();
            };
            FormClosing += (s, e) =>
            {
                // Every change saves itself, so only a failed save is left to do. Saving anyway could overwrite a file
                // that was unreadable at the start, or what another open copy saved.
                // After an update there is one more case: 1.4.1 saves its own, empty setup when it closes behind this window.
                if (profile.SaveFailed || (restored && updatedFrom != null)) SaveProfile();
            };
        }

        /// <summary>A size in 96 DPI pixels, scaled for this screen.</summary>
        int S(int pixels) => LogicalToDeviceUnits(pixels);

        void ApplyTheme(Palette palette)
        {
            Theme.Apply(this, palette);
            redButton.Selected = palette == Theme.Red;
            bluButton.Selected = palette == Theme.Blu;
            UpdateTfFolderUi();
            Invalidate(true);
        }

        void SetTeam(Palette palette)
        {
            profile.Team = palette.Team;
            ApplyTheme(palette);
            SaveProfile();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyNative(this, Theme.Current);
        }

        // ------------------------------------------------------------------ layout

        void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(S(12), S(10), S(12), S(10)) };
            AddColumns(root, SizeType.Percent);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(62)));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(BuildTopBar(), 0, 0);
            root.Controls.Add(updateBar, 0, 1);
            root.Controls.Add(warnLabel, 0, 2);
            root.Controls.Add(BuildClassTabs(), 0, 3);
            root.Controls.Add(BuildMainArea(), 0, 4);
            root.Controls.Add(BuildBottomBar(), 0, 5);
            Controls.Add(root);
        }


        /// <summary>Title, install folder, help and the RED/BLU switch.</summary>
        Control BuildTopBar()
        {
            var top = new TableLayoutPanel { AutoSize = true, ColumnCount = 6, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, S(6)) };
            AddColumns(top, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize);
            var title = new TfLabel { Text = "TF2 WEAPON CROSSHAIRS", IsHeading = true, Points = 21f, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, S(14), 0) };

            redButton.Click += (s, e) => SetTeam(Theme.Red);
            bluButton.Click += (s, e) => SetTeam(Theme.Blu);
            redButton.AutoSize = bluButton.AutoSize = false;
            redButton.Size = bluButton.Size = new Size(S(58), S(34));
            var team = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(S(8), 0, 0, 0) };
            team.Controls.Add(redButton);
            team.Controls.Add(bluButton);

            AddCells(top, 0, title, Caption("Install folder"), tfBox, TfButton.Create("Browse", BrowseTfFolder), TfButton.Create("How it works", ShowHelp), team);
            return top;
        }

        /// <summary>One tab per class, each counting the weapons that have a crosshair.</summary>
        Control BuildClassTabs()
        {
            var groups = loadout.Weapons.Select(w => w.Group).Distinct().OrderBy(GroupRank).ToList();
            var tabs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = groups.Count, RowCount = 1, Margin = new Padding(0, 0, 0, S(6)) };
            AddColumns(tabs, groups.Select(g => SizeType.Percent).ToArray());
            for (int i = 0; i < groups.Count; i++)
            {
                string group = groups[i];
                var tab = new TfButton { Text = group, Points = 12f, AutoSize = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, i < groups.Count - 1 ? S(4) : 0, 0) };
                tab.Click += (s, e) => ShowClass(group);
                classTabs[group] = tab;
                tabs.Controls.Add(tab, i, 0);
            }
            return tabs;
        }

        /// <summary>Weapon cards, preview and settings, crosshair gallery.</summary>
        Control BuildMainArea()
        {
            var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, S(8)) };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            gallery.ItemClicked += (s, e) => OnCrosshairClicked();
            main.Controls.Add(BuildWeaponPanel(), 0, 0);
            main.Controls.Add(BuildCentrePanel(), 1, 0);
            main.Controls.Add(BuildGalleryPanel(), 2, 0);
            return main;
        }

        /// <summary>The class heading, the search box and the cards.</summary>
        Control BuildWeaponPanel()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, S(10), 0) };
            AddColumns(panel, SizeType.Percent);
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var heading = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, S(6)) };
            AddColumns(heading, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
            filterBox.TextChanged += (s, e) => { if (!updatingUi) { PopulateWeapons(); cards.SelectFirst(); } };
            AddCells(heading, 0, classLabel, filterBox, TfButton.Create("Select all", () => cards.SelectAll()));

            cards.Margin = new Padding(0);
            cards.SelectionChanged += (s, e) => OnWeaponSelectionChanged();
            cards.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) { ClearSelected(); e.Handled = true; } };
            panel.Controls.Add(heading, 0, 0);
            panel.Controls.Add(cards, 0, 1);
            return panel;
        }

        /// <summary>The preview over the size / explosion / zoom settings and the crosshair buttons.</summary>
        Control BuildCentrePanel()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, S(10), 0) };
            AddColumns(panel, SizeType.Percent);
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            preview.Background = Assets.PreviewBackground();
            preview.Margin = new Padding(0, 0, 0, S(8));
            panel.Controls.Add(preview, 0, 0);

            var settings = new RaisedPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Top, Padding = new Padding(S(10), S(8), S(10), S(10)), Margin = new Padding(0) };
            AddColumns(settings, SizeType.Percent);

            selectedLabel.Height = S(44);
            selectedLabel.Margin = new Padding(0, 0, 0, S(4));
            settings.Controls.Add(selectedLabel, 0, 0);

            var sizeRow = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, S(6)) };
            AddColumns(sizeRow, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
            sizeSlider.Height = S(26);
            sizeSlider.Margin = new Padding(S(4), 2, S(8), 0);
            sizeSlider.UserChanged += (s, e) => sizeBox.Value = sizeSlider.Value;
            sizeBox.ValueChanged += (s, e) => { sizeSlider.Value = (int)sizeBox.Value; OnSizeChanged(); };
            AddCells(sizeRow, 0, Caption("Size (px)"), sizeSlider, sizeBox);
            settings.Controls.Add(sizeRow, 0, 1);

            var pickRow = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, S(8)) };
            AddColumns(pickRow, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize, SizeType.AutoSize);
            foreach (var o in ExplosionEffects.Options) explosionBox.Items.Add(o.Value);
            explosionBox.SelectedIndex = 0;
            explosionBox.Enabled = false;
            explosionBox.SelectedIndexChanged += (s, e) => OnExplosionChanged();
            zoomBox.Items.AddRange(["1x", "2x", "3x", "4x"]);
            zoomBox.SelectedIndex = preview.Zoom - 1; // show the zoom the preview really starts at
            zoomBox.SelectedIndexChanged += (s, e) => { preview.Zoom = zoomBox.SelectedIndex + 1; preview.Invalidate(); };
            AddCells(pickRow, 0, Caption("Explosion"), explosionBox, Caption("Zoom", left: S(8)), zoomBox);
            settings.Controls.Add(pickRow, 0, 2);

            var buttons = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2, Dock = DockStyle.Top, Margin = new Padding(0) };
            AddColumns(buttons, SizeType.Percent, SizeType.Percent);
            buttons.ColumnStyles[0].Width = buttons.ColumnStyles[1].Width = 50;
            AddCells(buttons, 0, Stretched(TfButton.Create("Use for all weapons", ApplyToAll)), Stretched(TfButton.Create(StockOutlinePreset.Label, ApplyStockOutlinePreset)));
            AddCells(buttons, 1, Stretched(TfButton.Create("Reset selected", ClearSelected)), Stretched(TfButton.Create("Add custom .vtf", AddCustomCrosshairs)));
            settings.Controls.Add(buttons, 0, 3);

            panel.Controls.Add(settings, 0, 1);
            return panel;
        }

        Control BuildGalleryPanel()
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            AddColumns(panel, SizeType.Percent);
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var heading = new TfLabel { Text = "CROSSHAIRS", IsHeading = true, Points = 14f, Role = TfTextRole.Accent, AutoSize = true, Margin = new Padding(0, S(4), 0, S(8)) };
            gallery.Margin = new Padding(0);
            panel.Controls.Add(heading, 0, 0);
            panel.Controls.Add(gallery, 0, 1);
            return panel;
        }

        /// <summary>Install, the other output buttons, the status text and, set apart, the reset.</summary>
        Control BuildBottomBar()
        {
            var bottom = new TableLayoutPanel { AutoSize = true, ColumnCount = 5, Dock = DockStyle.Top, Margin = new Padding(0) };
            AddColumns(bottom, SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize);
            var install = TfButton.Create("Install into TF2", Install, TfButtonKind.Primary, 15f);
            install.MinimumSize = new Size(0, S(46));
            var reset = TfButton.Create("Reset all weapons", ClearAll, TfButtonKind.Danger);
            reset.Anchor = AnchorStyles.Right;
            var zip = TfButton.Create("Save ZIP", SaveZip);
            var folder = TfButton.Create("Open custom folder", OpenCustomFolder);
            zip.Anchor = folder.Anchor = AnchorStyles.Left;
            AddCells(bottom, 0, install, zip, folder, statusLabel, reset);
            return bottom;
        }

        TfLabel Caption(string text, int left = 0) =>
            new() { Text = text, Role = TfTextRole.Muted, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(left, 0, S(6), 0) };

        static TfButton Stretched(TfButton b)
        {
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(0, 0, 4, 4);
            return b;
        }

        /// <summary>One column style per entry: Percent columns share the spare width, AutoSize ones fit their content.</summary>
        static void AddColumns(TableLayoutPanel table, params SizeType[] sizes)
        {
            foreach (var size in sizes)
                table.ColumnStyles.Add(size == SizeType.Percent ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(size));
        }

        static void AddCells(TableLayoutPanel table, int row, params Control[] cells)
        {
            for (int col = 0; col < cells.Length; col++) table.Controls.Add(cells[col], col, row);
        }

        // ------------------------------------------------------------------ data

        /// <summary>What this app last installed into TF2, or null when that is nothing or cannot be read.</summary>
        List<Assignment>? InstalledAssignments()
        {
            if (tfFolder == null) return null;
            string manifest = Packager.ManifestPath(Tf2Locator.CustomFolder(tfFolder));
            try { return File.Exists(manifest) && Packager.ParseManifest(File.ReadAllText(manifest)) is { Count: > 0 } list ? list : null; }
            catch { return null; }
        }

        /// <summary>Lists the installed crosshairs that are neither bundled nor in the profile as custom ones, so they get loaded and copied too.</summary>
        void AddInstalledCustomCrosshairs(List<Assignment> installed)
        {
            foreach (string name in installed.Select(a => a.Crosshair).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!library.Contains(name) && !profile.CustomCrosshairs.Exists(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    profile.CustomCrosshairs.Add(new(name, InstalledVtf(name), copied: true)); // a copy, if there is one, is the better source
            }
        }

        string InstalledVtf(string crosshair) => Packager.InstalledVtf(Tf2Locator.CustomFolder(tfFolder!), crosshair);

        // ------------------------------------------------------------------ list population

        void PopulateGallery()
        {
            var old = thumbs.Values.ToList();
            thumbs.Clear();

            // keep the catalog's pack order, custom crosshairs first
            var items = new List<GalleryItem>();
            foreach (var c in library.Items.GroupBy(c => c.Pack).OrderBy(g => g.Key == "Custom" ? -1 : 0).SelectMany(g => g))
            {
                var thumb = MakeThumb(c.Image, Cell);
                thumbs[c.Name] = thumb;
                items.Add(new GalleryItem { Name = c.Name, Group = c.Pack, Image = thumb, ToolTip = c.Name + " (" + c.Image.Width + "x" + c.Image.Height + ")", Tag = c });
            }
            gallery.SetItems(items);
            RefreshRows(); // the weapon cards show the old thumbnails until they are refilled
            foreach (var image in old) image.Dispose();
        }

        static Bitmap MakeThumb(Bitmap src, int cell)
        {
            var bmp = new Bitmap(cell, cell, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.FromArgb(96, 104, 112));
            int w = src.Width, h = src.Height;
            if (w > cell || h > cell)
            {
                double f = Math.Min((double)cell / w, (double)cell / h);
                w = Math.Max(1, (int)Math.Round(w * f));
                h = Math.Max(1, (int)Math.Round(h * f));
            }
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(src, new Rectangle((cell - w) / 2, (cell - h) / 2, w, h));
            return bmp;
        }

        void ShowClass(string group)
        {
            currentClass = group;
            WithoutEvents(filterBox.Clear);
            PopulateWeapons();
            cards.SelectFirst();
            cards.Focus();
        }

        /// <summary>Lists the current class, or every class's matches while the search box has text in it.</summary>
        void PopulateWeapons()
        {
            string filter = filterBox.Text.Trim();
            bool Matches(WeaponInfo w) => filter.Length == 0 ?
                w.Group == currentClass :
                w.Names.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                w.Script.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                w.Group.Contains(filter, StringComparison.OrdinalIgnoreCase);

            var rows = loadout.Weapons.Where(Matches).Select(MakeCard).ToList();
            rows.ForEach(FillCard);
            cards.SetItems(rows);
            classLabel.Text = filter.Length > 0 ? "SEARCH" : currentClass == "All classes" ? "ALL" : currentClass.ToUpperInvariant();
            foreach (var (group, tab) in classTabs) tab.Selected = filter.Length == 0 && group == currentClass;
            UpdateClassCounts();
        }

        void UpdateClassCounts()
        {
            foreach (var (group, tab) in classTabs)
            {
                var list = loadout.Weapons.Where(w => w.Group == group).ToList();
                tab.SubText = list.Count(w => loadout.For(w) != null) + " of " + list.Count + " set";
            }
        }

        static int GroupRank(string g)
        {
            int i = Array.IndexOf(GroupOrder, g);
            return i < 0 ? 50 : i;
        }

        /// <summary>The first name heads the card and the other names go under it.</summary>
        static WeaponCard MakeCard(WeaponInfo w)
        {
            var others = w.OtherNames.ToList();
            return new WeaponCard
            {
                Title = w.Title,
                Also = others.Count > 0 ? "Also " + string.Join(", ", others) : w.Note ?? "Only this weapon",
                ToolTip = w.Names + "\n(" + w.Script + ".txt)",
                Tag = w,
            };
        }

        void FillCard(WeaponCard card)
        {
            if (card.Tag is not WeaponInfo w) return;
            var a = loadout.For(w);
            card.Thumb = a != null ? thumbs.GetValueOrDefault(a.Crosshair) : null;
            string explosion = a is { Explosion.Length: > 0 } ? ", " + ExplosionEffects.Label(a.Explosion).Replace(" (no smoke)", "") : "";
            card.Info = a == null ? "Stock crosshair"
                : loadout.IsMissing(a) ? a.Crosshair + ": file missing"
                : a.Crosshair + ", " + a.Size + " px" + explosion;
        }

        void RefreshRows()
        {
            foreach (var card in cards.Items) FillCard(card);
            cards.Invalidate();
            UpdateClassCounts();
        }

        // ------------------------------------------------------------------ selection handling

        List<WeaponInfo> SelectedWeapons() => cards.SelectedItems.Select(c => c.Tag).OfType<WeaponInfo>().ToList();

        CrosshairInfo? SelectedCrosshair() => gallery.SelectedItem?.Tag as CrosshairInfo;

        string SelectedExplosionKey => explosionBox.SelectedIndex >= 0 && explosionBox.SelectedIndex < ExplosionEffects.Options.Length
            ? ExplosionEffects.Options[explosionBox.SelectedIndex].Key : "";

        void SetExplosionKey(string key) =>
            explosionBox.SelectedIndex = Math.Max(0, Array.FindIndex(ExplosionEffects.Options, o => o.Key == key));

        void SetSize(int px) => sizeBox.Value = Math.Clamp(px, sizeBox.Minimum, sizeBox.Maximum);

        /// <summary>The size a crosshair starts at: its texture's width, within what the size box allows.</summary>
        int TextureSize(CrosshairInfo c) => (int)Math.Clamp(c.Image.Width, sizeBox.Minimum, sizeBox.Maximum);

        /// <summary>The first selected weapon's assignment if it uses this crosshair, otherwise null.</summary>
        Assignment? ShownAssignment(CrosshairInfo c) =>
            SelectedWeapons().Select(loadout.For).FirstOrDefault() is { } a && a.Crosshair.Equals(c.Name, StringComparison.OrdinalIgnoreCase) ? a : null;

        /// <summary>Shows the size the first selected weapon has with this crosshair, or else the size it would start at.</summary>
        void ShowSizeFor(CrosshairInfo c, int startSize) => WithoutEvents(() => SetSize(ShownAssignment(c)?.Size ?? startSize));

        /// <summary>Runs a UI update without the change handlers reacting to it.</summary>
        void WithoutEvents(Action update)
        {
            updatingUi = true;
            try { update(); }
            finally { updatingUi = false; }
        }

        void OnWeaponSelectionChanged()
        {
            var sel = SelectedWeapons();
            explosionBox.Enabled = sel.Any(w => w.Explosive);
            if (sel.Count > 0)
            {
                var a = loadout.For(sel[0]);
                gallery.Select(a?.Crosshair);
                WithoutEvents(() =>
                {
                    if (a != null) SetSize(a.Size);
                    SetExplosionKey(a?.Explosion ?? "");
                });
            }
            UpdatePreview();
        }

        /// <summary>
        /// Gives the clicked crosshair to the selected weapons. It starts at its texture's size, or at the size shown
        /// when the preview already had it: the user may have set that size just before clicking.
        /// </summary>
        void OnCrosshairClicked()
        {
            if (SelectedCrosshair() is { } c)
            {
                var sel = SelectedWeapons();
                int startSize = ReferenceEquals(preview.Crosshair, c.Image) ? (int)sizeBox.Value : TextureSize(c);
                if (sel.Count > 0) loadout.Pick(sel, c.Name, startSize, SelectedExplosionKey);
                ShowSizeFor(c, startSize);
            }
            UpdatePreview();
        }

        void OnSizeChanged()
        {
            if (updatingUi) return;
            var targets = SelectedWeapons();
            // a crosshair that was just added is only previewed: its size must not land on another one that a weapon still has
            if (SelectedCrosshair() is { } c && ShownAssignment(c) == null)
                targets = targets.FindAll(w => loadout.For(w) is { } a && a.Crosshair.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
            loadout.SetSize(targets, (int)sizeBox.Value);
            UpdatePreview();
        }

        void OnExplosionChanged()
        {
            if (updatingUi) return;
            loadout.SetExplosion(SelectedWeapons(), SelectedExplosionKey);
        }

        void UpdatePreview()
        {
            var c = SelectedCrosshair();
            preview.Crosshair = c?.Image;
            preview.CrosshairSize = (int)sizeBox.Value;
            preview.Invalidate();

            var sel = SelectedWeapons();
            string who = sel.Count == 1 ? sel[0].Title : sel.Count + " weapons";
            var missing = c == null && sel.Count > 0 && loadout.For(sel[0]) is { } a && loadout.IsMissing(a) ? a : null;
            selectedLabel.Text =
                missing != null ? who + " → " + missing.Crosshair + " (file missing)\nAdd the .vtf again or click another crosshair." :
                sel.Count == 0 ? (c != null ? c.Name + "  (" + c.Image.Width + "x" + c.Image.Height + ")\nSelect weapons on the left, then click the crosshair." : "Select a weapon on the left.")
                : c == null ? who + ": stock crosshair\nClick a crosshair to assign it."
                : who + " → " + c.Name;
        }

        // ------------------------------------------------------------------ assignment actions

        void ApplyToAll()
        {
            var c = SelectedCrosshair();
            if (c == null)
            {
                Notify("Click a crosshair first, then use this button to give it to every weapon.", MessageBoxIcon.Information);
                return;
            }
            loadout.Assign(loadout.Weapons, c.Name, (int)sizeBox.Value, SelectedExplosionKey);
            SetStatus("Assigned " + c.Name + " to all " + loadout.Weapons.Count + " weapons.");
        }

        void ApplyStockOutlinePreset()
        {
            var (set, missing) = loadout.ApplyStockPreset();
            gallery.Select(null);
            OnWeaponSelectionChanged(); // show what the selected weapon has now
            SetStatus("Stock-look preset: " + set + " weapons now use an outlined copy of their stock crosshair." +
                      (missing > 0 ? " " + missing + " skipped because their texture is missing." : ""));
        }

        void ClearSelected()
        {
            var sel = SelectedWeapons();
            if (sel.Count == 0) return;
            loadout.Reset(sel);
            ClearPickers();
        }

        void ClearAll()
        {
            if (loadout.Count == 0) return;
            if (MessageBox.Show(this, "Reset every weapon to its stock crosshair?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            loadout.ResetAll();
            ClearPickers();
        }

        /// <summary>After weapons went back to stock: clear the crosshair and explosion pickers.</summary>
        void ClearPickers()
        {
            gallery.Select(null);
            WithoutEvents(() => SetExplosionKey(""));
            UpdatePreview();
        }

        void AddCustomCrosshairs()
        {
            using var dlg = new OpenFileDialog { Title = "Add crosshair textures", Filter = "Valve texture (*.vtf)|*.vtf", Multiselect = true };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var errors = new List<string>();
            string? last = null;
            foreach (var path in dlg.FileNames)
            {
                try
                {
                    string name = library.Import(path);
                    profile.CustomCrosshairs.RemoveAll(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    profile.CustomCrosshairs.Add(new(name, path, copied: true));
                    last = name;
                }
                catch (Exception ex) { errors.Add(Path.GetFileName(path) + ": " + ex.Message); }
            }
            if (last != null)
            {
                PopulateGallery();
                SaveProfile();
                UpdateStatusCount(); // weapons that waited for this file have their crosshair back
                gallery.Select(last);
                if (SelectedCrosshair() is { } added) ShowSizeFor(added, TextureSize(added));
                UpdatePreview();
            }
            if (errors.Count > 0)
                Notify("Some files could not be added:\n\n" + string.Join("\n", errors), MessageBoxIcon.Warning);
        }

        // ------------------------------------------------------------------ output

        SortedDictionary<string, byte[]>? BuildFiles()
        {
            var list = loadout.Ready;
            if (list.Count == 0)
            {
                Notify(loadout.Count == 0 ? "Assign a crosshair to at least one weapon first."
                    : "The crosshair files of all your assigned weapons are missing. Add the .vtf files again or pick other crosshairs first.", MessageBoxIcon.Information);
                return null;
            }
            try
            {
                return Packager.BuildFiles(list, name => library.Find(name)!.Vtf, Assets.Script);
            }
            catch (Exception ex)
            {
                Notify("Could not build the package:\n" + ex.Message, MessageBoxIcon.Error);
                return null;
            }
        }

        void Install()
        {
            if (tfFolder == null) Notify("Pick your Team Fortress 2\\tf\\custom folder first.", MessageBoxIcon.Information);
            if (!EnsureTfFolder()) return;
            var files = BuildFiles();
            if (files == null) return;
            string custom = Tf2Locator.CustomFolder(tfFolder);
            string target = Packager.InstallFolder(custom);
            if (Directory.Exists(target) && !Packager.OwnsInstallFolder(custom) &&
                MessageBox.Show(this,
                    target + "\n\nalready exists and was not written by this app (probably a cfg.tf package). " +
                    "Replace its weapon scripts and crosshair textures with your current setup?",
                    "Replace existing folder?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            try
            {
                Directory.CreateDirectory(custom);
                Packager.WriteToCustom(files, custom);
            }
            catch (Exception ex)
            {
                Notify("Could not write into the TF2 folder:\n" + ex.Message +
                    "\n\nTry running this app as administrator, or use \"Save ZIP\" and extract it into tf\\custom yourself.", MessageBoxIcon.Error);
                return;
            }
            SetStatus(LeftOut() + "Installed crosshairs for " + WeaponCount(loadout.Ready.Count) + " into " + target + ". Restart TF2 if it is running.");
            CheckCrosshairCvar();
        }

        void SaveZip()
        {
            var files = BuildFiles();
            if (files == null) return;
            using var dlg = new SaveFileDialog { Title = "Save crosshair package", Filter = "ZIP archive (*.zip)|*.zip", FileName = "crosshairs.zip" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Packager.WriteZip(files, dlg.FileName);
                SetStatus(LeftOut() + "Saved " + dlg.FileName + ". Extract it into Team Fortress 2\\tf\\custom so you get tf\\custom\\crosshairs.");
            }
            catch (Exception ex)
            {
                Notify("Could not save the ZIP:\n" + ex.Message, MessageBoxIcon.Error);
            }
        }

        void OpenCustomFolder()
        {
            if (!EnsureTfFolder()) return;
            string custom = Tf2Locator.CustomFolder(tfFolder);
            try
            {
                Directory.CreateDirectory(custom);
                Process.Start("explorer.exe", "\"" + custom + "\"");
            }
            catch (Exception ex)
            {
                Notify(ex.Message, MessageBoxIcon.Error);
            }
        }

        // ------------------------------------------------------------------ TF2 folder

        /// <summary>Asks for the TF2 folder when none is known yet; false when the user still has not picked one.</summary>
        [MemberNotNullWhen(true, nameof(tfFolder))]
        bool EnsureTfFolder()
        {
            if (tfFolder == null) BrowseTfFolder();
            return tfFolder != null;
        }

        void BrowseTfFolder()
        {
            using var dlg = new FolderBrowserDialog { Description = "Select your Team Fortress 2\\tf\\custom folder (the tf or Team Fortress 2 folder above it works too)", ShowNewFolderButton = false };
            if (tfFolder != null) dlg.SelectedPath = Tf2Locator.CustomFolder(tfFolder);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            var tf = Tf2Locator.NormalizeTfFolder(dlg.SelectedPath);
            if (tf == null)
            {
                Notify("This folder is not inside a TF2 install:\n" + dlg.SelectedPath +
                    "\n\nPick the tf\\custom folder of your TF2 install, for example:\n" +
                    "C:\\Program Files (x86)\\Steam\\steamapps\\common\\Team Fortress 2\\tf\\custom", MessageBoxIcon.Warning);
                return;
            }
            UseTfFolder(tf);
        }

        void UseTfFolder(string tf)
        {
            tfFolder = tf;
            profile.TfFolder = tf;
            if (Tf2Fonts.Load(tf)) ApplyTheme(Theme.Current);
            UpdateTfFolderUi();
            TakeOverInstalled();
            SaveProfile();
        }

        /// <summary>
        /// After the user picked a TF2 folder: rescues the custom crosshairs that are only left in the package installed
        /// there, before the next install clears it, and starts from its assignments if there are none yet.
        /// </summary>
        void TakeOverInstalled()
        {
            var installed = InstalledAssignments();
            if (installed != null) AddInstalledCustomCrosshairs(installed);
            library.LoadImported(profile.CustomCrosshairs.FindAll(c => !library.Contains(c.Name)), InstalledVtf);
            PopulateGallery();
            if (installed != null && loadout.Count == 0 && !profile.Emptied) loadout.Restore(installed);
            OnWeaponSelectionChanged();
            UpdateStatusCount();
        }

        void UpdateTfFolderUi()
        {
            tfBox.Text = tfFolder != null ? Tf2Locator.CustomFolder(tfFolder) : "(not found - click Browse and pick your Team Fortress 2\\tf\\custom folder)";
            tfBox.ForeColor = tfFolder != null ? Theme.Current.Fore : Theme.Current.Warn;
            CheckCrosshairCvar();
        }

        void CheckCrosshairCvar()
        {
            string? value = tfFolder != null ? Tf2Locator.ReadCrosshairFileCvar(tfFolder) : null;
            bool bad = !string.IsNullOrEmpty(value) && value != "\"\"";
            warnLabel.Visible = bad;
            warnLabel.ForeColor = Theme.Current.Warn;
            warnLabel.BackColor = Theme.Current.WarnBack;
            if (bad)
                warnLabel.Text = "Heads-up: your config.cfg has cl_crosshair_file \"" + value + "\". Set the crosshair to None in TF2's options " +
                                 "(or run cl_crosshair_file \"\" in the console) or weapon crosshairs will not show.";
        }

        // ------------------------------------------------------------------ misc

        void SaveProfile()
        {
            try
            {
                profile.Assignments.Clear();
                profile.Assignments.AddRange(loadout.Assignments);
                profile.Save(Profile.DefaultPath);
            }
            catch
            {
                // losing the autosave is not worth interrupting the user
            }
        }

        void UpdateStatusCount() =>
            SetStatus(loadout.Count == 0 ? "No weapons assigned yet." : WeaponCount(loadout.Count) + " assigned." +
                (MissingCount > 0 ? " " + MissingCount + " waiting for a missing crosshair file." : ""));

        int MissingCount => loadout.Count - loadout.Ready.Count;

        /// <summary>Starts the status line after packaging when assigned weapons could not be included, otherwise "". It goes first because a long path can cut the end off.</summary>
        string LeftOut() => MissingCount == 0 ? "" : "Left out " + WeaponCount(MissingCount) + " whose crosshair file is missing. ";

        static string WeaponCount(int n) => n + " weapon" + (n == 1 ? "" : "s");

        void SetStatus(string text) => statusLabel.Text = text;

        void Notify(string text, MessageBoxIcon icon) => MessageBox.Show(this, text, Text, MessageBoxButtons.OK, icon);

        void ShowHelp()
        {
            MessageBox.Show(this,
                "1. Pick a class tab, then select one or more weapons (Ctrl/Shift-click for several, or \"Select all\" for the whole class). The search box looks through every class.\n" +
                "2. Click a crosshair on the right. It is assigned immediately; the preview shows it over a game screenshot.\n" +
                "3. Size changes how big the crosshair is drawn in game. Explosive weapons can also swap the explosion effect for a smoke-free one.\n" +
                "4. Click \"Install into TF2\" to write tf\\custom\\crosshairs, or \"Save ZIP\" to share the package.\n" +
                "5. In TF2 set the crosshair to None (cl_crosshair_file \"\"), otherwise the game draws that one instead.\n" +
                "   The crosshair colour still comes from TF2's crosshair colour settings (cl_crosshair_red / green / blue).\n\n" +
                "Weapons you do not assign keep their stock crosshair. Your setup is saved automatically and restored next time.\n" +
                "Custom .vtf crosshairs can be added with the button under the preview. The app keeps its own copy; add the file again after changing it.\n\n" +
                "This mirrors the cfg.tf weapon-specific crosshair tool, with the weapons it was missing added.",
                "How it works", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}

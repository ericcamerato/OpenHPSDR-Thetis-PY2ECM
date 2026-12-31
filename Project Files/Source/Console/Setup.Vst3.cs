// Experimental VST3 host for the public PY2ECM build.
// Modified by PY2ECM on 2026-12-31: enable Clarity Vx/Pro Mono and Stereo
// in the experimental 2.10.4.3 Beta 1, with preflight and crash guard kept.
// Modified by PY2ECM on 2026-12-31: accept newly discovered Clarity classes
// and show a copyable diagnostic if an effect cannot be loaded.
using System.Collections.Generic;
using System.Linq;
using Midi2Cat.IO;
namespace Thetis
{
    using System;
    using System.Collections;
    using System.Collections.Concurrent;
    using System.Data;
    using System.Diagnostics;
    using System.Drawing;
    using System.ComponentModel;
    using System.Threading;
    using System.Windows.Forms;
    using System.Text;
    using System.IO;
    using System.IO.Ports;
    using RawInput_dll;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading.Tasks;
    using System.IO.Compression;
    using System.Timers;
    using System.Runtime.InteropServices;
    using System.Runtime.ExceptionServices;
    using System.Security.Cryptography;
    using CatAtonic;
    public partial class Setup : Form
    {
        private TabPage tpAudioVst3;
        private ListView lvVst3Plugins;
        private Label lblVst3ScanStatus;
        private Button btnVst3Scan;
        private Button btnVst3LoadRx1;
        private Button btnVst3LoadRx1Second;
        private Button btnVst3Rack;
        private bool vst3CatalogueLoaded;
        private Form vst3EditorForm;
        private int vst3EditorSlot = -1;
        private bool vst3EditorTx;
        private Form vst3RackForm;
        private ListBox vst3RackList;
        private Point vst3RackDragStart;
        private Label vst3RackStatus;
        private Form vst3TxRackForm;
        private ListBox vst3TxRackList;
        private Label vst3TxRackStatus;
        private Point vst3TxRackDragStart;
        private const int Vst3RackSlots = 10;
        private const int Vst3AutoSaveSeconds = 60;
        private readonly string[] vst3TxSlotNames = new string[Vst3RackSlots];
        private readonly bool[] vst3TxSlotLoaded = new bool[Vst3RackSlots];
        private readonly bool[] vst3TxSlotBypassed = new bool[Vst3RackSlots];
        private readonly int[] vst3TxSlotLatency = new int[Vst3RackSlots];
        private readonly string[] vst3TxSlotModules = new string[Vst3RackSlots];
        private readonly string[] vst3TxSlotClassIds = new string[Vst3RackSlots];
        private readonly string[] vst3SlotNames = new string[Vst3RackSlots];
        private readonly string[] vst3SlotModules = new string[Vst3RackSlots];
        private readonly string[] vst3SlotClassIds = new string[Vst3RackSlots];
        private readonly bool[] vst3SlotLoaded = new bool[Vst3RackSlots];
        private readonly bool[] vst3SlotBypassed = new bool[Vst3RackSlots];
        private readonly int[] vst3SlotLatency = new int[Vst3RackSlots];
        private Label lblVst3Runtime;
        private System.Windows.Forms.Timer vst3StatsTimer;
        private readonly List<string> vst3CustomFolders = new List<string>();
        private bool vst3ScanRunning;
        private bool vst3WarningShown;
        private bool vst3RackFileBusy;
        private static bool ClarityTestEnabled
        {
            // Clarity is experimental in 2.10.4.3 Beta 1; preflight remains mandatory.
            get { return true; }
        }

        private static bool IsClarityAllowed(string name, string classId)
        {
            return ClarityTestEnabled && !String.IsNullOrEmpty(name) &&
                name.IndexOf("Clarity", StringComparison.OrdinalIgnoreCase) >= 0 &&
                !String.IsNullOrWhiteSpace(classId);
        }

        private void ShowVst3LoadError(IWin32Window owner, string chain, string name,
            string module, string classId, string phase, string detail)
        {
            string report = "Thetis VST3 load report (no data sent automatically)" + Environment.NewLine +
                "Version: " + typeof(Setup).Assembly.GetName().Version + Environment.NewLine +
                "Chain: " + chain + Environment.NewLine +
                "Effect: " + name + Environment.NewLine +
                "Module: " + module + Environment.NewLine +
                "Class ID: " + classId + Environment.NewLine +
                "Phase: " + phase + Environment.NewLine +
                "Error: " + detail + Environment.NewLine +
                "Windows: " + Environment.OSVersion.VersionString;
            using (Form dialog = new Form())
            using (TextBox text = new TextBox())
            using (Button copy = new Button())
            using (Button close = new Button())
            {
                dialog.Text = "VST3 load error - report to PY2ECM";
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.Size = new Size(760, 360);
                dialog.MinimumSize = new Size(560, 280);
                text.Multiline = true;
                text.ReadOnly = true;
                text.ScrollBars = ScrollBars.Both;
                text.WordWrap = false;
                text.Text = report;
                text.Dock = DockStyle.Fill;
                Panel footer = new Panel { Dock = DockStyle.Bottom, Height = 46 };
                copy.Text = "Copy report";
                copy.Size = new Size(110, 30);
                copy.Location = new Point(10, 8);
                copy.Click += (sender, args) =>
                {
                    try { Clipboard.SetText(report); }
                    catch (Exception error)
                    {
                        MessageBox.Show(dialog, "Could not access the clipboard: " + error.Message +
                            "\nYou can still select and copy the report text.",
                            "Copy report", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };
                close.Text = "Close";
                close.Size = new Size(80, 30);
                close.Location = new Point(130, 8);
                close.Click += (sender, args) => dialog.Close();
                footer.Controls.Add(copy);
                footer.Controls.Add(close);
                dialog.Controls.Add(text);
                dialog.Controls.Add(footer);
                dialog.AcceptButton = close;
                dialog.ShowDialog(owner);
            }
        }

        private string ClarityCrashMarkerPath
        {
            get { return Path.Combine(console.AppDataPath, "VST3-Clarity-Test-Active.flag"); }
        }

        private void MarkClarityTestActive()
        {
            if (ClarityTestEnabled) File.WriteAllText(ClarityCrashMarkerPath,
                "An interrupted Clarity test must not be restored automatically.", Encoding.UTF8);
        }
        private bool vst3AutoPowerSeen;
        private bool vst3AutoRestoreHealthy = true;
        private DSPMode vst3AutoMode = DSPMode.FIRST;
        private DateTime vst3NextAutoSaveUtc = DateTime.MinValue;

        private sealed class Vst3SavedSlot
        {
            public string Module;
            public string ClassId;
            public string Name;
            public bool Enabled;
            public byte[] State;
        }

        private sealed class Vst3SavedRack
        {
            public int Version = 3;
            public int RxFirst;
            public int TxFirst;
            public int[] RxOrder;
            public int[] TxOrder;
            public Vst3SavedSlot[] Rx = new Vst3SavedSlot[Vst3RackSlots];
            public Vst3SavedSlot[] Tx = new Vst3SavedSlot[Vst3RackSlots];
        }

        private sealed class Vst3CatalogEntry
        {
            public string Name;
            public string Vendor;
            public string Version;
            public string Type;
            public string Module;
            public string ClassId;
        }

        private sealed class Vst3CatalogCache
        {
            public int Version = 1;
            public DateTime ScannedUtc;
            public List<Vst3CatalogEntry> Effects = new List<Vst3CatalogEntry>();
        }

        private void InitializeVst3Catalogue()
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (string name in new[] { "REAPER (x64)", "REAPER" })
            {
                string reaperVst3 = Path.Combine(programFiles, name, "Plugins", "VSTPlugins");
                if (Directory.Exists(reaperVst3) && !vst3CustomFolders.Contains(reaperVst3))
                    vst3CustomFolders.Add(reaperVst3);
            }
            tpAudioVst3 = new TabPage
            {
                Name = "tpAudioVst3",
                Text = "VST3 (experimental)",
                BackColor = SystemColors.Control
            };
            tcAudio.TabPages.Add(tpAudioVst3);
            tcAudio.SelectedIndexChanged += (sender, args) =>
            {
                if (tcAudio.SelectedTab == tpAudioVst3) EnsureVst3CatalogueLoaded();
            };

            tpAudioVst3.Controls.Add(new Label
            {
                Text = "VST3 effects (.vst3): up to ten RX and ten TX stages. VST2/JSFX are not supported.",
                Location = new Point(12, 10),
                Size = new Size(675, 22)
            });
            btnVst3Scan = new Button
            {
                Text = "Scan VST3",
                Location = new Point(12, 36),
                Size = new Size(110, 27),
                BackColor = Color.FromArgb(55, 55, 55),
                ForeColor = Color.White,
                UseVisualStyleBackColor = false
            };
            btnVst3Scan.Click += async (sender, args) => await ScanVst3CatalogueAsync();
            tpAudioVst3.Controls.Add(btnVst3Scan);

            Button browse = new Button
            {
                Text = "Add folder...",
                Location = new Point(130, 36),
                Size = new Size(110, 27),
                BackColor = Color.FromArgb(55, 55, 55),
                ForeColor = Color.White,
                UseVisualStyleBackColor = false
            };
            browse.Click += (sender, args) =>
            {
                using (FolderBrowserDialog dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "Select an additional VST3 folder";
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        if (!vst3CustomFolders.Any(path =>
                            String.Equals(path, dialog.SelectedPath, StringComparison.OrdinalIgnoreCase)))
                            vst3CustomFolders.Add(dialog.SelectedPath);
                        lblVst3ScanStatus.Text = "Additional VST3 folders: " + vst3CustomFolders.Count +
                            ". Press Scan VST3 to refresh.";
                    }
                }
            };
            tpAudioVst3.Controls.Add(browse);

            lblVst3ScanStatus = new Label
            {
                Text = "Press Scan VST3 to discover installed effects.",
                Location = new Point(12, 70),
                Size = new Size(685, 22)
            };
            tpAudioVst3.Controls.Add(lblVst3ScanStatus);

            lvVst3Plugins = new ListView
            {
                Location = new Point(12, 98),
                Size = new Size(690, 250),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                ShowItemToolTips = true
            };
            lvVst3Plugins.Columns.Add("Effect", 162);
            lvVst3Plugins.Columns.Add("Vendor", 105);
            lvVst3Plugins.Columns.Add("Version", 65);
            lvVst3Plugins.Columns.Add("Type", 113);
            lvVst3Plugins.Columns.Add("Status", 80);
            lvVst3Plugins.Columns.Add("Module", 330);
            tpAudioVst3.Controls.Add(lvVst3Plugins);

            btnVst3LoadRx1 = CreateVst3ActionButton("Add to RX rack", 12, 355, 145);
            btnVst3LoadRx1.Click += async (sender, args) => await LoadSelectedVst3Rx1Async(FirstEmptyVst3Slot(false));
            tpAudioVst3.Controls.Add(btnVst3LoadRx1);
            btnVst3LoadRx1Second = CreateVst3ActionButton("Add to TX rack", 165, 355, 145);
            btnVst3LoadRx1Second.Click += async (sender, args) => await LoadSelectedVst3TxAsync(FirstEmptyVst3Slot(true));
            tpAudioVst3.Controls.Add(btnVst3LoadRx1Second);
            btnVst3Rack = CreateVst3ActionButton("Open RX1 rack", 318, 355, 145);
            btnVst3Rack.Click += (sender, args) => OpenVst3Rack();
            tpAudioVst3.Controls.Add(btnVst3Rack);

            Button txRack = CreateVst3ActionButton("Open TX rack", 472, 355, 145);
            txRack.Click += (sender, args) => OpenVst3TxRack();
            tpAudioVst3.Controls.Add(txRack);

            tpAudioVst3.Controls.Add(new Label
            {
                Text = "Experimental. Test TX only into a dummy load at low power.",
                Location = new Point(472, 386),
                Size = new Size(225, 30)
            });
            lblVst3Runtime = new Label
            {
                Text = "RX1 VST3: no effect loaded.",
                Location = new Point(12, 387),
                Size = new Size(450, 18)
            };
            tpAudioVst3.Controls.Add(lblVst3Runtime);
            vst3StatsTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            vst3StatsTimer.Tick += async (sender, args) =>
            {
                UpdateVst3Runtime();
                try { await MaintainVst3RackAsync(); }
                catch (Exception error)
                {
                    vst3AutoRestoreHealthy = false;
                    LogTool.AddLogEntry("VST3 rack maintenance failed: " + error.Message, "VST3");
                }
            };
            vst3StatsTimer.Start();
        }

        private void UpdateVst3Runtime()
        {
            try
            {
                if (console != null && !console.IsDisposed)
                    console.RefreshVst3MainButtons(IsVst3ChainActive(false), IsVst3ChainActive(true));
            }
            catch (Exception) { }
            if ((!Visible || tcAudio.SelectedTab != tpAudioVst3) &&
                (vst3RackForm == null || !vst3RackForm.Visible) &&
                (vst3TxRackForm == null || !vst3TxRackForm.Visible)) return;
            try
            {
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                {
                    int state = cmaster.GetRx1Vst3SlotState(slot);
                    if (state == -1 && vst3SlotLoaded[slot])
                    {
                        vst3SlotLoaded[slot] = false;
                        vst3SlotBypassed[slot] = false;
                        vst3SlotNames[slot] = String.Empty;
                        if (vst3EditorForm != null && !vst3EditorTx && vst3EditorSlot == slot) vst3EditorForm.Close();
                    }
                    else if (state >= 0 && vst3SlotLoaded[slot])
                        vst3SlotBypassed[slot] = state == 0;
                }
                long blocks, ticks, errors, frequency;
                cmaster.GetRx1Vst3Stats(out blocks, out ticks, out errors, out frequency);
                double averageMs = blocks > 0 && frequency > 0
                    ? (double)ticks * 1000.0 / ((double)frequency * blocks) : 0.0;
                lblVst3Runtime.Text = String.Format(
                    "RX1 rack: {0:N0} processed stages, avg {1:F3} ms/stage, errors {2:N0}.",
                    blocks, averageMs, errors);
                RefreshVst3Rack();
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                {
                    int state = cmaster.GetTxVst3SlotState(slot);
                    if (state == -1 && vst3TxSlotLoaded[slot])
                    {
                        vst3TxSlotLoaded[slot] = false;
                        vst3TxSlotBypassed[slot] = false;
                        vst3TxSlotNames[slot] = String.Empty;
                        if (vst3EditorForm != null && vst3EditorTx && vst3EditorSlot == slot) vst3EditorForm.Close();
                    }
                    else if (state >= 0 && vst3TxSlotLoaded[slot])
                        vst3TxSlotBypassed[slot] = state == 0;
                }
                RefreshVst3TxRack();
            }
            catch (Exception error)
            {
                lblVst3Runtime.Text = "RX1 VST3 metrics unavailable: " + error.Message;
            }
        }

        private static Button CreateVst3ActionButton(string text, int left, int top, int width)
        {
            return new Button
            {
                Text = text,
                Location = new Point(left, top),
                Size = new Size(width, 28),
                BackColor = Color.FromArgb(55, 55, 55),
                ForeColor = Color.White,
                UseVisualStyleBackColor = false
            };
        }

        private int SelectedVst3RackSlot()
        {
            if (vst3RackList == null || vst3RackList.SelectedIndex < 0) return -1;
            List<int> active = ActiveVst3Slots(false);
            return vst3RackList.SelectedIndex < active.Count ? active[vst3RackList.SelectedIndex] : -1;
        }

        private List<int> ActiveVst3Slots(bool tx)
        {
            bool[] loaded = tx ? vst3TxSlotLoaded : vst3SlotLoaded;
            List<int> result = new List<int>();
            for (int stage = 0; stage < Vst3RackSlots; stage++)
            {
                int slot = tx ? cmaster.GetTxVst3OrderAt(stage) : cmaster.GetRx1Vst3OrderAt(stage);
                if (slot >= 0 && loaded[slot]) result.Add(slot);
            }
            return result;
        }

        private void CompactVst3Order(bool tx)
        {
            bool[] loaded = tx ? vst3TxSlotLoaded : vst3SlotLoaded;
            int target = 0;
            for (int stage = 0; stage < Vst3RackSlots; stage++)
            {
                int slot = tx ? cmaster.GetTxVst3OrderAt(stage) : cmaster.GetRx1Vst3OrderAt(stage);
                if (slot < 0 || !loaded[slot]) continue;
                if (stage != target && (tx ? cmaster.MoveTxVst3Order(stage, target) :
                    cmaster.MoveRx1Vst3Order(stage, target)) < 0) return;
                target++;
            }
        }

        private int FirstEmptyVst3Slot(bool tx)
        {
            CompactVst3Order(tx);
            int count = ActiveVst3Slots(tx).Count;
            if (count < Vst3RackSlots)
                return tx ? cmaster.GetTxVst3OrderAt(count) : cmaster.GetRx1Vst3OrderAt(count);
            MessageBox.Show(this, "The " + (tx ? "TX" : "RX") + " rack is full. Remove a stage first.",
                "VST3 rack", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return -1;
        }

        private ListViewItem ChooseVst3Effect(IWin32Window owner, bool tx)
        {
            EnsureVst3CatalogueLoaded();
            List<ListViewItem> choices = lvVst3Plugins.Items.Cast<ListViewItem>()
                .Where(item => item.Tag is Tuple<string, string>)
                .OrderBy(item => item.Text, StringComparer.OrdinalIgnoreCase).ToList();
            if (choices.Count == 0)
            {
                MessageBox.Show(owner, "Scan VST3 in Setup → Audio → VST3 first.",
                    "VST3 catalogue", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            using (Form picker = new Form
            {
                Text = "Add VST3 effect to " + (tx ? "TX" : "RX1") + " rack",
                Size = new Size(790, 560), MinimumSize = new Size(790, 560),
                StartPosition = FormStartPosition.CenterParent
            })
            {
                Label target = new Label
                {
                    Text = "Destination: " + (tx ? "TX microphone chain" : "RX1 audio chain") +
                        "  •  The effect will be appended at the end.",
                    Location = new Point(15, 12), Size = new Size(740, 22)
                };
                Label searchLabel = new Label { Text = "Find effect:", Location = new Point(15, 42), Size = new Size(90, 20) };
                TextBox search = new TextBox { Location = new Point(105, 39), Size = new Size(445, 25) };
                Label vendorLabel = new Label { Text = "Vendor:", Location = new Point(565, 42), Size = new Size(60, 20) };
                ComboBox vendorFilter = new ComboBox
                {
                    Location = new Point(625, 39), Size = new Size(135, 25),
                    DropDownStyle = ComboBoxStyle.DropDownList
                };
                vendorFilter.Items.Add("All vendors");
                foreach (string vendor in choices.Select(item => item.SubItems.Count > 1 ? item.SubItems[1].Text : "")
                    .Where(value => !String.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
                    vendorFilter.Items.Add(vendor);
                vendorFilter.SelectedIndex = 0;
                ListView list = new ListView
                {
                    Location = new Point(15, 73), Size = new Size(745, 365),
                    View = View.Details, FullRowSelect = true, MultiSelect = false,
                    GridLines = true, HideSelection = false, ShowItemToolTips = true
                };
                list.Columns.Add("Effect", 250);
                list.Columns.Add("Vendor", 150);
                list.Columns.Add("Type", 210);
                list.Columns.Add("Version", 105);
                Label selection = new Label
                {
                    Text = "Select one effect to add.", Location = new Point(15, 448),
                    Size = new Size(745, 22)
                };
                Button add = CreateVst3ActionButton("Add to " + (tx ? "TX" : "RX1") + " rack", 15, 477, 165);
                add.Enabled = false;
                Button cancel = CreateVst3ActionButton("Cancel", 190, 477, 100);
                Action refresh = () =>
                {
                    list.BeginUpdate();
                    list.Items.Clear();
                    foreach (ListViewItem item in choices)
                    {
                        string vendor = item.SubItems.Count > 1 ? item.SubItems[1].Text : String.Empty;
                        string type = item.SubItems.Count > 3 ? item.SubItems[3].Text : String.Empty;
                        if (vendorFilter.SelectedIndex > 0 &&
                            !String.Equals(vendor, vendorFilter.Text, StringComparison.OrdinalIgnoreCase)) continue;
                        if ((item.Text + " " + vendor + " " + type).IndexOf(search.Text,
                            StringComparison.OrdinalIgnoreCase) < 0) continue;
                        ListViewItem row = new ListViewItem(new[] { item.Text, vendor, type,
                            item.SubItems.Count > 2 ? item.SubItems[2].Text : String.Empty });
                        row.Tag = item;
                        row.ToolTipText = item.SubItems.Count > 5 ? item.SubItems[5].Text : String.Empty;
                        list.Items.Add(row);
                    }
                    list.EndUpdate();
                    selection.Text = list.Items.Count + " matching effects. Select one to add.";
                    add.Enabled = false;
                };
                search.TextChanged += (sender, args) => refresh();
                vendorFilter.SelectedIndexChanged += (sender, args) => refresh();
                list.SelectedIndexChanged += (sender, args) =>
                {
                    add.Enabled = list.SelectedItems.Count == 1;
                    if (add.Enabled) selection.Text = "Selected: " + list.SelectedItems[0].Text +
                        "  •  " + list.SelectedItems[0].SubItems[1].Text;
                };
                refresh();
                add.Click += (sender, args) => { if (list.SelectedItems.Count == 1) picker.DialogResult = DialogResult.OK; };
                list.DoubleClick += (sender, args) => { if (list.SelectedItems.Count == 1) picker.DialogResult = DialogResult.OK; };
                cancel.Click += (sender, args) => picker.DialogResult = DialogResult.Cancel;
                picker.Controls.Add(target);
                picker.Controls.Add(searchLabel);
                picker.Controls.Add(search);
                picker.Controls.Add(vendorLabel);
                picker.Controls.Add(vendorFilter);
                picker.Controls.Add(list);
                picker.Controls.Add(selection);
                picker.Controls.Add(add);
                picker.Controls.Add(cancel);
                picker.AcceptButton = add;
                picker.CancelButton = cancel;
                picker.Shown += (sender, args) => search.Focus();
                return picker.ShowDialog(owner) == DialogResult.OK && list.SelectedItems.Count == 1
                    ? list.SelectedItems[0].Tag as ListViewItem : null;
            }
        }

        private void RefreshVst3Rack()
        {
            if (vst3RackList == null || vst3RackList.IsDisposed) return;
            if (vst3RackForm != null && !vst3RackForm.IsDisposed)
                vst3RackForm.Text = "RX1 VST3 Rack — " + console.RX1DSPMode + " (auto-saved)";
            List<int> active = ActiveVst3Slots(false);
            string[] rows = new string[active.Count];
            for (int stage = 0; stage < active.Count; stage++)
            {
                int slot = active[stage];
                rows[stage] = (stage + 1) + ".  " +
                    vst3SlotNames[slot] +
                    (vst3SlotBypassed[slot] ? "  - BYPASSED" : "  - ACTIVE");
            }
            if (vst3RackList.Items.Count != rows.Length ||
                Enumerable.Range(0, rows.Length).Any(i =>
                    !String.Equals((string)vst3RackList.Items[i], rows[i], StringComparison.Ordinal)))
            {
                int selected = vst3RackList.SelectedIndex;
                vst3RackList.Items.Clear();
                vst3RackList.Items.AddRange(rows);
                if (rows.Length > 0)
                    vst3RackList.SelectedIndex = selected >= 0 && selected < rows.Length ? selected : rows.Length - 1;
            }
            if (vst3RackStatus != null && !vst3RackStatus.IsDisposed)
            {
                int latency = 0;
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                    if (vst3SlotLoaded[slot] && !vst3SlotBypassed[slot]) latency += vst3SlotLatency[slot];
                vst3RackStatus.Text = "RX1 → numbered rows → audio. Reported latency: " +
                    latency + " samples (not yet compensated).";
            }
        }

        private void OpenVst3Rack()
        {
            if (vst3RackForm != null && !vst3RackForm.IsDisposed)
            {
                if (!vst3RackForm.Visible) vst3RackForm.Show(console);
                if (vst3RackForm.WindowState == FormWindowState.Minimized)
                    vst3RackForm.WindowState = FormWindowState.Normal;
                vst3RackForm.BringToFront();
                vst3RackForm.Activate();
                return;
            }
            Form rack = new Form
            {
                Text = "RX1 VST3 Serial Rack (experimental)",
                Size = new Size(680, 465),
                MinimumSize = new Size(680, 465),
                StartPosition = FormStartPosition.CenterParent
            };
            rack.Controls.Add(new Label
            {
                Text = "RX audio → effect chain → speakers. Add appends; drag an effect to change its order.",
                Location = new Point(15, 12), Size = new Size(630, 22)
            });
            vst3RackList = new ListBox
            {
                Location = new Point(15, 40), Size = new Size(630, 185),
                Font = new Font("Segoe UI", 10), IntegralHeight = false,
                AllowDrop = true, ScrollAlwaysVisible = true
            };
            vst3RackList.MouseDown += (sender, args) =>
            {
                vst3RackDragStart = args.Location;
                vst3RackList.SelectedIndex = vst3RackList.IndexFromPoint(args.Location);
            };
            vst3RackList.MouseMove += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || vst3RackList.SelectedIndex < 0) return;
                if (Math.Abs(args.X - vst3RackDragStart.X) < SystemInformation.DragSize.Width / 2 &&
                    Math.Abs(args.Y - vst3RackDragStart.Y) < SystemInformation.DragSize.Height / 2) return;
                vst3RackList.DoDragDrop(vst3RackList.SelectedIndex, DragDropEffects.Move);
            };
            vst3RackList.DragOver += (sender, args) =>
            {
                args.Effect = args.Data.GetDataPresent(typeof(int)) ? DragDropEffects.Move : DragDropEffects.None;
            };
            vst3RackList.DragDrop += (sender, args) =>
            {
                if (!args.Data.GetDataPresent(typeof(int))) return;
                int from = (int)args.Data.GetData(typeof(int));
                int to = vst3RackList.IndexFromPoint(vst3RackList.PointToClient(new Point(args.X, args.Y)));
                if (to < 0 || to == from || from < 0 ||
                    from >= vst3RackList.Items.Count || to >= vst3RackList.Items.Count) return;
                if (cmaster.MoveRx1Vst3Order(from, to) < 0) return;
                RefreshVst3Rack();
                vst3RackList.SelectedIndex = to;
            };
            rack.Controls.Add(vst3RackList);
            Button add = CreateVst3ActionButton("Add VST3...", 15, 240, 105);
            add.Click += async (sender, args) =>
            {
                ListViewItem choice = ChooseVst3Effect(vst3RackForm, false);
                if (choice != null) await LoadSelectedVst3Rx1Async(FirstEmptyVst3Slot(false), choice);
            };
            rack.Controls.Add(add);
            Button bypass = CreateVst3ActionButton("Bypass / Enable", 130, 240, 130);
            bypass.Click += (sender, args) =>
            {
                int slot = SelectedVst3RackSlot();
                if (slot < 0 || !vst3SlotLoaded[slot]) return;
                int enabled = vst3SlotBypassed[slot] ? 1 : 0;
                if (cmaster.SetRx1Vst3EnabledSlot(slot, enabled) == 0) return;
                vst3SlotBypassed[slot] = enabled == 0;
                RefreshVst3Rack();
            };
            rack.Controls.Add(bypass);
            Button edit = CreateVst3ActionButton("Open plugin UI", 270, 240, 130);
            edit.Click += (sender, args) =>
            {
                int slot = SelectedVst3RackSlot();
                if (slot >= 0) OpenVst3Editor(slot);
            };
            rack.Controls.Add(edit);
            Button remove = CreateVst3ActionButton("Remove", 410, 240, 95);
            remove.Click += (sender, args) =>
            {
                int slot = SelectedVst3RackSlot();
                if (slot < 0 || !vst3SlotLoaded[slot]) return;
                if (vst3EditorForm != null && vst3EditorSlot == slot) vst3EditorForm.Close();
                cmaster.SetRx1Vst3EffectSlot(slot, null, null);
                vst3SlotLoaded[slot] = false;
                vst3SlotBypassed[slot] = false;
                vst3SlotNames[slot] = String.Empty;
                vst3SlotModules[slot] = String.Empty;
                vst3SlotClassIds[slot] = String.Empty;
                vst3SlotLatency[slot] = 0;
                CompactVst3Order(false);
                RefreshVst3Rack();
            };
            rack.Controls.Add(remove);
            Button moveUp = CreateVst3ActionButton("Move ↑", 515, 240, 65);
            moveUp.Click += (sender, args) =>
            {
                int from = vst3RackList.SelectedIndex;
                if (from <= 0) return;
                if (cmaster.MoveRx1Vst3Order(from, from - 1) < 0) return;
                vst3RackList.SelectedIndex = from - 1;
                RefreshVst3Rack();
            };
            rack.Controls.Add(moveUp);
            Button moveDown = CreateVst3ActionButton("Move ↓", 585, 240, 65);
            moveDown.Click += (sender, args) =>
            {
                int from = vst3RackList.SelectedIndex;
                if (from < 0 || from >= vst3RackList.Items.Count - 1) return;
                if (cmaster.MoveRx1Vst3Order(from, from + 1) < 0) return;
                vst3RackList.SelectedIndex = from + 1;
                RefreshVst3Rack();
            };
            rack.Controls.Add(moveDown);
            vst3RackStatus = new Label { Location = new Point(15, 282), Size = new Size(630, 38) };
            rack.Controls.Add(vst3RackStatus);
            Button saveRack = CreateVst3ActionButton("Backup RX + TX", 15, 330, 145);
            saveRack.Click += (sender, args) => SaveVst3RackFile();
            rack.Controls.Add(saveRack);
            Button restoreRack = CreateVst3ActionButton("Restore backup", 170, 330, 145);
            restoreRack.Click += async (sender, args) => await RestoreVst3RackFileAsync();
            rack.Controls.Add(restoreRack);
            rack.Controls.Add(new Label
            {
                Text = "Only stereo effects. Saved rack is private to this preview; no crash isolation yet.",
                Location = new Point(15, 370), Size = new Size(630, 22)
            });
            rack.FormClosing += (sender, args) =>
            {
                if (args.CloseReason != CloseReason.UserClosing) return;
                args.Cancel = true;
                rack.Hide();
            };
            rack.FormClosed += (sender, args) =>
            {
                vst3RackForm = null;
                vst3RackList = null;
                vst3RackStatus = null;
            };
            vst3RackForm = rack;
            RefreshVst3Rack();
            rack.Show(console);
        }

        private int SelectedVst3TxSlot()
        {
            if (vst3TxRackList == null || vst3TxRackList.SelectedIndex < 0) return -1;
            List<int> active = ActiveVst3Slots(true);
            return vst3TxRackList.SelectedIndex < active.Count ? active[vst3TxRackList.SelectedIndex] : -1;
        }

        private void RefreshVst3TxRack()
        {
            if (vst3TxRackList == null || vst3TxRackList.IsDisposed) return;
            if (vst3TxRackForm != null && !vst3TxRackForm.IsDisposed)
                vst3TxRackForm.Text = "TX VST3 Rack — " + console.RX1DSPMode + " (auto-saved)";
            List<int> active = ActiveVst3Slots(true);
            string[] rows = new string[active.Count];
            for (int stage = 0; stage < active.Count; stage++)
            {
                int slot = active[stage];
                rows[stage] = (stage + 1) + ".  " +
                    vst3TxSlotNames[slot] +
                    (vst3TxSlotBypassed[slot] ? "  - BYPASSED" : "  - ACTIVE");
            }
            if (vst3TxRackList.Items.Count != rows.Length ||
                Enumerable.Range(0, rows.Length).Any(i =>
                    !String.Equals((string)vst3TxRackList.Items[i], rows[i], StringComparison.Ordinal)))
            {
                int selected = vst3TxRackList.SelectedIndex;
                vst3TxRackList.Items.Clear();
                vst3TxRackList.Items.AddRange(rows);
                if (rows.Length > 0)
                    vst3TxRackList.SelectedIndex = selected >= 0 && selected < rows.Length ? selected : rows.Length - 1;
            }
            if (vst3TxRackStatus != null && !vst3TxRackStatus.IsDisposed)
            {
                long blocks, ticks, errors, frequency;
                cmaster.GetTxVst3Stats(out blocks, out ticks, out errors, out frequency);
                double averageMs = blocks > 0 && frequency > 0
                    ? (double)ticks * 1000.0 / ((double)frequency * blocks) : 0.0;
                int latency = 0;
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                    if (vst3TxSlotLoaded[slot] && !vst3TxSlotBypassed[slot]) latency += vst3TxSlotLatency[slot];
                vst3TxRackStatus.Text = String.Format(
                    "Mic → numbered rows → TX DSP. {0:N0} stages, {1:F3} ms/stage, {2:N0} errors; latency {3} samples (not compensated).",
                    blocks, averageMs, errors, latency);
            }
        }

        private void OpenVst3TxRack()
        {
            if (vst3TxRackForm != null && !vst3TxRackForm.IsDisposed)
            {
                if (!vst3TxRackForm.Visible) vst3TxRackForm.Show(console);
                if (vst3TxRackForm.WindowState == FormWindowState.Minimized)
                    vst3TxRackForm.WindowState = FormWindowState.Normal;
                vst3TxRackForm.BringToFront();
                vst3TxRackForm.Activate();
                return;
            }
            Form rack = new Form
            {
                Text = "TX Microphone VST3 Serial Rack (experimental)",
                Size = new Size(680, 465),
                MinimumSize = new Size(680, 465),
                StartPosition = FormStartPosition.CenterParent
            };
            rack.Controls.Add(new Label
            {
                Text = "Mic → effect chain → TX DSP. Add appends; drag an effect to change its order.",
                Location = new Point(15, 12), Size = new Size(630, 22)
            });
            vst3TxRackList = new ListBox
            {
                Location = new Point(15, 40), Size = new Size(630, 185),
                Font = new Font("Segoe UI", 10), IntegralHeight = false,
                AllowDrop = true, ScrollAlwaysVisible = true
            };
            vst3TxRackList.MouseDown += (sender, args) =>
            {
                vst3TxRackDragStart = args.Location;
                vst3TxRackList.SelectedIndex = vst3TxRackList.IndexFromPoint(args.Location);
            };
            vst3TxRackList.MouseMove += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || vst3TxRackList.SelectedIndex < 0) return;
                if (Math.Abs(args.X - vst3TxRackDragStart.X) < SystemInformation.DragSize.Width / 2 &&
                    Math.Abs(args.Y - vst3TxRackDragStart.Y) < SystemInformation.DragSize.Height / 2) return;
                vst3TxRackList.DoDragDrop(vst3TxRackList.SelectedIndex, DragDropEffects.Move);
            };
            vst3TxRackList.DragOver += (sender, args) =>
                args.Effect = args.Data.GetDataPresent(typeof(int)) ? DragDropEffects.Move : DragDropEffects.None;
            vst3TxRackList.DragDrop += (sender, args) =>
            {
                if (!args.Data.GetDataPresent(typeof(int))) return;
                int from = (int)args.Data.GetData(typeof(int));
                int to = vst3TxRackList.IndexFromPoint(vst3TxRackList.PointToClient(new Point(args.X, args.Y)));
                if (to < 0 || to == from || from < 0 ||
                    from >= vst3TxRackList.Items.Count || to >= vst3TxRackList.Items.Count) return;
                if (cmaster.MoveTxVst3Order(from, to) < 0) return;
                RefreshVst3TxRack();
                vst3TxRackList.SelectedIndex = to;
            };
            rack.Controls.Add(vst3TxRackList);
            Button load = CreateVst3ActionButton("Add VST3...", 15, 240, 105);
            load.Click += async (sender, args) =>
            {
                ListViewItem choice = ChooseVst3Effect(vst3TxRackForm, true);
                if (choice != null) await LoadSelectedVst3TxAsync(FirstEmptyVst3Slot(true), choice);
            };
            rack.Controls.Add(load);
            Button bypass = CreateVst3ActionButton("Bypass / Enable", 130, 240, 130);
            bypass.Click += (sender, args) =>
            {
                int slot = SelectedVst3TxSlot();
                if (slot < 0 || !vst3TxSlotLoaded[slot]) return;
                int enabled = vst3TxSlotBypassed[slot] ? 1 : 0;
                if (cmaster.SetTxVst3EnabledSlot(slot, enabled) == 0) return;
                vst3TxSlotBypassed[slot] = enabled == 0;
                RefreshVst3TxRack();
            };
            rack.Controls.Add(bypass);
            Button edit = CreateVst3ActionButton("Open plugin UI", 270, 240, 130);
            edit.Click += (sender, args) => OpenVst3Editor(SelectedVst3TxSlot(), true);
            rack.Controls.Add(edit);
            Button remove = CreateVst3ActionButton("Remove", 410, 240, 95);
            remove.Click += (sender, args) =>
            {
                int slot = SelectedVst3TxSlot();
                if (slot < 0 || !vst3TxSlotLoaded[slot]) return;
                if (vst3EditorForm != null && vst3EditorTx && vst3EditorSlot == slot) vst3EditorForm.Close();
                cmaster.SetTxVst3EffectSlot(slot, null, null);
                vst3TxSlotLoaded[slot] = false;
                vst3TxSlotBypassed[slot] = false;
                vst3TxSlotNames[slot] = String.Empty;
                vst3TxSlotModules[slot] = String.Empty;
                vst3TxSlotClassIds[slot] = String.Empty;
                vst3TxSlotLatency[slot] = 0;
                CompactVst3Order(true);
                RefreshVst3TxRack();
            };
            rack.Controls.Add(remove);
            Button moveUp = CreateVst3ActionButton("Move ↑", 515, 240, 65);
            moveUp.Click += (sender, args) =>
            {
                int from = vst3TxRackList.SelectedIndex;
                if (from <= 0 || cmaster.MoveTxVst3Order(from, from - 1) < 0) return;
                RefreshVst3TxRack();
                vst3TxRackList.SelectedIndex = from - 1;
            };
            rack.Controls.Add(moveUp);
            Button moveDown = CreateVst3ActionButton("Move ↓", 585, 240, 65);
            moveDown.Click += (sender, args) =>
            {
                int from = vst3TxRackList.SelectedIndex;
                if (from < 0 || from >= vst3TxRackList.Items.Count - 1 ||
                    cmaster.MoveTxVst3Order(from, from + 1) < 0) return;
                RefreshVst3TxRack();
                vst3TxRackList.SelectedIndex = from + 1;
            };
            rack.Controls.Add(moveDown);
            vst3TxRackStatus = new Label { Location = new Point(15, 282), Size = new Size(630, 38) };
            rack.Controls.Add(vst3TxRackStatus);
            Button saveRack = CreateVst3ActionButton("Backup RX + TX", 15, 330, 145);
            saveRack.Click += (sender, args) => SaveVst3RackFile();
            rack.Controls.Add(saveRack);
            Button restoreRack = CreateVst3ActionButton("Restore backup", 170, 330, 145);
            restoreRack.Click += async (sender, args) => await RestoreVst3RackFileAsync();
            rack.Controls.Add(restoreRack);
            rack.Controls.Add(new Label
            {
                Text = "New TX effects load bypassed. Enable explicitly; test at low power into a dummy load.",
                Location = new Point(15, 370), Size = new Size(630, 22)
            });
            rack.FormClosing += (sender, args) =>
            {
                if (args.CloseReason != CloseReason.UserClosing) return;
                args.Cancel = true;
                rack.Hide();
            };
            rack.FormClosed += (sender, args) =>
            {
                vst3TxRackForm = null;
                vst3TxRackList = null;
                vst3TxRackStatus = null;
            };
            vst3TxRackForm = rack;
            RefreshVst3TxRack();
            rack.Show(console);
        }

        public void ShowVst3Settings(bool tx)
        {
            if (tx) OpenVst3TxRack();
            else OpenVst3Rack();
        }

        public bool ToggleVst3Chain(bool tx)
        {
            if (!console.PowerOn)
            {
                ShowVst3Settings(tx);
                return false;
            }
            bool[] loaded = tx ? vst3TxSlotLoaded : vst3SlotLoaded;
            bool anyLoaded = loaded.Any(value => value);
            if (!anyLoaded)
            {
                ShowVst3Settings(tx);
                return false;
            }
            bool anyActive = false;
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                if (loaded[slot] && (tx ? cmaster.GetTxVst3SlotState(slot) :
                    cmaster.GetRx1Vst3SlotState(slot)) == 1) anyActive = true;
            if (tx && !anyActive && (console.MOX || console.TUN))
            {
                MessageBox.Show(this, "Leave TX/Tune before enabling the VST TX chain. " +
                    "First check it at low power into a dummy load.", "VST TX safety",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
                for (int slot = 0; slot < Vst3RackSlots; slot++)
            {
                if (!loaded[slot]) continue;
                int result = tx ? cmaster.SetTxVst3EnabledSlot(slot, anyActive ? 0 : 1) :
                    cmaster.SetRx1Vst3EnabledSlot(slot, anyActive ? 0 : 1);
                if (result != 0)
                {
                    if (tx) vst3TxSlotBypassed[slot] = anyActive;
                    else vst3SlotBypassed[slot] = anyActive;
                }
            }
            RefreshVst3Rack();
            RefreshVst3TxRack();
            console.RefreshVst3MainButtons(IsVst3ChainActive(false), IsVst3ChainActive(true));
            return IsVst3ChainActive(tx);
        }

        public bool IsVst3ChainActive(bool tx)
        {
            bool[] loaded = tx ? vst3TxSlotLoaded : vst3SlotLoaded;
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                if (loaded[slot] && (tx ? cmaster.GetTxVst3SlotState(slot) :
                    cmaster.GetRx1Vst3SlotState(slot)) == 1) return true;
            return false;
        }

        private void OpenVst3Editor(int slot, bool tx = false)
        {
            if (slot < 0 || slot >= Vst3RackSlots || !(tx ? vst3TxSlotLoaded[slot] : vst3SlotLoaded[slot])) return;
            if (vst3EditorForm != null && !vst3EditorForm.IsDisposed)
            {
                if (vst3EditorSlot == slot && vst3EditorTx == tx) { vst3EditorForm.Activate(); return; }
                vst3EditorForm.Close();
            }
            Form editor = new Form
            {
                Text = (tx ? "TX VST3 - " + vst3TxSlotNames[slot] : "RX1 VST3 - " + vst3SlotNames[slot]),
                ClientSize = new Size(640, 480),
                StartPosition = FormStartPosition.CenterParent
            };
            Panel surface = new Panel { Dock = DockStyle.Fill };
            editor.Controls.Add(surface);
            IntPtr session = IntPtr.Zero;
            editor.Shown += (sender, args) =>
            {
                int width, height;
                session = tx ? cmaster.OpenTxVst3EditorSlot(slot, surface.Handle, out width, out height) :
                    cmaster.OpenRx1Vst3EditorSlot(slot, surface.Handle, out width, out height);
                if (session == IntPtr.Zero)
                {
                    // VST3 allows effects without a custom editor.
                    editor.BeginInvoke((Action)(() =>
                    {
                        editor.Close();
                        OpenVst3GenericEditor(slot, tx);
                    }));
                    return;
                }
                editor.ClientSize = new Size(width, height);
            };
            editor.FormClosed += (sender, args) =>
            {
                if (session != IntPtr.Zero) cmaster.CloseVst3Editor(session);
                if (vst3EditorForm == editor) { vst3EditorForm = null; vst3EditorSlot = -1; vst3EditorTx = false; }
            };
            vst3EditorForm = editor;
            vst3EditorSlot = slot;
            vst3EditorTx = tx;
            editor.Show(this);
        }

        private void OpenVst3GenericEditor(int slot, bool tx = false)
        {
            if (slot < 0 || slot >= Vst3RackSlots || !(tx ? vst3TxSlotLoaded[slot] : vst3SlotLoaded[slot])) return;
            if (vst3EditorForm != null && !vst3EditorForm.IsDisposed)
            {
                if (vst3EditorSlot == slot && vst3EditorTx == tx) { vst3EditorForm.Activate(); return; }
                vst3EditorForm.Close();
            }
            int count = tx ? cmaster.GetTxVst3ParameterCountSlot(slot) : cmaster.GetRx1Vst3ParameterCountSlot(slot);
            if (count < 1)
            {
                lblVst3ScanStatus.Text = "This effect has no adjustable parameters in the current host.";
                return;
            }
            Form editor = new Form
            {
                Text = (tx ? "TX" : "RX1") + " VST3 Parameters - " +
                    (tx ? vst3TxSlotNames[slot] : vst3SlotNames[slot]),
                Size = new Size(620, 550),
                MinimumSize = new Size(500, 350),
                StartPosition = FormStartPosition.CenterParent
            };
            FlowLayoutPanel panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true
            };
            editor.Controls.Add(panel);
            int shown = 0;
            for (int index = 0; index < Math.Min(count, 256); ++index)
            {
                StringBuilder title = new StringBuilder(128);
                uint id;
                int steps, flags;
                double normalized;
                int infoResult = tx ?
                    cmaster.GetTxVst3ParameterInfoSlot(slot, index, title, title.Capacity,
                        out id, out steps, out normalized, out flags) :
                    cmaster.GetRx1Vst3ParameterInfoSlot(slot, index, title, title.Capacity,
                        out id, out steps, out normalized, out flags);
                if (infoResult == 0) continue;
                if ((flags & 0x12) != 0) continue; // read-only or hidden
                Panel row = new Panel { Size = new Size(555, 65), Margin = new Padding(5) };
                Label caption = new Label
                {
                    Text = title.Length > 0 ? title.ToString() : "Parameter " + id,
                    Location = new Point(5, 2),
                    Size = new Size(260, 20)
                };
                Label valueLabel = new Label { Location = new Point(390, 2), Size = new Size(150, 20) };
                TrackBar slider = new TrackBar
                {
                    Location = new Point(5, 24),
                    Size = new Size(535, 38),
                    Minimum = 0,
                    Maximum = steps > 0 && steps <= 1000 ? steps : 1000,
                    TickStyle = TickStyle.None
                };
                slider.Value = Math.Max(0, Math.Min(slider.Maximum,
                    (int)Math.Round(normalized * slider.Maximum)));
                uint parameterId = id;
                Action<double> refreshValue = level =>
                {
                    StringBuilder textValue = new StringBuilder(128);
                    int result = tx ? cmaster.GetTxVst3ParameterTextSlot(slot, parameterId, level,
                        textValue, textValue.Capacity) :
                        cmaster.GetRx1Vst3ParameterTextSlot(slot, parameterId, level,
                        textValue, textValue.Capacity);
                    valueLabel.Text = result != 0 ? textValue.ToString() :
                        level.ToString("F3");
                };
                refreshValue(normalized);
                slider.Scroll += (sender, args) =>
                {
                    double level = (double)slider.Value / slider.Maximum;
                    int result = tx ? cmaster.SetTxVst3ParameterSlot(slot, parameterId, level) :
                        cmaster.SetRx1Vst3ParameterSlot(slot, parameterId, level);
                    if (result == 0)
                    {
                        valueLabel.Text = "Effect stopped";
                        slider.Enabled = false;
                    }
                    else refreshValue(level);
                };
                row.Controls.Add(caption);
                row.Controls.Add(valueLabel);
                row.Controls.Add(slider);
                panel.Controls.Add(row);
                shown++;
            }
            if (shown == 0)
                panel.Controls.Add(new Label { Text = "No editable parameters found.", AutoSize = true });
            if (count > 256)
                panel.Controls.Add(new Label { Text = "Only the first 256 parameters are shown.", AutoSize = true });
            editor.FormClosed += (sender, args) => { vst3EditorForm = null; vst3EditorSlot = -1; vst3EditorTx = false; };
            vst3EditorForm = editor;
            vst3EditorSlot = slot;
            vst3EditorTx = tx;
            editor.Show(this);
        }

        private async Task LoadSelectedVst3Rx1Async(int slot, ListViewItem choice = null)
        {
            if (slot < 0 || slot >= Vst3RackSlots) return;
            if (choice == null && lvVst3Plugins.SelectedItems.Count == 1)
                choice = lvVst3Plugins.SelectedItems[0];
            if (choice == null)
            {
                lblVst3ScanStatus.Text = "Select one discovered effect first.";
                return;
            }
            var selected = choice.Tag as Tuple<string, string>;
            if (selected == null)
            {
                lblVst3ScanStatus.Text = "Select a discovered audio effect, not a failed scan entry.";
                return;
            }
            string selectedName = choice.Text;
            if (IsClarityAllowed(selectedName, selected.Item2) &&
                MessageBox.Show(this, "Clarity can hang or crash some installations. This is an experimental feature. " +
                    "The plug-in may add significant latency. Continue?",
                    "Clarity test", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (vst3SlotLoaded[slot] && MessageBox.Show(vst3RackForm ?? (IWin32Window)this,
                "Replace the current RX effect in this row? Its unsaved settings will be lost.",
                "Replace VST3 stage", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (!vst3WarningShown)
            {
                if (MessageBox.Show(this,
                    "This experimental VST3 effect runs inside the Thetis audio process. " +
                    "A faulty third-party plug-in can close the preview. Continue?",
                    "Experimental VST3 RX1", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
                vst3WarningShown = true;
            }
            btnVst3LoadRx1.Enabled = false;
            btnVst3LoadRx1Second.Enabled = false;
            lblVst3ScanStatus.Text = "Checking " + selectedName + " in a separate process...";
            try
            {
                string probe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "thetis_vst3_bridge_test.exe");
                string failure = await Task.Run(() => PreflightVst3Effect(probe, selected.Item1, selected.Item2));
                if (IsDisposed || !IsHandleCreated) return;
                if (failure != null)
                {
                    lblVst3ScanStatus.Text = "RX1 load blocked: " + failure;
                    ShowVst3LoadError(vst3RackForm ?? (IWin32Window)this,
                        "RX1", selectedName, selected.Item1, selected.Item2, "isolated preflight", failure);
                    return;
                }
                lblVst3ScanStatus.Text = "Loading " + selectedName + " into RX1 slot " + (slot + 1) + "...";
                if (vst3EditorForm != null && vst3EditorSlot == slot) vst3EditorForm.Close();
                if (IsClarityAllowed(selectedName, selected.Item2)) MarkClarityTestActive();
                int latency = cmaster.SetRx1Vst3EffectSlot(slot, selected.Item1, selected.Item2);
                if (latency < 0)
                {
                    string message = latency == -1 ? "Start the radio before loading an RX1 effect." :
                        latency == -2 ? "VST3 bridge DLL is missing." :
                        latency == -4 ? "This effect is not supported by the stereo pilot or failed to initialize." :
                        "Could not load this VST3 effect (code " + latency + ").";
                    lblVst3ScanStatus.Text = message;
                    ShowVst3LoadError(vst3RackForm ?? (IWin32Window)this,
                        "RX1", selectedName, selected.Item1, selected.Item2, "native load", message);
                    return;
                }
                vst3SlotLoaded[slot] = true;
                vst3SlotNames[slot] = selectedName;
                vst3SlotModules[slot] = selected.Item1;
                vst3SlotClassIds[slot] = selected.Item2;
                vst3SlotBypassed[slot] = false;
                vst3SlotLatency[slot] = latency;
                RefreshVst3Rack();
                if (vst3RackList != null && vst3RackList.Items.Count > 0)
                    vst3RackList.SelectedIndex = vst3RackList.Items.Count - 1;
                lblVst3ScanStatus.Text = "RX1 slot " + (slot + 1) + ": " + selectedName +
                    " active; reported latency " + latency + " samples" +
                    (latency > 0 ? " (not yet compensated)." : ".");
            }
            catch (Exception error)
            {
                lblVst3ScanStatus.Text = "RX1 load failed: " + error.Message;
                ShowVst3LoadError(vst3RackForm ?? (IWin32Window)this,
                    "RX1", selectedName, selected.Item1, selected.Item2, "application load", error.ToString());
            }
            finally
            {
                if (!IsDisposed)
                {
                    btnVst3LoadRx1.Enabled = true;
                    btnVst3LoadRx1Second.Enabled = true;
                }
            }
        }

        private async Task LoadSelectedVst3TxAsync(int slot, ListViewItem choice = null)
        {
            if (slot < 0 || slot >= Vst3RackSlots) return;
            if (choice == null && lvVst3Plugins.SelectedItems.Count == 1)
                choice = lvVst3Plugins.SelectedItems[0];
            if (choice == null)
            {
                lblVst3ScanStatus.Text = "Select a VST3 effect in Setup, or use Add VST3 in the TX rack.";
                return;
            }
            var selected = choice.Tag as Tuple<string, string>;
            if (selected == null)
            {
                lblVst3ScanStatus.Text = "Select a discovered audio effect, not a failed scan entry.";
                return;
            }
            string selectedName = choice.Text;
            if (IsClarityAllowed(selectedName, selected.Item2) &&
                MessageBox.Show(this, "Clarity may hang or crash on some systems. Test TX only into a dummy load at low power. Continue?",
                    "Clarity TX test", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (vst3TxSlotLoaded[slot] && MessageBox.Show(vst3TxRackForm ?? (IWin32Window)this,
                "Replace the current TX effect in this row? Its unsaved settings will be lost.",
                "Replace VST3 stage", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (MessageBox.Show(vst3TxRackForm,
                "This experimental effect will run inside the TX microphone path. It loads BYPASSED. " +
                "Before enabling it, use a dummy load and low power. A faulty plug-in can close this preview. Continue?",
                "Experimental TX VST3", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            lblVst3ScanStatus.Text = "Checking " + selectedName + " in a separate process...";
            try
            {
                string probe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "thetis_vst3_bridge_test.exe");
                string failure = await Task.Run(() => PreflightVst3Effect(probe, selected.Item1, selected.Item2));
                if (IsDisposed || !IsHandleCreated) return;
                if (failure != null)
                {
                    lblVst3ScanStatus.Text = "TX load blocked: " + failure;
                    ShowVst3LoadError(vst3TxRackForm ?? (IWin32Window)this,
                        "TX", selectedName, selected.Item1, selected.Item2, "isolated preflight", failure);
                    return;
                }
                if (vst3EditorForm != null && vst3EditorTx && vst3EditorSlot == slot) vst3EditorForm.Close();
                if (IsClarityAllowed(selectedName, selected.Item2)) MarkClarityTestActive();
                int latency = cmaster.SetTxVst3EffectSlot(slot, selected.Item1, selected.Item2);
                if (latency < 0)
                {
                    lblVst3ScanStatus.Text = latency == -1 ? "Start the radio before loading a TX effect." :
                        latency == -2 ? "VST3 bridge DLL is missing." :
                        latency == -4 ? "This effect failed to initialize for the TX microphone stream." :
                        "TX effect load failed (code " + latency + ").";
                    ShowVst3LoadError(vst3TxRackForm ?? (IWin32Window)this,
                        "TX", selectedName, selected.Item1, selected.Item2, "native load", lblVst3ScanStatus.Text);
                    return;
                }
                vst3TxSlotLoaded[slot] = true;
                vst3TxSlotNames[slot] = selectedName;
                vst3TxSlotModules[slot] = selected.Item1;
                vst3TxSlotClassIds[slot] = selected.Item2;
                vst3TxSlotBypassed[slot] = true;
                vst3TxSlotLatency[slot] = latency;
                RefreshVst3TxRack();
                if (vst3TxRackList != null && vst3TxRackList.Items.Count > 0)
                    vst3TxRackList.SelectedIndex = vst3TxRackList.Items.Count - 1;
                lblVst3ScanStatus.Text = "TX slot " + (slot + 1) + ": " + selectedName +
                    " loaded BYPASSED; enable it explicitly in the TX rack.";
            }
            catch (Exception error)
            {
                lblVst3ScanStatus.Text = "TX load failed: " + error.Message;
                ShowVst3LoadError(vst3TxRackForm ?? (IWin32Window)this,
                    "TX", selectedName, selected.Item1, selected.Item2, "application load", error.ToString());
            }
        }

        private string Vst3RackFilePath
        {
            get { return Path.Combine(console.AppDataPath, "VST3-Rack.json"); }
        }

        private string Vst3ModeRackFilePath(DSPMode mode)
        {
            return Path.Combine(console.AppDataPath, "VST3-Rack-" + mode + ".json");
        }

        private Vst3SavedRack CaptureVst3Rack()
        {
            Vst3SavedRack rack = new Vst3SavedRack
            {
                RxOrder = Enumerable.Range(0, Vst3RackSlots).Select(cmaster.GetRx1Vst3OrderAt).ToArray(),
                TxOrder = Enumerable.Range(0, Vst3RackSlots).Select(cmaster.GetTxVst3OrderAt).ToArray()
            };
            for (int slot = 0; slot < Vst3RackSlots; slot++)
            {
                rack.Rx[slot] = CaptureVst3Slot(false, slot);
                rack.Tx[slot] = CaptureVst3Slot(true, slot);
            }
            return rack;
        }

        private static void WriteVst3Rack(string path, Vst3SavedRack rack)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, Newtonsoft.Json.JsonConvert.SerializeObject(rack,
                    Newtonsoft.Json.Formatting.Indented), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } }
        }

        private bool SaveVst3ModeSilently(DSPMode mode)
        {
            if (vst3RackFileBusy || mode == DSPMode.FIRST || console.MOX || console.TUN) return false;
            vst3RackFileBusy = true;
            try
            {
                WriteVst3Rack(Vst3ModeRackFilePath(mode), CaptureVst3Rack());
                vst3NextAutoSaveUtc = DateTime.UtcNow.AddSeconds(Vst3AutoSaveSeconds);
                return true;
            }
            catch (Exception error)
            {
                LogTool.AddLogEntry("VST3 auto-save failed: " + error.Message, "VST3");
                return false;
            }
            finally { vst3RackFileBusy = false; }
        }

        public void SaveVst3BeforeRadioStops()
        {
            if (!vst3AutoPowerSeen || vst3RackFileBusy) return;
            bool saved = !vst3AutoRestoreHealthy || SaveVst3ModeSilently(vst3AutoMode);
            if (saved && ClarityTestEnabled && File.Exists(ClarityCrashMarkerPath))
            {
                try { File.Delete(ClarityCrashMarkerPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            vst3AutoPowerSeen = false;
        }

        public void SaveVst3BeforeModeChanges(DSPMode newMode)
        {
            if (vst3AutoPowerSeen && vst3AutoRestoreHealthy && vst3AutoMode != newMode && console.PowerOn &&
                !console.MOX && !console.TUN)
                SaveVst3ModeSilently(vst3AutoMode);
        }

        private async Task MaintainVst3RackAsync()
        {
            if (IsDisposed || console == null || console.IsDisposed || vst3RackFileBusy) return;
            if (!console.PowerOn) { vst3AutoPowerSeen = false; return; }
            if (console.MOX || console.TUN) return;
            DSPMode current = console.RX1DSPMode;
            if (current == DSPMode.FIRST || current == DSPMode.LAST) return;
            if (!vst3AutoPowerSeen)
            {
                vst3AutoPowerSeen = true;
                vst3AutoMode = current;
                vst3AutoRestoreHealthy = true;
                await RestoreVst3RackFileAsync(true, current);
                vst3NextAutoSaveUtc = DateTime.UtcNow.AddSeconds(Vst3AutoSaveSeconds);
            }
            else if (vst3AutoMode != current)
            {
                DSPMode previous = vst3AutoMode;
                if (vst3AutoRestoreHealthy && !SaveVst3ModeSilently(previous)) return;
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                {
                    if (vst3SlotLoaded[slot]) cmaster.SetRx1Vst3EnabledSlot(slot, 0);
                    if (vst3TxSlotLoaded[slot]) cmaster.SetTxVst3EnabledSlot(slot, 0);
                }
                vst3AutoMode = current;
                vst3AutoRestoreHealthy = true;
                await RestoreVst3RackFileAsync(true, current);
                vst3NextAutoSaveUtc = DateTime.UtcNow.AddSeconds(Vst3AutoSaveSeconds);
            }
            else if (vst3AutoRestoreHealthy && DateTime.UtcNow >= vst3NextAutoSaveUtc)
                SaveVst3ModeSilently(current);
        }

        private Vst3SavedSlot CaptureVst3Slot(bool tx, int slot)
        {
            bool loaded = tx ? vst3TxSlotLoaded[slot] : vst3SlotLoaded[slot];
            if (!loaded) return null;
            int length = cmaster.SaveVst3SlotState(tx ? 1 : 0, slot, null, 0);
            if (length < 13 || length > 2 * 1024 * 1024 + 12)
                throw new InvalidOperationException("Could not capture the full VST3 state in " +
                    (tx ? "TX" : "RX") + " slot " + (slot + 1) + ". Rack was not saved.");
            byte[] state = new byte[length];
            if (cmaster.SaveVst3SlotState(tx ? 1 : 0, slot, state, state.Length) != length)
                throw new InvalidOperationException("VST3 state changed during capture; try saving again.");
            return new Vst3SavedSlot
            {
                Module = tx ? vst3TxSlotModules[slot] : vst3SlotModules[slot],
                ClassId = tx ? vst3TxSlotClassIds[slot] : vst3SlotClassIds[slot],
                Name = tx ? vst3TxSlotNames[slot] : vst3SlotNames[slot],
                Enabled = !(tx ? vst3TxSlotBypassed[slot] : vst3SlotBypassed[slot]),
                State = state
            };
        }

        private void SaveVst3RackFile()
        {
            if (vst3RackFileBusy) return;
            if (!console.PowerOn || console.MOX || console.TUN)
            {
                MessageBox.Show(this, "Start RX and leave TX/Tune off before saving the VST3 rack.",
                    "VST3 rack", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            vst3RackFileBusy = true;
            try
            {
                string path = Vst3RackFilePath;
                WriteVst3Rack(path, CaptureVst3Rack());
                MessageBox.Show(this, "RX/TX chain and native VST3 states saved in:\n" + path +
                    "\n\nThis is an optional backup; mode profiles save and restore automatically.",
                    "VST3 rack saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "VST3 rack save failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                vst3RackFileBusy = false;
            }
        }

        private static bool ValidateVst3SavedSlot(Vst3SavedSlot slot)
        {
            if (slot == null) return true;
            if (String.IsNullOrWhiteSpace(slot.Module) ||
                !(File.Exists(slot.Module) || Directory.Exists(slot.Module)) ||
                String.IsNullOrWhiteSpace(slot.ClassId) || slot.ClassId.Length != 32 ||
                !slot.ClassId.All(Uri.IsHexDigit) || slot.State == null ||
                slot.State.Length < 13 || slot.State.Length > 2 * 1024 * 1024 + 12) return false;
            return true;
        }

        private static bool ValidateVst3Order(int[] order)
        {
            return order != null && order.Length == Vst3RackSlots &&
                order.OrderBy(slot => slot).SequenceEqual(Enumerable.Range(0, Vst3RackSlots));
        }

        private static void ApplyVst3Order(bool tx, int[] desired)
        {
            for (int stage = 0; stage < Vst3RackSlots; stage++)
            {
                int current = -1;
                for (int probe = stage; probe < Vst3RackSlots; probe++)
                    if ((tx ? cmaster.GetTxVst3OrderAt(probe) :
                        cmaster.GetRx1Vst3OrderAt(probe)) == desired[stage])
                    { current = probe; break; }
                if (current < 0 || (current != stage &&
                    (tx ? cmaster.MoveTxVst3Order(current, stage) :
                        cmaster.MoveRx1Vst3Order(current, stage)) < 0))
                    throw new InvalidOperationException("Could not restore VST3 effect order.");
            }
        }

        private async Task RestoreVst3RackFileAsync()
        {
            await RestoreVst3RackFileAsync(false, console.RX1DSPMode);
        }

        private async Task RestoreVst3RackFileAsync(bool automatic, DSPMode mode)
        {
            if (vst3RackFileBusy) return;
            if (!console.PowerOn || console.MOX || console.TUN)
            {
                if (!automatic) MessageBox.Show(this, "Start RX and leave TX/Tune off before restoring the VST3 rack.",
                    "VST3 rack", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string path = automatic ? Vst3ModeRackFilePath(mode) : Vst3RackFilePath;
            if (automatic && !File.Exists(path) && File.Exists(Vst3RackFilePath) &&
                Directory.Exists(console.AppDataPath) &&
                !Directory.EnumerateFiles(console.AppDataPath, "VST3-Rack-*.json").Any())
                path = Vst3RackFilePath; // One-time migration from the former manual rack.
            if (!File.Exists(path))
            {
                if (automatic)
                {
                    try
                    {
                        for (int slot = 0; slot < Vst3RackSlots; slot++)
                        {
                            RestoreVst3Slot(false, slot, null);
                            RestoreVst3Slot(true, slot, null);
                        }
                        RefreshVst3Rack();
                        RefreshVst3TxRack();
                    }
                    catch (Exception error)
                    {
                        vst3AutoRestoreHealthy = false;
                        LogTool.AddLogEntry("VST3 empty mode restore failed: " + error.Message, "VST3");
                    }
                }
                else MessageBox.Show(this, "No saved rack was found. Use Save RX + TX first.",
                    "VST3 rack", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!automatic && MessageBox.Show(this, "Replace the currently loaded RX/TX racks with the saved rack? " +
                "TX effects will remain bypassed until you enable them manually.",
                "Restore VST3 rack", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            vst3RackFileBusy = true;
            try
            {
                FileInfo file = new FileInfo(path);
                if (file.Length > 64 * 1024 * 1024) throw new InvalidDataException("Saved rack file is too large.");
                Vst3SavedRack saved = Newtonsoft.Json.JsonConvert.DeserializeObject<Vst3SavedRack>(
                    File.ReadAllText(path, Encoding.UTF8));
                if (saved != null && saved.Version == 1 && saved.Rx != null && saved.Tx != null &&
                    saved.Rx.Length == 2 && saved.Tx.Length == 2 &&
                    saved.RxFirst >= 0 && saved.RxFirst <= 1 &&
                    saved.TxFirst >= 0 && saved.TxFirst <= 1)
                {
                    Array.Resize(ref saved.Rx, Vst3RackSlots);
                    Array.Resize(ref saved.Tx, Vst3RackSlots);
                    saved.RxOrder = new[] { saved.RxFirst, 1 - saved.RxFirst, 2, 3, 4, 5, 6, 7, 8, 9 };
                    saved.TxOrder = new[] { saved.TxFirst, 1 - saved.TxFirst, 2, 3, 4, 5, 6, 7, 8, 9 };
                    saved.Version = 3;
                }
                if (saved != null && saved.Version == 2 && saved.Rx != null && saved.Tx != null &&
                    saved.Rx.Length == 8 && saved.Tx.Length == 8 &&
                    saved.RxOrder != null && saved.TxOrder != null &&
                    saved.RxOrder.Length == 8 && saved.TxOrder.Length == 8 &&
                    saved.RxOrder.OrderBy(slot => slot).SequenceEqual(Enumerable.Range(0, 8)) &&
                    saved.TxOrder.OrderBy(slot => slot).SequenceEqual(Enumerable.Range(0, 8)))
                {
                    Array.Resize(ref saved.Rx, Vst3RackSlots);
                    Array.Resize(ref saved.Tx, Vst3RackSlots);
                    saved.RxOrder = saved.RxOrder.Concat(new[] { 8, 9 }).ToArray();
                    saved.TxOrder = saved.TxOrder.Concat(new[] { 8, 9 }).ToArray();
                    saved.Version = 3;
                }
                if (automatic && saved != null && ClarityTestEnabled &&
                    File.Exists(ClarityCrashMarkerPath) && saved.Rx != null && saved.Tx != null)
                {
                    foreach (Vst3SavedSlot[] slots in new[] { saved.Rx, saved.Tx })
                        for (int slot = 0; slot < slots.Length; slot++)
                            if (slots[slot] != null && IsClarityAllowed(slots[slot].Name, slots[slot].ClassId))
                                slots[slot] = null;
                    lblVst3ScanStatus.Text = "Previous Clarity test ended unexpectedly; Clarity auto-restore skipped.";
                }
                if (saved == null || saved.Version != 3 || saved.Rx == null || saved.Tx == null ||
                    saved.Rx.Length != Vst3RackSlots || saved.Tx.Length != Vst3RackSlots ||
                    !ValidateVst3Order(saved.RxOrder) || !ValidateVst3Order(saved.TxOrder) ||
                    !saved.Rx.All(ValidateVst3SavedSlot) || !saved.Tx.All(ValidateVst3SavedSlot))
                    throw new InvalidDataException("Saved rack has invalid or missing plugin data.");

                string probe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "thetis_vst3_bridge_test.exe");
                foreach (Vst3SavedSlot slot in saved.Rx.Concat(saved.Tx).Where(item => item != null))
                {
                    string failure = await Task.Run(() => PreflightVst3Effect(
                        probe, slot.Module, slot.ClassId, slot.State));
                    if (failure != null) throw new InvalidDataException(
                        "Preflight blocked " + slot.Name + ": " + failure);
                }
                if (IsDisposed || !IsHandleCreated || !console.PowerOn || console.MOX || console.TUN ||
                    (automatic && console.RX1DSPMode != mode))
                {
                    if (automatic) vst3AutoRestoreHealthy = false;
                    return;
                }
                if (automatic && ClarityTestEnabled &&
                    saved.Rx.Concat(saved.Tx).Any(item => item != null &&
                        IsClarityAllowed(item.Name, item.ClassId))) MarkClarityTestActive();
                Vst3SavedRack previous = new Vst3SavedRack
                {
                    RxOrder = Enumerable.Range(0, Vst3RackSlots).Select(cmaster.GetRx1Vst3OrderAt).ToArray(),
                    TxOrder = Enumerable.Range(0, Vst3RackSlots).Select(cmaster.GetTxVst3OrderAt).ToArray()
                };
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                {
                    previous.Rx[slot] = CaptureVst3Slot(false, slot);
                    previous.Tx[slot] = CaptureVst3Slot(true, slot);
                }
                if (vst3EditorForm != null) vst3EditorForm.Close();
                try
                {
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                    {
                        RestoreVst3Slot(false, slot, saved.Rx[slot]);
                        RestoreVst3Slot(true, slot, saved.Tx[slot], automatic);
                    }
                    ApplyVst3Order(false, saved.RxOrder);
                    ApplyVst3Order(true, saved.TxOrder);
                    CompactVst3Order(false);
                    CompactVst3Order(true);
                }
                catch
                {
                    try
                    {
                for (int slot = 0; slot < Vst3RackSlots; slot++)
                        {
                            RestoreVst3Slot(false, slot, previous.Rx[slot]);
                            RestoreVst3Slot(true, slot, previous.Tx[slot]);
                        }
                        ApplyVst3Order(false, previous.RxOrder);
                        ApplyVst3Order(true, previous.TxOrder);
                    }
                    catch { /* The outer error is still reported; keep radio stopped if needed. */ }
                    throw;
                }
                RefreshVst3Rack();
                RefreshVst3TxRack();
                if (!automatic) MessageBox.Show(this, "Saved rack restored. TX remains bypassed; enable it only after a low-power dummy-load check.",
                    "VST3 rack restored", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error)
            {
                if (automatic)
                {
                    vst3AutoRestoreHealthy = false;
                    if (lblVst3ScanStatus != null)
                        lblVst3ScanStatus.Text = "VST3 auto-restore failed for " + mode + "; saved profile preserved.";
                    LogTool.AddLogEntry("VST3 auto-restore failed for " + mode + ": " + error.Message, "VST3");
                }
                else MessageBox.Show(this, error.Message, "VST3 rack restore failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { vst3RackFileBusy = false; }
        }

        private void RestoreVst3Slot(bool tx, int slot, Vst3SavedSlot saved, bool restoreTxEnabled = false)
        {
            int result = tx ? cmaster.SetTxVst3EffectSlot(slot,
                saved == null ? null : saved.Module, saved == null ? null : saved.ClassId) :
                cmaster.SetRx1Vst3EffectSlot(slot,
                saved == null ? null : saved.Module, saved == null ? null : saved.ClassId);
            if (result < 0) throw new InvalidOperationException("Could not restore " +
                (tx ? "TX" : "RX") + " slot " + (slot + 1) + " (code " + result + ").");
            if (saved != null && cmaster.LoadVst3SlotState(tx ? 1 : 0, slot,
                saved.State, saved.State.Length) == 0)
            {
                if (tx) cmaster.SetTxVst3EffectSlot(slot, null, null);
                else cmaster.SetRx1Vst3EffectSlot(slot, null, null);
                throw new InvalidOperationException("Native state could not be restored for " + saved.Name + ".");
            }
            if (tx)
            {
                vst3TxSlotLoaded[slot] = saved != null;
                if (saved != null && restoreTxEnabled)
                    cmaster.SetTxVst3EnabledSlot(slot, saved.Enabled ? 1 : 0);
                vst3TxSlotBypassed[slot] = saved == null || !restoreTxEnabled || !saved.Enabled;
                vst3TxSlotNames[slot] = saved == null ? String.Empty : saved.Name;
                vst3TxSlotModules[slot] = saved == null ? String.Empty : saved.Module;
                vst3TxSlotClassIds[slot] = saved == null ? String.Empty : saved.ClassId;
                vst3TxSlotLatency[slot] = saved == null ? 0 : result;
            }
            else
            {
                if (saved != null) cmaster.SetRx1Vst3EnabledSlot(slot, saved.Enabled ? 1 : 0);
                vst3SlotLoaded[slot] = saved != null;
                vst3SlotBypassed[slot] = saved == null || !saved.Enabled;
                vst3SlotNames[slot] = saved == null ? String.Empty : saved.Name;
                vst3SlotModules[slot] = saved == null ? String.Empty : saved.Module;
                vst3SlotClassIds[slot] = saved == null ? String.Empty : saved.ClassId;
                vst3SlotLatency[slot] = saved == null ? 0 : result;
            }
        }

        private static string PreflightVst3Effect(string executable, string module, string classId,
            byte[] state = null)
        {
            if (!File.Exists(executable)) return "VST3 preflight helper is missing.";
            string temporaryState = null;
            try
            {
                if (state != null && state.Length > 0)
                {
                    temporaryState = Path.Combine(Path.GetTempPath(),
                        "thetis-vst3-state-" + Guid.NewGuid().ToString("N") + ".bin");
                    File.WriteAllBytes(temporaryState, state);
                }
                ProcessStartInfo start = new ProcessStartInfo(executable,
                    QuoteVst3Argument(module) + " " + QuoteVst3Argument(classId) + " 64" +
                    (temporaryState == null ? String.Empty :
                        " --state-file " + QuoteVst3Argument(temporaryState)))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };
                using (Process process = new Process())
                {
                    process.StartInfo = start;
                    process.Start();
                    Task<string> diagnostic = Task.Run(() => process.StandardError.ReadToEnd());
                    if (!process.WaitForExit(20000))
                    {
                        process.Kill();
                        process.WaitForExit();
                        return "effect timed out during isolated preflight.";
                    }
                    if (process.ExitCode == 0) return null;
                    string detail = diagnostic.Result.Trim();
                    if (detail.Length > 2000) detail = detail.Substring(0, 2000);
                    return "effect failed isolated preflight (exit " + process.ExitCode + "): " + detail;
                }
            }
            catch (Exception error) { return "preflight could not run: " + error.Message; }
            finally
            {
                if (temporaryState != null)
                {
                    try { File.Delete(temporaryState); } catch (IOException) { }
                }
            }
        }

        private static string QuoteVst3Argument(string value)
        {
            return "\"" + value.Replace("\"", String.Empty) + "\"";
        }

        private static string RunVst3Scanner(string executable, string arguments, int timeoutMs)
        {
            ProcessStartInfo start = new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            using (Process process = new Process())
            {
                process.StartInfo = start;
                process.Start();
                Task<string> output = Task.Run(() => process.StandardOutput.ReadToEnd());
                if (!process.WaitForExit(timeoutMs))
                {
                    process.Kill();
                    process.WaitForExit();
                    return "TIMEOUT";
                }
                return output.Result;
            }
        }

        private void PostVst3Scan(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        private string Vst3CatalogueCachePath
        {
            get { return Path.Combine(console.AppDataPath, "VST3-Catalogue.json"); }
        }

        private void EnsureVst3CatalogueLoaded()
        {
            if (vst3CatalogueLoaded) return;
            vst3CatalogueLoaded = true;
            LoadVst3CatalogueCache();
        }

        private void LoadVst3CatalogueCache()
        {
            try
            {
                string path = Vst3CatalogueCachePath;
                if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) return;
                Vst3CatalogCache cache = Newtonsoft.Json.JsonConvert.DeserializeObject<Vst3CatalogCache>(
                    File.ReadAllText(path, Encoding.UTF8));
                if (cache == null || cache.Version != 1 || cache.Effects == null ||
                    cache.Effects.Count > 10000) return;
                int restored = 0;
                foreach (Vst3CatalogEntry effect in cache.Effects)
                {
                    if (effect == null || String.IsNullOrWhiteSpace(effect.Name) ||
                        String.IsNullOrWhiteSpace(effect.Module) ||
                        !(File.Exists(effect.Module) || Directory.Exists(effect.Module)) ||
                        String.IsNullOrWhiteSpace(effect.ClassId) || effect.ClassId.Length != 32 ||
                        !effect.ClassId.All(Uri.IsHexDigit)) continue;
                    ListViewItem item = new ListViewItem(new[] { effect.Name, effect.Vendor ?? "",
                        effect.Version ?? "", effect.Type ?? "", "Cached", effect.Module });
                    item.Tag = Tuple.Create(effect.Module, effect.ClassId);
                    lvVst3Plugins.Items.Add(item);
                    restored++;
                }
                if (restored > 0)
                    lblVst3ScanStatus.Text = restored + " cached VST3 effects ready. Scan only to discover changes.";
            }
            catch (Exception) { /* A damaged cache must not block Setup or radio startup. */ }
        }

        private void SaveVst3CatalogueCache(List<Vst3CatalogEntry> effects)
        {
            string path = Vst3CatalogueCachePath;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Vst3CatalogCache cache = new Vst3CatalogCache
                {
                    ScannedUtc = DateTime.UtcNow,
                    Effects = effects
                };
                File.WriteAllText(temporary, Newtonsoft.Json.JsonConvert.SerializeObject(cache), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
                else File.Move(temporary, path);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private async Task ScanVst3CatalogueAsync()
        {
            if (vst3ScanRunning) return;
            string executable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "thetis_vst3_scan.exe");
            if (!File.Exists(executable))
            {
                lblVst3ScanStatus.Text = "Scanner not installed in this preview.";
                return;
            }
            vst3ScanRunning = true;
            btnVst3Scan.Enabled = false;
            lvVst3Plugins.Items.Clear();
            lblVst3ScanStatus.Text = "Discovering VST3 modules...";
            string[] folders = vst3CustomFolders.ToArray();
            List<Vst3CatalogEntry> cacheEntries = new List<Vst3CatalogEntry>();
            try
            {
                await Task.Run(() =>
                {
                    string listArgs = "--list" + (folders.Length == 0 ? "" :
                        " " + String.Join(" ", folders.Select(QuoteVst3Argument)));
                    string list = RunVst3Scanner(executable, listArgs, 15000);
                    if (list == "TIMEOUT") throw new TimeoutException("VST3 folder discovery timed out.");
                    string[] modules = list.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    int current = 0;
                    int found = 0;
                    int failed = 0;
                    int timedOut = 0;
                    foreach (string module in modules)
                    {
                        current++;
                        int progress = current;
                        PostVst3Scan(() => lblVst3ScanStatus.Text = "Inspecting " + progress + " / " + modules.Length + " modules...");
                        string result;
                        try { result = RunVst3Scanner(executable, "--inspect " + QuoteVst3Argument(module), 5000); }
                        catch (Exception error) { result = "FAIL\t" + error.Message; }
                        string[] lines = result.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        if (result == "TIMEOUT") lines = new[] { "TIMEOUT\tPlugin did not respond within 5 seconds" };
                        if (lines.Length == 0) lines = new[] { "FAIL\tScanner exited without plugin metadata" };
                        foreach (string line in lines)
                        {
                            string[] fields = line.Split('\t');
                            if (fields[0] == "OK" && fields.Length >= 6)
                            {
                                found++;
                                string[] values = { fields[1], fields[2], fields[3], fields[4], "Found", module };
                                string classId = fields[5];
                                cacheEntries.Add(new Vst3CatalogEntry
                                {
                                    Name = fields[1], Vendor = fields[2], Version = fields[3],
                                    Type = fields[4], Module = module, ClassId = classId
                                });
                                PostVst3Scan(() =>
                                {
                                    ListViewItem item = new ListViewItem(values);
                                    item.Tag = Tuple.Create(module, classId);
                                    lvVst3Plugins.Items.Add(item);
                                });
                            }
                            else if (fields[0] == "FAIL" || fields[0] == "TIMEOUT")
                            {
                                if (fields[0] == "TIMEOUT") timedOut++; else failed++;
                                string reason = fields.Length > 1 ? fields[1] : fields[0];
                                string[] values = { Path.GetFileName(module), "", "", "", fields[0], module };
                                PostVst3Scan(() =>
                                {
                                    ListViewItem item = new ListViewItem(values);
                                    item.ToolTipText = reason;
                                    lvVst3Plugins.Items.Add(item);
                                });
                            }
                        }
                    }
                    PostVst3Scan(() => lblVst3ScanStatus.Text = "Scan complete: " + found +
                        " effects found, " + failed + " failed, " + timedOut +
                        " timed out. No effect was inserted into RX/TX.");
                });
                try { SaveVst3CatalogueCache(cacheEntries); }
                catch (Exception error)
                {
                    if (!IsDisposed)
                        lblVst3ScanStatus.Text = "Scan complete, but the catalogue could not be saved: " + error.Message;
                }
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                {
                    lblVst3ScanStatus.Text = "Scan failed: " + error.Message;
                    if (lvVst3Plugins.Items.Count == 0) LoadVst3CatalogueCache();
                }
            }
            finally
            {
                vst3ScanRunning = false;
                if (!IsDisposed) btnVst3Scan.Enabled = true;
            }
        }
    }
}

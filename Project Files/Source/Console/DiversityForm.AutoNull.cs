using System;
using System.Drawing;
using System.Windows.Forms;

namespace Thetis
{
    public partial class DiversityForm
    {
        private Button autoNullButton;
        private bool publicAutoNullActive;
        private int autoNullMode;
        private int autoNullReference;
        private int autoNullGuardHz = 1500;
        private int autoNullHalfWidthHz = 60000;
        private decimal autoNullTau = 0.2M;
        private decimal autoNullCoherence = 0.25M;
        private bool autoNullHold;
        private bool autoNullCombine;
        private int autoNullShiftHz;
        private int autoNullNnrSlot;

        private void InitializePublicAutoNull()
        {
            autoNullButton = new Button {
                Name = "btnAutoNull", Text = "AUTO NULL",
                Location = new Point(166, 2), Size = new Size(76, 21),
                FlatStyle = FlatStyle.Flat, TabStop = false,
                Font = new Font("Microsoft Sans Serif", 7.5F, FontStyle.Bold)
            };
            autoNullButton.FlatAppearance.BorderSize = 1;
            autoNullButton.Click += (sender, args) => TogglePublicAutoNull();
            autoNullButton.MouseUp += (sender, args) => {
                if (args.Button == MouseButtons.Right) ShowPublicAutoNullSettings();
            };
            Controls.Add(autoNullButton);
            toolTip1.SetToolTip(autoNullButton,
                "WDSP 2.2.0 automatic nulling for two synchronous DDCs. Right-click for settings.");
            UpdatePublicAutoNullButton();
        }

        private void UpdatePublicAutoNullButton()
        {
            if (autoNullButton == null) return;
            autoNullButton.Text = publicAutoNullActive ? "NULL ON" : "AUTO NULL";
            autoNullButton.BackColor = publicAutoNullActive ? Color.LimeGreen : Color.FromArgb(48, 48, 48);
            autoNullButton.ForeColor = publicAutoNullActive ? Color.Black : Color.White;
            autoNullButton.FlatAppearance.BorderColor = publicAutoNullActive ? Color.DarkGreen : Color.Gray;
        }

        private void ApplyPublicAutoNullSettings()
        {
            WDSP.SetEXTANULLNr(0, 2, autoNullReference);
            WDSP.SetEXTANULLPassband(0, console.RX1FilterLow, console.RX1FilterHigh);
            WDSP.SetEXTANULLEstBand(0, autoNullGuardHz, autoNullHalfWidthHz);
            WDSP.SetEXTANULLTau(0, (double)autoNullTau);
            WDSP.SetEXTANULLThreshold(0, (double)autoNullCoherence);
            WDSP.SetEXTANULLHold(0, autoNullHold ? 1 : 0);
            WDSP.SetEXTANULLCombine(0, autoNullCombine ? 1 : 0);
            WDSP.SetEXTANULLNNRModel(0, autoNullNnrSlot);
            WDSP.SetEXTANULLShift(0, autoNullShiftHz);
            WDSP.SetEXTANULLMode(0, autoNullMode);
        }

        private void TogglePublicAutoNull()
        {
            if (publicAutoNullActive) { StopPublicAutoNull(); return; }
            if (!console.PowerOn || console.MOX || !console.Diversity2) {
                MessageBox.Show(this, "Start RX and enable Diversity with two synchronous DDCs first.",
                    "Auto Null", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try {
                radRxSourceRx1Rx2.Checked = true;
                WDSP.SetEXTDIVAutoNull(0, 0);
                ApplyPublicAutoNullSettings();
                WDSP.flush_anullEXT(0);
                WDSP.SetEXTDIVRun(0, 1);
                WDSP.SetEXTANULLRun(0, 1);
                publicAutoNullActive = true;
                UpdatePublicAutoNullButton();
            }
            catch (Exception ex) {
                StopPublicAutoNull();
                MessageBox.Show(this, "Auto Null could not start: " + ex.Message,
                    "Auto Null", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void StopPublicAutoNull()
        {
            if (!publicAutoNullActive) return;
            try { WDSP.SetEXTANULLRun(0, 0); } catch { }
            publicAutoNullActive = false;
            UpdatePublicAutoNullButton();
        }

        private void ShowPublicAutoNullSettings()
        {
            using (Form form = new Form {
                Text = "WDSP 2.2.0 Auto Null (experimental)", Width = 400, Height = 460,
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false
            }) {
                TableLayoutPanel grid = new TableLayoutPanel {
                    Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true,
                    Padding = new Padding(10)
                };
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
                form.Controls.Add(grid);
                Action<string, Control> row = (caption, control) => {
                    int index = grid.RowCount++;
                    grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
                    grid.Controls.Add(new Label { Text = caption, AutoSize = true,
                        Anchor = AnchorStyles.Left }, 0, index);
                    control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                    grid.Controls.Add(control, 1, index);
                };
                Func<decimal, decimal, decimal, int, NumericUpDown> number =
                    (value, minimum, maximum, decimals) => new NumericUpDown {
                        DecimalPlaces = decimals, Minimum = minimum, Maximum = maximum,
                        Increment = decimals == 0 ? 1M : 0.01M,
                        Value = Math.Min(maximum, Math.Max(minimum, value))
                    };
                ComboBox mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                mode.Items.AddRange(new object[] { "Spectrum floor", "RX passband", "Passband + NNR" });
                mode.SelectedIndex = autoNullMode;
                row("Estimator mode", mode);
                ComboBox reference = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                reference.Items.AddRange(new object[] { "RX1", "RX2" });
                reference.SelectedIndex = autoNullReference;
                row("Reference receiver", reference);
                NumericUpDown guard = number(autoNullGuardHz, 0, 20000, 0);
                row("Guard (Hz)", guard);
                NumericUpDown width = number(autoNullHalfWidthHz, 100, 192000, 0);
                row("Half-width (Hz)", width);
                NumericUpDown tau = number(autoNullTau, 0.01M, 10M, 2);
                row("Tracking time (s)", tau);
                NumericUpDown coherence = number(autoNullCoherence, 0, 1, 2);
                row("Min. coherence", coherence);
                CheckBox hold = new CheckBox { Checked = autoNullHold, Text = "Hold weights" };
                row("Hold", hold);
                CheckBox combine = new CheckBox { Checked = autoNullCombine, Text = "Combine" };
                row("Combine", combine);
                NumericUpDown shift = number(autoNullShiftHz, -20000, 20000, 0);
                row("Shift (Hz)", shift);
                NumericUpDown nnr = number(autoNullNnrSlot, 0, 3, 0);
                row("NNR model slot", nnr);
                Button ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
                row("", ok);
                form.AcceptButton = ok;
                if (form.ShowDialog(this) != DialogResult.OK) return;
                autoNullMode = mode.SelectedIndex;
                autoNullReference = reference.SelectedIndex;
                autoNullGuardHz = (int)guard.Value;
                autoNullHalfWidthHz = (int)width.Value;
                autoNullTau = tau.Value;
                autoNullCoherence = coherence.Value;
                autoNullHold = hold.Checked;
                autoNullCombine = combine.Checked;
                autoNullShiftHz = (int)shift.Value;
                autoNullNnrSlot = (int)nnr.Value;
                if (publicAutoNullActive) ApplyPublicAutoNullSettings();
            }
        }
    }
}

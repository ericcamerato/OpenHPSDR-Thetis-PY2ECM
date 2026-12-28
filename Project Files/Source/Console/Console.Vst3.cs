// VST3 RX/TX rack controls for the public-base test build.
using System;
using System.Drawing;
using System.Windows.Forms;
namespace Thetis
{
    public partial class Console : Form
    {
        private CheckBoxTS btnVstRx;
        private CheckBoxTS btnVstTx;

        private void InitialisePrivateVst3Buttons()
        {
            // Keep the DEXP slider on its own row. Use compact rack buttons
            // below it, aligned with DEXP on the left and the VOX slider on the right.
            int left = chkNoiseGate.Left;
            int right = ptbVOX.Right;
            const int gap = 6;
            int width = Math.Min(chkRXEQ.Width + 10, (right - left - gap) / 2);
            btnVstRx = CreatePrivateVst3Button("VST RX", left, width);
            btnVstRx.Name = "btnPrivateVst3Rx";
            btnVstTx = CreatePrivateVst3Button("VST TX", right - width, width);
            btnVstTx.Name = "btnPrivateVst3Tx";
            panelModeSpecificPhone.Controls.Add(btnVstRx);
            panelModeSpecificPhone.Controls.Add(btnVstTx);
            btnVstRx.BringToFront();
            btnVstTx.BringToFront();
            toolTip1.SetToolTip(btnVstRx, "Left-click: toggle RX VST3 rack. Right-click: open rack settings.");
            toolTip1.SetToolTip(btnVstTx, "Left-click: toggle TX VST3 rack. Right-click: open rack settings.");
            btnVstRx.MouseDown += (sender, args) =>
            {
                if (args.Button == MouseButtons.Right) SetupForm.ShowVst3Settings(false);
            };
            btnVstTx.MouseDown += (sender, args) =>
            {
                if (args.Button == MouseButtons.Right) SetupForm.ShowVst3Settings(true);
            };
            btnVstRx.MouseUp += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left) SetupForm.ToggleVst3Chain(false);
            };
            btnVstTx.MouseUp += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left) SetupForm.ToggleVst3Chain(true);
            };
            RefreshVst3MainButtons(false, false);
        }

        private CheckBoxTS CreatePrivateVst3Button(string text, int left, int width)
        {
            CheckBoxTS button = new CheckBoxTS
            {
                Text = text,
                Size = new Size(width, chkRXEQ.Height),
                Location = new Point(left, chkNoiseGate.Bottom + 4),
                Appearance = Appearance.Button,
                AutoCheck = false,
                FlatStyle = FlatStyle.Flat,
                BackColor = chkRXEQ.BackColor,
                ForeColor = chkRXEQ.ForeColor,
                Font = chkRXEQ.Font,
                Padding = new Padding(0, 0, 4, 0),
                TextAlign = ContentAlignment.MiddleCenter
            };
            button.FlatAppearance.BorderSize = 0;
            return button;
        }

        public void RefreshVst3MainButtons(bool rxActive, bool txActive)
        {
            if (btnVstRx == null || btnVstTx == null || IsDisposed) return;
            btnVstRx.Checked = rxActive;
            btnVstTx.Checked = txActive;
            btnVstRx.BackColor = rxActive ? button_selected_color : SystemColors.Control;
            btnVstTx.BackColor = txActive ? button_selected_color : SystemColors.Control;
            btnVstRx.ForeColor = chkRXEQ.ForeColor;
            btnVstTx.ForeColor = chkTXEQ.ForeColor;
        }
    }
}

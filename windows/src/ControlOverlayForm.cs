using System;
using System.Drawing;
using System.Windows.Forms;

namespace WinPadLinkHost
{
    internal sealed class ControlOverlayForm : Form
    {
        private readonly Label _label;

        public ControlOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(21, 128, 61);
            ForeColor = Color.White;
            Size = new Size(560, 40);
            Opacity = 0.93;

            _label = new Label();
            _label.Dock = DockStyle.Fill;
            _label.TextAlign = ContentAlignment.MiddleCenter;
            _label.Font = new Font("Malgun Gothic", 10.0f, FontStyle.Bold);
            _label.ForeColor = Color.White;
            _label.Text = "노트북 키보드·마우스 → iPhone / iPad 전달 중   |   복귀: 반대쪽 끝 이동 또는 Ctrl+Alt+S";
            Controls.Add(_label);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // WS_EX_TOOLWINDOW (0x80) | WS_EX_TRANSPARENT (0x20) | WS_EX_LAYERED (0x80000) | WS_EX_NOACTIVATE (0x08000000)
                cp.ExStyle |= 0x00000080 | 0x00000020 | 0x00080000 | 0x08000000;
                return cp;
            }
        }

        public void ShowBanner(string text)
        {
            if (!string.IsNullOrEmpty(text))
                _label.Text = text;
            Rectangle primary = Screen.PrimaryScreen.Bounds;
            Location = new Point(primary.Left + (primary.Width - Width) / 2, primary.Top + 18);
            if (!Visible)
                Show();
        }
    }
}

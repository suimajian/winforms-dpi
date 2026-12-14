using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace WinformsDpi
{
    /// <summary>
    /// Minimal shell that uses both helpers: DPI scaling on show, and a job object so
    /// the child process cannot outlive the window.
    /// </summary>
    public class SampleForm : DpiScaledForm
    {
        private readonly Label _dpiLabel = new Label();
        private readonly Button _spawn = new Button();
        private Process _child;
        private KillOnCloseJob _job;

        private readonly bool _perMonitor;

        public SampleForm() : this(false)
        {
        }

        public SampleForm(bool perMonitor)
        {
            _perMonitor = perMonitor;

            Text = "winforms-dpi sample";
            ClientSize = new Size(420, 200);

            _dpiLabel.Text = "DPI: …";
            _dpiLabel.Location = new Point(16, 16);
            _dpiLabel.AutoSize = true;

            _spawn.Text = "start child (node -e)";
            _spawn.Location = new Point(16, 48);
            _spawn.Size = new Size(180, 30);
            _spawn.Click += delegate { StartChild(); };

            Controls.Add(_dpiLabel);
            Controls.Add(_spawn);
        }

        protected override void OnScaled(float factor)
        {
            // Pixel arithmetic WinForms cannot scale for us: a fixed-width button is
            // fine, but a column width or splitter distance usually is not. Called
            // again after a DPI change, so derive from the base width instead of
            // multiplying what is already multiplied.
            _spawn.Width = (int)Math.Round(180 * factor);
            RefreshDpiLabel();
        }

        private void RefreshDpiLabel()
        {
            uint dpi = Native.WindowDpi(Handle);
            if (dpi == 0)
                dpi = Native.SystemDpi();
            _dpiLabel.Text = string.Format("DPI {0} - factor {1:0.00} - {2}",
                dpi, DpiFactor, _perMonitor ? "per-monitor" : "system");
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RefreshDpiLabel();

            // Created once and kept for the lifetime of the window: disposing it here
            // would kill any child that is already assigned. The null check keeps a
            // second OnShown from overwriting (and leaking) the first job.
            if (_job == null)
                _job = new KillOnCloseJob();
        }

        private void StartChild()
        {
            try
            {
                if (_job == null)
                    _job = new KillOnCloseJob();

                // Kill the previous child, not just its Process object: disposing
                // the object only releases our handle and leaves the old node
                // running inside the job, so repeated clicks pile up children.
                KillChild();

                var psi = new ProcessStartInfo("node", "-e \"setInterval(function(){},1000)\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                _child = Process.Start(psi);
                int error;
                if (_child != null && !_job.Assign(_child, out error))
                {
                    // An unassigned child would outlive the window, which is the
                    // one thing this sample exists to prevent: kill it rather
                    // than leave it running unmanaged.
                    MessageBox.Show("AssignProcessToJobObject failed (Win32 " + error
                        + "); killing the unmanaged child");
                    KillChild();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("start failed: " + ex.Message);
            }
        }

        private void KillChild()
        {
            if (_child == null)
                return;
            try
            {
                if (!_child.HasExited)
                    _child.Kill();
            }
            catch (InvalidOperationException)
            {
                // Exited between the check and the kill; nothing left to do.
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
            _child.Dispose();
            _child = null;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            // Disposing the job is what terminates any assigned child; do it
            // explicitly instead of relying on process exit.
            KillChild();
            if (_job != null)
            {
                _job.Dispose();
                _job = null;
            }
            base.OnFormClosed(e);
        }

        [STAThread]
        public static void Main()
        {
            // Without this the process is DPI-unaware: Windows reports 96 to it, the
            // OS bitmap-stretches the window, and GetDpiForSystem() returns 96 even on
            // a 175% display. Per-monitor is what makes WM_DPICHANGED arrive when the
            // window is dragged to a monitor with a different scale; the fallbacks
            // inside DpiAwareness keep Windows 7/8.1 working.
            bool perMonitor = DpiAwareness.EnablePerMonitor();

            Application.EnableVisualStyles();
            Application.Run(new SampleForm(perMonitor));
        }
    }
}

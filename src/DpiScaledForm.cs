using System;
using System.Drawing;
using System.Windows.Forms;

namespace WinformsDpi
{
    /// <summary>
    /// A form that scales itself once, by the system DPI factor, the first time it is shown.
    ///
    /// Why not <c>AutoScaleMode = AutoScaleMode.Dpi</c>: in a .NET Framework process
    /// that is not DPI aware, WinForms reads <c>Control.DeviceDpi</c> from a manifest
    /// hint. Without a per-monitor manifest, a 175% display still reports 96, the
    /// factor stays 1.0f and nothing scales. <c>GetDpiForSystem()</c> asks Windows
    /// directly and returns 168 there.
    ///
    /// The consequence of not scaling is not "slightly small text": every hardcoded
    /// pixel constant keeps its 100% value while the font is rendered at 175%. A
    /// label with <c>Height = 20</c> then clips its own glyphs.
    /// </summary>
    public class DpiScaledForm : Form
    {
        private bool _scaled;

        /// <summary>
        /// DPI divided by 96: 1.0 at 100%, 1.75 at 175%.
        ///
        /// Prefers the window's own DPI and falls back to the system value, because a
        /// process that never declared DPI awareness is virtualized: Windows reports
        /// 96 to it and stretches the result, and <c>GetDpiForSystem()</c> alone will
        /// happily return 96 on a 175% monitor. For a process that is not per-monitor
        /// aware the two agree anyway; the fallback only matters when the handle does
        /// not exist yet.
        ///
        /// On Windows 7/8.1 the API does not exist at all: <see cref="Native"/> looks
        /// the entry points up at runtime, returns 0, and this property falls back to
        /// 96 — the form simply does not scale, instead of throwing
        /// <c>EntryPointNotFoundException</c> during the first paint.
        /// </summary>
        public float DpiFactor
        {
            get
            {
                uint dpi = 0;
                if (IsHandleCreated)
                    dpi = Native.WindowDpi(Handle);
                if (dpi == 0)
                    dpi = Native.SystemDpi();
                if (dpi == 0)
                    dpi = (uint)CreateGraphics().DpiX;   // GDI's opinion, 96 on old systems
                return dpi == 0 ? 1f : dpi / 96f;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitToDpi();
        }

        /// <summary>
        /// Scale every child control by the DPI factor, then let the subclass fix up
        /// whatever pixel arithmetic WinForms cannot scale (column widths, splitter
        /// distances, MinimumSize).
        ///
        /// Call this again after the user changes the display scale; idempotence is
        /// the subclass's job, because only it knows what it already adjusted.
        /// </summary>
        protected void FitToDpi()
        {
            if (_scaled || !IsHandleCreated)
                return;

            float factor = DpiFactor;
            if (factor <= 1.001f)
                return;

            _scaled = true;
            Scale(new SizeF(factor, factor));
            OnScaled(factor);
        }

        /// <summary>Called once after <see cref="Form.Scale(SizeF)"/>; override to scale columns.</summary>
        protected virtual void OnScaled(float factor)
        {
        }
    }
}

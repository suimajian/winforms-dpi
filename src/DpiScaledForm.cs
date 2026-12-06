using System;
using System.Drawing;
using System.Runtime.InteropServices;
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
        private const int WM_DPICHANGED = 0x02E0;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            internal int Left, Top, Right, Bottom;
        }

        private float _appliedFactor = 1f;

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
                {
                    // Last resort on a system without GetDpiForSystem (Windows 7).
                    // The Graphics object owns an HDC and a GDI region; letting it
                    // fall to the finalizer means a handle per call, and this
                    // property is read from OnShown and again from WndProc.
                    using (Graphics g = CreateGraphics())
                        dpi = (uint)g.DpiX;
                }
                return dpi == 0 ? 1f : dpi / 96f;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitToDpi();
        }

        /// <summary>
        /// Handles WM_DPICHANGED, which only arrives when the process is per-monitor
        /// aware (see <see cref="DpiAwareness"/>). Windows suggests a new window
        /// rectangle in lParam for the monitor the window just moved to; the layout is
        /// rescaled by the ratio between the old and the new factor, and the suggested
        /// rectangle wins on position and size.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != WM_DPICHANGED || m.LParam == IntPtr.Zero)
                return;

            float factor = DpiFactor;
            bool scaled = false;
            if (factor > 0f && Math.Abs(factor - _appliedFactor) > 0.001f)
            {
                float ratio = factor / _appliedFactor;
                Scale(new SizeF(ratio, ratio));
                _appliedFactor = factor;
                scaled = true;
            }

            // No separate "have I scaled" flag any more: WM_DPICHANGED records the
            // factor in _appliedFactor, and FitToDpi keys off that same value, so a
            // pre-OnShown message cannot make OnShown scale the layout a second time.

            try
            {
                NativeRect suggested = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                Bounds = new Rectangle(
                    suggested.Left,
                    suggested.Top,
                    suggested.Right - suggested.Left,
                    suggested.Bottom - suggested.Top);
            }
            catch (ArgumentException)
            {
                // A malformed lParam is not worth crashing over.
            }

            // Only report a scale that actually happened. WM_DPICHANGED for an
            // unchanged DPI is routine (duplicate/spurious messages while dragging
            // across monitors), and a callback that fires anyway makes the usual
            // relative fix-up (`Width * factor`) compound the factor on every
            // message even though nothing was scaled.
            if (scaled)
                OnScaled(factor);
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
            if (!IsHandleCreated)
                return;

            // Gate on the factor, not on a "have I ever scaled" flag: the flag is set
            // by WM_DPICHANGED too, so keying off it made a documented second call
            // (after the user changes the display scale) silently do nothing.
            float factor = DpiFactor;
            if (factor <= 1.001f || Math.Abs(factor - _appliedFactor) <= 0.001f)
                return;

            Scale(new SizeF(factor / _appliedFactor, factor / _appliedFactor));
            _appliedFactor = factor;
            OnScaled(factor);
        }

        /// <summary>Called after a scale was actually applied; override to scale columns.</summary>
        protected virtual void OnScaled(float factor)
        {
        }
    }
}

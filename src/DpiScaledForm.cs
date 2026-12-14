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
                // No side effects: a getter must not create the window handle
                // (CreateGraphics does, when there is none yet) or throw on a
                // disposed form. Before the handle exists, and after disposal,
                // the system value / last applied factor is the honest answer.
                if (IsDisposed)
                    return _appliedFactor;
                uint dpi = 0;
                if (IsHandleCreated)
                    dpi = Native.WindowDpi(Handle);
                if (dpi == 0)
                    dpi = Native.SystemDpi();
                if (dpi == 0 && IsHandleCreated)
                {
                    // Last resort on a system without GetDpiForSystem (Windows 7),
                    // and only once the handle exists, so CreateGraphics cannot
                    // force-create it. The Graphics object owns an HDC and a GDI
                    // region; letting it fall to the finalizer means a handle per
                    // call, and this property is read from OnShown and WndProc.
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

            // wParam carries the new DPI in its low word and is the value
            // Windows itself computed for this message; prefer it over asking
            // again, which can still answer with the old monitor's DPI while
            // the window is mid-drag. Fall back to querying when it is absent.
            float factor = FactorFromWParam(m.WParam);
            if (factor <= 0f)
                factor = DpiFactor;
            // ApplyFactor fires OnScaled itself, and only when a scale actually
            // happened: WM_DPICHANGED for an unchanged DPI is routine
            // (duplicate/spurious messages while dragging across monitors), and
            // a callback that fires anyway makes the usual relative fix-up
            // (`Width * factor`) compound the factor on every message.
            ApplyFactor(factor);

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
        }

        /// <summary>
        /// Scale every child control by the DPI factor, then let the subclass fix up
        /// whatever pixel arithmetic WinForms cannot scale (column widths, splitter
        /// distances, MinimumSize).
        ///
        /// Call this again after the user changes the display scale, in either
        /// direction. Calling it when the factor has not changed is a no-op and
        /// does not re-fire <see cref="OnScaled"/>; the subclass fix-up should
        /// still derive from base (100%) values, since OnScaled receives the
        /// absolute factor each time it does fire.
        /// </summary>
        protected void FitToDpi()
        {
            if (!IsHandleCreated)
                return;

            // Gate on the factor, not on a "have I ever scaled" flag: the flag is set
            // by WM_DPICHANGED too, so keying off it made a documented second call
            // (after the user changes the display scale) silently do nothing.
            // No lower bound on the factor either: going back from 175% to 100%
            // must scale the layout down again, exactly as WM_DPICHANGED does.
            ApplyFactor(DpiFactor);
        }

        // The one scaling path, shared by FitToDpi and WM_DPICHANGED so the two
        // cannot disagree about shrinking, idempotence, or when OnScaled fires.
        private bool ApplyFactor(float factor)
        {
            float ratio;
            if (!TryComputeRatio(factor, _appliedFactor, out ratio))
                return false;
            Scale(new SizeF(ratio, ratio));
            _appliedFactor = factor;
            OnScaled(factor);
            return true;
        }

        /// <summary>
        /// Pure scaling decision, split out so it can be tested without a window:
        /// scale only when the factor actually changed, in either direction.
        /// </summary>
        internal static bool TryComputeRatio(float factor, float appliedFactor, out float ratio)
        {
            ratio = 1f;
            if (factor <= 0f || appliedFactor <= 0f)
                return false;
            if (Math.Abs(factor - appliedFactor) <= 0.001f)
                return false;
            ratio = factor / appliedFactor;
            return true;
        }

        /// <summary>WM_DPICHANGED packs the new DPI into wParam's low word.</summary>
        internal static float FactorFromWParam(IntPtr wParam)
        {
            int dpi = (int)(wParam.ToInt64() & 0xFFFF);
            return dpi > 0 ? dpi / 96f : 0f;
        }

        /// <summary>Called after a scale was actually applied; override to scale columns.</summary>
        protected virtual void OnScaled(float factor)
        {
        }
    }
}

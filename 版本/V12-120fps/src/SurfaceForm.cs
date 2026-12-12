using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BiliDanmaku
{
    /// <summary>
    /// 逐像素透明窗口基类：背景可以半透明，文字保持完全不透明。
    /// 代价是窗口里不能放真实控件，所有内容都得自己画。
    /// </summary>
    public class SurfaceForm : Form
    {
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)]
        struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        Bitmap surface;
        bool dirty = true;
        bool rendering;
        bool needTopMost;
        long lastRenderTicks;
        public static double LastFrameMs;   // 上一帧的绘制+推送耗时，供性能统计

        public SurfaceForm()
        {
            Icon = AppIcon.Frame;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            DoubleBuffered = false;
        }

        protected override void OnPaint(PaintEventArgs e) { }
        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, 33, ref pref, 4);
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            InvalidateSurface();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            InvalidateSurface();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) RenderNow();
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            dirty = true;
        }

        public void InvalidateSurface()
        {
            dirty = true;
        }

        /// <summary>由界面定时器驱动：脏了才重绘</summary>
        public void Tick()
        {
            if (!dirty) return;
            RenderNow();
        }

        /// <summary>立刻渲染一帧，带 3ms 节流（120fps 一帧 8.3ms，节流不能卡在 10ms）</summary>
        public void RenderNow()
        {
            if (!IsHandleCreated || !Visible) return;
            if (rendering) { dirty = true; return; }
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (lastRenderTicks != 0 &&
                (now - lastRenderTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency < 3.0)
            {
                dirty = true;
                return;
            }
            lastRenderTicks = now;
            rendering = true;
            dirty = false;
            try { RenderSurface(); }
            catch (Exception ex) { Log.Write(ex); }
            finally { rendering = false; }
        }

        void EnsureSurface()
        {
            if (surface != null && surface.Width == Width && surface.Height == Height) return;
            if (surface != null) surface.Dispose();
            surface = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppArgb);
        }

        void RenderSurface()
        {
            if (!IsHandleCreated) return;
            // 最小化时窗口尺寸会变成 0，别拿它去建位图
            if (Width < 40 || Height < 40) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            EnsureSurface();
            using (var g = Graphics.FromImage(surface))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                OnRender(g);
            }
            long drawMs = sw.ElapsedMilliseconds;
            Push();
            long pushMs = sw.ElapsedMilliseconds - drawMs;
            LastFrameMs = sw.Elapsed.TotalMilliseconds;
            if (sw.ElapsedMilliseconds >= 10 && Environment.GetEnvironmentVariable("BILIDANMAKU_PERF") == "1")
                Log.Write("帧 " + sw.ElapsedMilliseconds + "ms (绘制 " + drawMs + " / 推送 " + pushMs + ") @ " + Width + "x" + Height);
        }

        protected virtual void OnRender(Graphics g) { }

        void Push()
        {
            if (surface == null) return;
            int exStyle = GetWindowLong(Handle, Native.GWL_EXSTYLE);
            if ((exStyle & Native.WS_EX_LAYERED) == 0)
            {
                SetWindowLong(Handle, Native.GWL_EXSTYLE, exStyle | Native.WS_EX_LAYERED);
                needTopMost = true;   // 改样式会把置顶标志弄丢，下一帧补回来
            }

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                // 只在改过扩展样式后重新置顶一次；每帧都调 SetWindowPos 会把输入框的焦点抢走
                if (needTopMost)
                {
                    needTopMost = false;
                    if (TopMost)
                        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                }

                hBmp = surface.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(memDc, hBmp);

                var size = new SIZE(); size.cx = surface.Width; size.cy = surface.Height;
                var src = new POINT(); src.x = 0; src.y = 0;
                var dst = new POINT(); dst.x = Left; dst.y = Top;
                var bf = new BLENDFUNCTION();
                bf.BlendOp = 0; bf.BlendFlags = 0; bf.SourceConstantAlpha = 255; bf.AlphaFormat = 1;

                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref bf, 2);
            }
            catch (Exception ex) { Log.Write(ex); }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memDc, old);
                if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (surface != null) { surface.Dispose(); surface = null; }
            base.OnFormClosed(e);
        }
    }
}

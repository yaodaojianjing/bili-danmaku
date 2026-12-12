using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BiliDanmaku
{
    /// <summary>
    /// 逐像素透明窗口里放不了真实控件，所以输入框做成一个独立小窗，
    /// 位置和外观与浮窗里画出来的输入条完全对齐，看上去就是同一个。
    /// </summary>
    public class InputPopup : Form
    {
        readonly TextBox box;
        Font font;                 // 自己留一份：主窗重建字体会 Dispose 掉共用对象
        bool useRegion;            // Win10 没有 DWM 圆角，退回 Region 硬裁
        bool sendHot;
        Rectangle sendRect;

        public event Action<string> Submitted;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public InputPopup(Font font)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(30, 33, 43);
            TopMost = true;
            DoubleBuffered = true;
            Padding = new Padding(1);

            this.font = CopyFont(font);

            box = new TextBox();
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Color.FromArgb(30, 33, 43);
            box.ForeColor = Color.FromArgb(238, 240, 246);
            box.Font = CopyFont(font);
            box.MaxLength = 40;
            box.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    SubmitCurrent();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    box.Clear();
                    Hide();
                }
            };
            box.TextChanged += delegate { Invalidate(); };
            Controls.Add(box);
        }

        /// <summary>回车和「发送」走同一条路：发完不关窗、不丢焦点、立刻清空</summary>
        void SubmitCurrent()
        {
            string t = box.Text.Trim();
            box.Clear();
            if (t.Length > 0 && Submitted != null) Submitted(t);
            try
            {
                ActiveControl = box;
                box.Focus();
                box.SelectionStart = box.TextLength;
            }
            catch { }
        }

        /// <summary>主窗重建字体后同步输入框字号（缩放时正文 8~16pt 会变）</summary>
        public void SetFont(Font f)
        {
            if (f == null || box == null) return;
            var old = this.font;
            this.font = CopyFont(f);
            if (old != null && old != this.font) old.Dispose();
            var oldBox = box.Font;
            box.Font = CopyFont(f);
            if (oldBox != null && oldBox != box.Font) oldBox.Dispose();
            LayoutBox();
            Invalidate();
        }

        static Font CopyFont(Font f)
        {
            return new Font(f.FontFamily, f.Size, f.Style, GraphicsUnit.Point);
        }

        float Scale()
        {
            float sc = DeviceDpi / 96f;
            return sc <= 0 ? 1f : sc;
        }

        int SendWidth()
        {
            if (font == null) return 0;
            float sc = Scale();
            using (var g = CreateGraphics())
                return (int)Math.Ceiling(g.MeasureString("发送", font).Width) + (int)Math.Round(16 * sc);
        }

        void LayoutBox()
        {
            if (box == null) return;
            int pad = (int)Math.Round(12 * Scale());
            int bh = box.PreferredHeight;
            int sw = SendWidth();
            int bw = Math.Max(40, Width - pad * 2 - sw);
            box.SetBounds(pad, (Height - bh) / 2, bw, bh);
            sendRect = new Rectangle(Width - pad - sw, (Height - bh) / 2, sw, bh);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBox();
            if (useRegion) ApplyRadiusRegion();
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Win11：让系统给圆角（带抗锯齿）
            int pref = 2; // DWMWCP_ROUND
            int hr;
            try { hr = DwmSetWindowAttribute(Handle, 33, ref pref, 4); }
            catch { hr = -1; }
            if (hr != 0)
            {
                useRegion = true;
                ApplyRadiusRegion();
            }
        }

        int Radius()
        {
            return Math.Max(4, (int)Math.Round(9 * Scale()));
        }

        void ApplyRadiusRegion()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            using (var path = Round(new Rectangle(0, 0, Width, Height), Radius()))
            {
                var old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            if (d <= 0 || d > r.Width || d > r.Height)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            using (var path = Round(new Rectangle(0, 0, Width - 1, Height - 1), Radius()))
            using (var p = new Pen(Color.FromArgb(120, 251, 114, 153)))
                g.DrawPath(p, path);

            // 「发送」用画的方式做按钮：纯文字、浅色，悬停时亮一点
            if (sendRect.Width > 0 && font != null)
            {
                var c = sendHot ? Color.FromArgb(251, 240, 244) : Color.FromArgb(190, 196, 210);
                var sz = g.MeasureString("发送", font);
                using (var b = new SolidBrush(c))
                    g.DrawString("发送", font, b,
                        sendRect.X + (sendRect.Width - sz.Width) / 2f,
                        sendRect.Y + (sendRect.Height - sz.Height) / 2f);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hot = sendRect.Contains(e.Location);
            if (hot != sendHot) { sendHot = hot; Cursor = hot ? Cursors.Hand : Cursors.IBeam; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (sendHot) { sendHot = false; Cursor = Cursors.IBeam; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && sendRect.Contains(e.Location))
            {
                SubmitCurrent();
                return;
            }
            // 点空白处把焦点还给输入框
            try { ActiveControl = box; box.Focus(); } catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            box.Clear();
            ActiveControl = box;
            box.Focus();
            StartFocusRetry();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            ActiveControl = box;
            box.Focus();
            StartFocusRetry();
        }

        System.Windows.Forms.Timer focusRetry;
        int focusTries;

        /// <summary>窗口刚显示时焦点常常落不到文本框上，这里连按几帧直到成功</summary>
        void StartFocusRetry()
        {
            focusTries = 0;
            if (focusRetry == null)
            {
                focusRetry = new System.Windows.Forms.Timer();
                focusRetry.Interval = 70;
                focusRetry.Tick += delegate
                {
                    if (box.Focused || focusTries++ > 10)
                    {
                        focusRetry.Stop();
                        return;
                    }
                    try { ActiveControl = box; box.Focus(); } catch { }
                };
            }
            focusRetry.Start();
        }
        public void FocusInput()
        {
            try
            {
                ActiveControl = box;
                box.Focus();
                box.SelectionStart = box.TextLength;
                StartFocusRetry();
            }
            catch { }
        }

        /// <summary>跟随主窗口移动/缩放，不抢焦点</summary>
        public void MoveTo(Point p, Size size)
        {
            if (!IsHandleCreated) return;
            Native.SetWindowPos(Handle, IntPtr.Zero, p.X, p.Y, size.Width, size.Height,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        protected override bool ShowWithoutActivation { get { return false; } }
    }
}

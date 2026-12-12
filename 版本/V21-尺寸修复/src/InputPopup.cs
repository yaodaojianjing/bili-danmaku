using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BiliDanmaku
{
    /// <summary>
    /// 逐像素透明窗口里放不了真实控件，所以输入框做成一个独立小窗。
    /// 圆角、内边距、「发送」矩形由主窗通过 SetChrome 推过来，
    /// 提示文字「说点什么…」只由主窗在"没点开输入框"时画 —— 点开就消失。
    /// </summary>
    public class InputPopup : Form
    {
        static readonly Color FieldColor = Color.FromArgb(30, 33, 43);
        static readonly Color BorderColor = Color.FromArgb(60, 70, 76, 92);
        static readonly Color TextColor = Color.FromArgb(238, 240, 246);
        static readonly Color SendColor = Color.FromArgb(190, 196, 210);
        static readonly Color SendHotColor = Color.FromArgb(251, 240, 244);

        readonly TextBox box;
        Font font;
        bool sendHot;

        int padLeft;
        int radius = 10;
        float textTop;
        int textWidth;
        Rectangle sendRect;

        public event Action<string> Submitted;

        public InputPopup(Font f)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = FieldColor;
            TopMost = true;
            DoubleBuffered = true;
            Padding = new Padding(1);

            font = CopyFont(f);

            box = new TextBox();
            box.BorderStyle = BorderStyle.None;
            box.BackColor = FieldColor;
            box.ForeColor = TextColor;
            box.Font = CopyFont(f);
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

        /// <summary>主窗推过来的输入条几何（全部是像素，且都是相对小窗左上角）</summary>
        public void SetChrome(int pad, int cornerRadius, float textY, int width, Rectangle send)
        {
            padLeft = pad;
            radius = Math.Max(2, cornerRadius);
            textTop = textY;
            textWidth = width;
            sendRect = send;
            LayoutBox();
            ApplyRadiusRegion();
            Invalidate();
        }

        void LayoutBox()
        {
            if (box == null) return;
            int bh = Math.Min(Height, box.PreferredHeight);
            int bw = textWidth > 0 ? textWidth : Math.Max(40, Width - padLeft * 2 - sendRect.Width);
            box.SetBounds(padLeft, Math.Max(0, (int)Math.Round((Height - bh) / 2f)), Math.Max(20, bw), bh);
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

        /// <summary>主窗重建字体后同步字号（缩放时正文 8~16pt 会变）</summary>
        public void SetFont(Font f)
        {
            if (f == null || box == null) return;
            var old = font;
            font = CopyFont(f);
            if (old != null && old != font) old.Dispose();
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

        /// <summary>正文在输入框里的起始位置（相对小窗）：主窗按这个位置画提示文字，点开时不会跳</summary>
        public Point TextOrigin()
        {
            if (box == null) return Point.Empty;
            int th;
            using (var g = CreateGraphics())
                th = (int)Math.Ceiling(g.MeasureString("说点什么…", box.Font).Height);
            return new Point(box.Left + 2, box.Top + Math.Max(0, (box.Height - th) / 2));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBox();
            ApplyRadiusRegion();
            Invalidate();
        }

        void ApplyRadiusRegion()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            using (var path = Round(new Rectangle(0, 0, Width, Height), radius))
            {
                var old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = Math.Max(2, rad * 2);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 描边和主窗同一个颜色、同样的画法；路径内缩，避免 1px 线被窗口边界裁掉一半
            using (var path = Round(new Rectangle(0, 0, Width - 1, Height - 1), radius))
            using (var p = new Pen(BorderColor))
                g.DrawPath(p, path);

            if (font != null && sendRect.Width > 0)
            {
                var sz = TextRenderer.MeasureText("发送", font);
                TextRenderer.DrawText(g, "发送", font,
                    new Point(sendRect.X + (sendRect.Width - sz.Width) / 2,
                              sendRect.Y + (sendRect.Height - sz.Height) / 2),
                    sendHot ? SendHotColor : SendColor,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hot = sendRect.Contains(e.Location);
            if (hot != sendHot)
            {
                sendHot = hot;
                Cursor = hot ? Cursors.Hand : Cursors.IBeam;
                Invalidate();
            }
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

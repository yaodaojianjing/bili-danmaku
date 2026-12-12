using System;
using System.Drawing;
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
        public event Action<string> Submitted;

        public InputPopup(Font font)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.FromArgb(30, 33, 43);
            TopMost = true;
            DoubleBuffered = true;
            Padding = new Padding(1);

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
                    string t = box.Text.Trim();
                    box.Clear();
                    // 发完不关窗、不丢焦点，可以连着说第二句
                    if (t.Length > 0 && Submitted != null) Submitted(t);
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

        /// <summary>主窗重建字体后同步输入框字号（缩放时正文 8~16px 会变）</summary>
        public void SetFont(Font font)
        {
            if (font == null || box == null) return;
            var f = CopyFont(font);
            var old = box.Font;
            box.Font = f;
            if (old != null && old != f) old.Dispose();
            LayoutBox();
        }

        /// <summary>输入框自己留一份 Font：主窗重建字体会 Dispose 掉共用对象，共用会画不出来</summary>
        static Font CopyFont(Font font)
        {
            return new Font(font.FontFamily, font.Size, font.Style, GraphicsUnit.Point);
        }

        void LayoutBox()
        {
            if (box == null) return;
            box.SetBounds(12, (Height - box.PreferredHeight) / 2, Math.Max(40, Width - 24), box.PreferredHeight);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBox();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(Color.FromArgb(90, 251, 114, 153)))
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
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

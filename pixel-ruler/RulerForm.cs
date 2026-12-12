using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PixelRuler
{
    /// <summary>
    /// 逻辑像素标尺（初版）：
    /// 上边、左边各一条带刻度的标尺，单位是逻辑像素；
    /// 内容区列出写死字号的样张，用来判断"多大字看起来合适"。
    /// 窗口本身可拖动、四边四角可缩放，最小化/关闭用系统按钮。
    /// </summary>
    public class RulerForm : Form
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        const float SCALE_A = 160f, SCALE_B = 240f, SCALE_C = 340f, SCALE_D = 520f;
        const float SCALE_S1 = 1.35f, SCALE_S2 = 1.95f;

        static readonly int[] Sizes = { 8, 9, 10, 11, 12, 13, 14, 16, 18, 20, 24, 28 };

        static readonly Color Bg = Color.FromArgb(18, 20, 26);
        static readonly Color RulerBg = Color.FromArgb(28, 31, 40);
        static readonly Color Line = Color.FromArgb(64, 70, 86);
        static readonly Color Grid = Color.FromArgb(30, 34, 42);
        static readonly Color Fg = Color.FromArgb(232, 234, 240);
        static readonly Color Dim = Color.FromArgb(142, 148, 162);
        static readonly Color Accent = Color.FromArgb(251, 114, 153);

        static readonly float[] Marks = { SCALE_A, SCALE_B, SCALE_C, SCALE_D };
        static readonly string[] MarkNames = { "a", "b", "c", "d" };
        static readonly Color[] MarkColors =
        {
            Color.FromArgb(232, 96, 96),
            Color.FromArgb(240, 176, 70),
            Color.FromArgb(110, 200, 130),
            Color.FromArgb(110, 170, 235)
        };

        float s = 1f;
        int R;          // 标尺厚度（物理像素）

        public RulerForm()
        {
            Text = "逻辑像素标尺";
            BackColor = Bg;
            ForeColor = Fg;
            ClientSize = new Size(475, 675);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(240, 240);
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int on = 1; DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            if (s <= 0) s = 1f;
            R = (int)Math.Round(26 * s);
        }

        int P(float logical) { return (int)Math.Round(logical * s); }
        float LogicalW { get { return ClientSize.Width / s; } }
        float LogicalH { get { return ClientSize.Height / s; } }

        Rectangle ContentRect
        {
            get
            {
                return new Rectangle(R, R,
                    Math.Max(0, ClientSize.Width - R),
                    Math.Max(0, ClientSize.Height - R));
            }
        }

        static float ScaleFor(float w)
        {
            if (w <= SCALE_A) return 1f;
            if (w < SCALE_B) return 1f + (w - SCALE_A) / (SCALE_B - SCALE_A) * (SCALE_S1 - 1f);
            if (w <= SCALE_C) return SCALE_S1;
            if (w < SCALE_D) return SCALE_S1 + (w - SCALE_C) / (SCALE_D - SCALE_C) * (SCALE_S2 - SCALE_S1);
            return SCALE_S2;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.None;
            g.Clear(Bg);

            // 内容先画，再盖上两条标尺
            var clip = ContentRect;
            g.SetClip(clip);
            DrawGrid(g);
            DrawSamples(g);
            g.ResetClip();

            using (var b = new SolidBrush(RulerBg))
            {
                g.FillRectangle(b, 0, 0, ClientSize.Width, R);
                g.FillRectangle(b, 0, 0, R, ClientSize.Height);
            }

            DrawTopTicks(g);
            DrawLeftTicks(g);
            DrawBreakMarks(g);

            using (var p = new Pen(Line))
            {
                g.DrawLine(p, 0, R - 1, ClientSize.Width, R - 1);
                g.DrawLine(p, R - 1, 0, R - 1, ClientSize.Height);
            }
        }

        void DrawGrid(Graphics g)
        {
            using (var p = new Pen(Grid))
            {
                for (float x = 50; x < LogicalW; x += 50)
                {
                    int px = R + P(x);
                    if (px >= ClientSize.Width) break;
                    g.DrawLine(p, px, R, px, ClientSize.Height);
                }
                for (float y = 50; y < LogicalH; y += 50)
                {
                    int py = R + P(y);
                    if (py >= ClientSize.Height) break;
                    g.DrawLine(p, R, py, ClientSize.Width, py);
                }
            }
        }

        void DrawTopTicks(Graphics g)
        {
            using (var f = new Font("Microsoft YaHei UI", 7f))
            {
                for (float x = 0; x < LogicalW; x += 10)
                {
                    int px = R + P(x);
                    if (px >= ClientSize.Width) break;

                    bool major = x % 100f == 0;
                    bool mid = x % 50f == 0;
                    int len = major ? R - 4 : (mid ? R / 2 : R / 4);

                    using (var p = new Pen(major ? Fg : Dim))
                        g.DrawLine(p, px, R - 1, px, R - 1 - len);

                    if (major)
                        TextRenderer.DrawText(g, ((int)x).ToString(), f,
                            new Point(px + 2, 1), Fg,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }
        }

        void DrawLeftTicks(Graphics g)
        {
            using (var f = new Font("Microsoft YaHei UI", 7f))
            {
                for (float y = 0; y < LogicalH; y += 10)
                {
                    int py = R + P(y);
                    if (py >= ClientSize.Height) break;

                    bool major = y % 100f == 0;
                    bool mid = y % 50f == 0;
                    int len = major ? R - 4 : (mid ? R / 2 : R / 4);

                    using (var p = new Pen(major ? Fg : Dim))
                        g.DrawLine(p, R - 1, py, R - 1 - len, py);

                    if (major && y > 0)
                        TextRenderer.DrawText(g, ((int)y).ToString(), f,
                            new Point(2, py + 1), Fg,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }
        }

        void DrawBreakMarks(Graphics g)
        {
            using (var f = new Font("Microsoft YaHei UI", 7.5f, FontStyle.Bold))
            {
                for (int i = 0; i < Marks.Length; i++)
                {
                    int px = R + P(Marks[i]);
                    if (px >= ClientSize.Width) continue;
                    using (var p = new Pen(MarkColors[i], Math.Max(1f, s)))
                        g.DrawLine(p, px, 0, px, R - 1);
                    TextRenderer.DrawText(g, MarkNames[i], f,
                        new Point(px + P(2), R - P(16)), MarkColors[i],
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }
        }

        void DrawSamples(Graphics g)
        {
            int left = R + P(10);
            int top = R + P(8);

            float w = LogicalW;
            float k = ScaleFor(w);
            float basePt = 11f * k;

            using (var big = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold))
            using (var small = new Font("Microsoft YaHei UI", 8f))
            {
                TextRenderer.DrawText(g,
                    "客户区 " + (int)Math.Round(w) + " × " + (int)Math.Round(LogicalH) + " 逻辑像素",
                    big, new Point(left, top), Fg,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                top += TextRenderer.MeasureText("测", big).Height + P(2);

                TextRenderer.DrawText(g,
                    "物理 " + ClientSize.Width + " × " + ClientSize.Height +
                    "  ·  当前宽度倍率 " + k.ToString("0.00") +
                    "  ·  正文 " + basePt.ToString("0.0") + "pt",
                    small, new Point(left, top), Accent,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                top += TextRenderer.MeasureText("测", small).Height + P(4);

                TextRenderer.DrawText(g,
                    "标尺单位是逻辑像素；下面每组字号是写死的，不随窗口变化",
                    small, new Point(left, top), Dim,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                top += TextRenderer.MeasureText("测", small).Height + P(10);
            }

            using (var tag = new Font("Microsoft YaHei UI", 8f))
            {
                foreach (int pt in Sizes)
                {
                    using (var f = new Font("Microsoft YaHei UI", pt))
                    {
                        int h = TextRenderer.MeasureText("测Ag", f).Height;
                        if (top + h > ClientSize.Height) break;

                        TextRenderer.DrawText(g, pt + "pt", tag,
                            new Point(left, top + (h - P(14)) / 2), Dim,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        TextRenderer.DrawText(g, "弹幕文字样张 ABC abc 123", f,
                            new Point(left + P(44), top), Fg,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        top += h + P(7);
                    }
                }
            }
        }

        // 点窗口任意位置都能拖动：客户区一律当成标题栏；只有 a/b/c/d 标记留作点击
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) // WM_NCHITTEST
            {
                base.WndProc(ref m);
                if (m.Result.ToInt32() == 1) // HTCLIENT
                {
                    int lp = m.LParam.ToInt32();
                    var p = PointToClient(new Point(unchecked((short)(lp & 0xFFFF)),
                                                   unchecked((short)((lp >> 16) & 0xFFFF))));
                    if (!OnBreakMark(p)) m.Result = (IntPtr)2; // HTCAPTION
                }
                return;
            }

            if (m.Msg == 0xA3) return;   // 双击客户区不要最大化

            base.WndProc(ref m);
        }

        bool OnBreakMark(Point p)
        {
            if (p.Y > R || p.X < R) return false;
            for (int i = 0; i < Marks.Length; i++)
                if (Math.Abs(p.X - (R + P(Marks[i]))) <= P(8)) return true;
            return false;
        }
        // 点顶部标尺上的 a/b/c/d 直接把窗口宽度跳到那个逻辑像素
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Y > R || e.X < R) return;
            for (int i = 0; i < Marks.Length; i++)
            {
                int px = R + P(Marks[i]);
                if (Math.Abs(e.X - px) <= P(8))
                {
                    ClientSize = new Size(px, ClientSize.Height);
                    Invalidate();
                    return;
                }
            }
        }

        [STAThread]
        static void Main()
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new RulerForm());
        }
    }
}

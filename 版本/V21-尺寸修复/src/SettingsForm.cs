using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BiliDanmaku
{
    public class SettingsForm : Form
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        readonly AppConfig cfg;
        readonly int sampleW;          // 用来算预览的窗口宽度（逻辑像素）
        TextBox room;
        TrackBar opacity;
        Label opacityVal, preview;
        CheckBox topMost, avatars, medals, startup, enterCB, giftCB, guardCB, superCB;
        NumericUpDown numA, numB, numC, numD, numS1, numS2, numF0, numF1, numF2;

        public SettingsForm(AppConfig config) : this(config, 380) { }

        public SettingsForm(AppConfig config, int currentWidth)
        {
            cfg = config;
            sampleW = currentWidth > 0 ? currentWidth : 380;
            Text = "弹幕浮窗 · 设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(430, 636);
            BackColor = Color.FromArgb(24, 26, 33);
            ForeColor = Color.FromArgb(232, 234, 240);
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);

            int y = 14;
            AddLabel("直播间房间号", 18, y, 200, Color.FromArgb(150, 156, 170)); y += 22;
            room = new TextBox();
            room.SetBounds(18, y, 270, 26);
            room.BorderStyle = BorderStyle.FixedSingle;
            room.BackColor = Color.FromArgb(32, 35, 44);
            room.ForeColor = Color.FromArgb(232, 234, 240);
            room.Text = cfg.RoomId > 0 ? cfg.RoomId.ToString() : "";
            Controls.Add(room);
            y += 30;
            AddLabel("就是直播间地址后面的那串数字", 18, y, 380, Color.FromArgb(120, 126, 140)); y += 30;

            AddLabel("背景不透明度（文字不受影响）", 18, y, 300, Color.FromArgb(150, 156, 170)); y += 22;
            opacity = new TrackBar();
            opacity.SetBounds(12, y, 300, 30);
            opacity.Minimum = 25;
            opacity.Maximum = 100;
            opacity.TickFrequency = 25;
            opacity.Value = Math.Max(25, Math.Min(100, cfg.Opacity));
            opacity.ValueChanged += delegate { opacityVal.Text = opacity.Value + "%"; };
            Controls.Add(opacity);
            opacityVal = new Label();
            opacityVal.SetBounds(322, y + 4, 60, 22);
            opacityVal.ForeColor = Color.FromArgb(232, 234, 240);
            opacityVal.Text = opacity.Value + "%";
            Controls.Add(opacityVal);
            // 滑条本身高度比可见刻度高，得多留出间距，否则会压住下面的复选框
            y += 42;

            topMost = AddCheck("窗口始终置顶", 18, y, cfg.TopMost); y += 28;
            avatars = AddCheck("顶部显示发言者头像", 18, y, cfg.ShowAvatars); y += 28;
            medals = AddCheck("名字前显示粉丝牌", 18, y, cfg.ShowMedals); y += 28;
            startup = AddCheck("开机自动启动", 18, y, cfg.StartWithWindows); y += 32;

            AddLabel("显示哪些消息（关掉就不再进列表）", 18, y, 380, Color.FromArgb(150, 156, 170)); y += 22;
            enterCB = AddCheck("观众进入 / 关注", 18, y, cfg.ShowEnter);
            giftCB = AddCheck("礼物", 226, y, cfg.ShowGift); y += 26;
            guardCB = AddCheck("舰长 / 提督 / 总督", 18, y, cfg.ShowGuard);
            superCB = AddCheck("醒目留言 SC", 226, y, cfg.ShowSuper); y += 32;

            // ---- 缩放与字号 ----
            AddLabel("缩放与字号（改完点确定立即生效）", 18, y, 380, Color.FromArgb(150, 156, 170)); y += 22;

            AddNum("a", 18, 38, y, cfg.ScaleA, 120, 4000, 10, 0, out numA);
            AddNum("b", 114, 134, y, cfg.ScaleB, 120, 4000, 10, 0, out numB);
            AddNum("c", 210, 230, y, cfg.ScaleC, 120, 4000, 10, 0, out numC);
            AddNum("d", 306, 326, y, cfg.ScaleD, 120, 8000, 10, 0, out numD);
            y += 30;

            AddNum("倍率 S1", 18, 84, y, cfg.ScaleS1, 1.02m, 4m, 0.05m, 2, out numS1);
            AddNum("倍率 S2", 176, 242, y, cfg.ScaleS2, 1.02m, 4m, 0.05m, 2, out numS2);
            y += 30;

            AddNum("字号 F0", 18, 84, y, cfg.FontP0, 4m, 40m, 0.5m, 1, out numF0);
            AddNum("字号 F1", 160, 226, y, cfg.FontP1, 4m, 40m, 0.5m, 1, out numF1);
            AddNum("字号 F2", 302, 368, y, cfg.FontP2, 4m, 40m, 0.5m, 1, out numF2);
            y += 32;

            var reset1 = new Button();
            reset1.Text = "恢复默认临界值";
            reset1.SetBounds(18, y, 150, 26);
            reset1.Click += delegate
            {
                numA.Value = AppConfig.DefA; numB.Value = AppConfig.DefB;
                numC.Value = AppConfig.DefC; numD.Value = AppConfig.DefD;
                numS1.Value = (decimal)AppConfig.DefS1; numS2.Value = (decimal)AppConfig.DefS2;
                UpdatePreview();
            };
            Controls.Add(reset1);

            var reset2 = new Button();
            reset2.Text = "恢复默认字号";
            reset2.SetBounds(178, y, 150, 26);
            reset2.Click += delegate
            {
                numF0.Value = (decimal)AppConfig.DefF0;
                numF1.Value = (decimal)AppConfig.DefF1;
                numF2.Value = (decimal)AppConfig.DefF2;
                UpdatePreview();
            };
            Controls.Add(reset2);
            y += 34;

            preview = new Label();
            preview.SetBounds(18, y, 396, 20);
            preview.ForeColor = Color.FromArgb(120, 126, 140);
            Controls.Add(preview);
            foreach (var n in new[] { numA, numB, numC, numD, numS1, numS2, numF0, numF1, numF2 })
                n.ValueChanged += delegate { UpdatePreview(); };
            UpdatePreview();
            y += 30;

            var loginState = new Label();
            loginState.SetBounds(18, y + 4, 240, 24);
            loginState.ForeColor = Color.FromArgb(150, 156, 170);
            Controls.Add(loginState);

            var loginBtn = new Button();
            loginBtn.SetBounds(270, y, 120, 28);
            Controls.Add(loginBtn);

            Action refreshLogin = delegate
            {
                bool logged = cfg.BiliJct.Length > 0;
                loginState.Text = logged
                    ? (cfg.Uname.Length > 0 ? "已登录：" + cfg.Uname : "已登录")
                    : "未登录（只能看，不能发言）";
                loginBtn.Text = logged ? "退出登录" : "扫码登录";
            };
            refreshLogin();

            loginBtn.Click += delegate
            {
                if (cfg.BiliJct.Length > 0)
                {
                    cfg.SessData = ""; cfg.BiliJct = ""; cfg.Uname = ""; cfg.Uid = 0;
                    AppConfigStatic.Jct = "";
                    Net.Cookie = "";
                    cfg.Save();
                    refreshLogin();
                    return;
                }
                using (var lf = new LoginForm(cfg))
                {
                    if (lf.ShowDialog(this) == DialogResult.OK) refreshLogin();
                }
            };

            int by = ClientSize.Height - 44;
            var ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(226, by, 80, 30);
            ok.DialogResult = DialogResult.OK;
            ok.Click += delegate { TryAccept(); };
            Controls.Add(ok);

            var cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(312, by, 80, 30);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        void AddNum(string label, int labelX, int boxX, int y, double value, decimal min, decimal max,
                    decimal step, int decimals, out NumericUpDown box)
        {
            var l = new Label();
            l.Text = label;
            l.SetBounds(labelX, y + 4, boxX - labelX - 4, 20);
            l.ForeColor = Color.FromArgb(150, 156, 170);
            Controls.Add(l);

            box = new NumericUpDown();
            box.SetBounds(boxX, y, 64, 24);
            box.Minimum = min;
            box.Maximum = max;
            box.Increment = step;
            box.DecimalPlaces = decimals;
            box.Value = Math.Min(max, Math.Max(min, (decimal)value));
            box.BackColor = Color.FromArgb(32, 35, 44);
            box.ForeColor = Color.FromArgb(232, 234, 240);
            box.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(box);
        }

        void UpdatePreview()
        {
            double a = (double)numA.Value, b = (double)numB.Value;
            double c = (double)numC.Value, d = (double)numD.Value;
            double s1 = (double)numS1.Value, s2 = (double)numS2.Value;
            double f0 = (double)numF0.Value, f1 = (double)numF1.Value, f2 = (double)numF2.Value;

            double u;
            double w = sampleW;
            if (w <= a) u = 1;
            else if (w < b) u = b > a ? 1 + (w - a) / (b - a) * (s1 - 1) : 1;
            else if (w <= c) u = s1;
            else if (w < d) u = d > c ? s1 + (w - c) / (d - c) * (s2 - s1) : s2;
            else u = s2;

            double pt;
            if (u <= 1) pt = f0;
            else if (u <= s1) pt = s1 > 1 ? f0 + (u - 1) / (s1 - 1) * (f1 - f0) : f1;
            else if (u <= s2) pt = s2 > s1 ? f1 + (u - s1) / (s2 - s1) * (f2 - f1) : f2;
            else pt = f2;

            preview.Text = string.Format("当前窗口 {0} 宽 → 倍率 {1:0.00}，正文 {2:0.0} pt（约 {3:0.0} 物理像素）",
                sampleW, u, pt, pt * 1.25 * 4 / 3);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int on = 1;
                DwmSetWindowAttribute(Handle, 20, ref on, 4); // 深色标题栏
            }
            catch { }
        }

        void AddLabel(string text, int x, int y, int w, Color c)
        {
            var l = new Label();
            l.Text = text;
            l.SetBounds(x, y, w, 20);
            l.ForeColor = c;
            Controls.Add(l);
        }

        CheckBox AddCheck(string text, int x, int y, bool value)
        {
            var c = new CheckBox();
            c.Text = text;
            c.SetBounds(x, y, 200, 24);   // 窄一点，否则左列会盖住右列
            c.ForeColor = Color.FromArgb(232, 234, 240);
            c.Checked = value;
            Controls.Add(c);
            return c;
        }

        void TryAccept()
        {
            long id;
            if (!long.TryParse(room.Text.Trim(), out id) || id <= 0)
            {
                MessageBox.Show(this, "房间号只能是数字。", "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }

            int a = (int)numA.Value, b = (int)numB.Value, c = (int)numC.Value, d = (int)numD.Value;
            double s1 = (double)numS1.Value, s2 = (double)numS2.Value;
            double f0 = (double)numF0.Value, f1 = (double)numF1.Value, f2 = (double)numF2.Value;

            if (!(a >= 120 && b - a >= 20 && c - b >= 20 && d - c >= 20))
            {
                MessageBox.Show(this, "临界值要满足 a < b < c < d，且相邻至少差 20。", "设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }
            if (!(s1 >= 1.02 && s2 - s1 >= 0.05 && s2 <= 4.0))
            {
                MessageBox.Show(this, "倍率要满足 1.02 ≤ S1 < S2 ≤ 4.00，且至少差 0.05。", "设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }
            if (!(f0 >= 4 && f1 - f0 >= 0.5 && f2 - f1 >= 0.5 && f2 <= 40))
            {
                MessageBox.Show(this, "字号要满足 F0 < F1 < F2，相邻至少差 0.5pt，范围 4–40pt。", "设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }

            if (id != cfg.RoomId)
            {
                Cursor = Cursors.WaitCursor;
                Wbi.Prepare();
                var info = BiliApi.GetRoom(id);
                Cursor = Cursors.Default;
                if (info == null)
                {
                    MessageBox.Show(this, "没找到这个直播间，检查一下号码。", "设置",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    DialogResult = DialogResult.None;
                    return;
                }
                cfg.RoomId = info.RoomId;
            }

            cfg.Opacity = opacity.Value;
            cfg.TopMost = topMost.Checked;
            cfg.ShowAvatars = avatars.Checked;
            cfg.ShowMedals = medals.Checked;
            cfg.StartWithWindows = startup.Checked;
            cfg.ShowEnter = enterCB.Checked;
            cfg.ShowGift = giftCB.Checked;
            cfg.ShowGuard = guardCB.Checked;
            cfg.ShowSuper = superCB.Checked;
            cfg.ScaleA = a; cfg.ScaleB = b; cfg.ScaleC = c; cfg.ScaleD = d;
            cfg.ScaleS1 = s1; cfg.ScaleS2 = s2;
            cfg.FontP0 = f0; cfg.FontP1 = f1; cfg.FontP2 = f2;
            cfg.ApplyStartup();
            cfg.Save();
        }
    }
}

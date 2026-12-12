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
        TextBox room;
        TrackBar opacity;
        Label opacityVal;
        CheckBox topMost, avatars, medals, startup;

        public SettingsForm(AppConfig config)
        {
            cfg = config;
            Text = "弹幕浮窗 · 设置";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(410, 436);
            BackColor = Color.FromArgb(24, 26, 33);
            ForeColor = Color.FromArgb(232, 234, 240);
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);

            int y = 16;
            AddLabel("直播间房间号", 18, y, 200, Color.FromArgb(150, 156, 170)); y += 22;
            room = new TextBox();
            room.SetBounds(18, y, 270, 26);
            room.BorderStyle = BorderStyle.FixedSingle;
            room.BackColor = Color.FromArgb(32, 35, 44);
            room.ForeColor = Color.FromArgb(232, 234, 240);
            room.Text = cfg.RoomId > 0 ? cfg.RoomId.ToString() : "";
            Controls.Add(room);
            y += 30;
            AddLabel("就是直播间地址后面的那串数字",
                18, y, 380, Color.FromArgb(120, 126, 140)); y += 32;

            AddLabel("背景不透明度（文字不受影响）", 18, y, 300, Color.FromArgb(150, 156, 170)); y += 24;
            opacity = new TrackBar();
            opacity.SetBounds(12, y, 300, 40);
            opacity.Minimum = 25;
            opacity.Maximum = 100;
            opacity.TickFrequency = 25;
            opacity.Value = Math.Max(25, Math.Min(100, cfg.Opacity));
            opacity.ValueChanged += delegate { opacityVal.Text = opacity.Value + "%"; };
            Controls.Add(opacity);
            opacityVal = new Label();
            opacityVal.SetBounds(322, y + 8, 60, 22);
            opacityVal.ForeColor = Color.FromArgb(232, 234, 240);
            opacityVal.Text = opacity.Value + "%";
            Controls.Add(opacityVal);
            y += 48;

            topMost = AddCheck("窗口始终置顶", 18, y, cfg.TopMost); y += 30;
            avatars = AddCheck("顶部显示发言者头像", 18, y, cfg.ShowAvatars); y += 30;
            medals = AddCheck("名字前显示粉丝牌", 18, y, cfg.ShowMedals); y += 30;
            startup = AddCheck("开机自动启动", 18, y, cfg.StartWithWindows); y += 38;

            var loginState = new Label();
            loginState.SetBounds(18, y, 240, 24);
            loginState.ForeColor = Color.FromArgb(150, 156, 170);
            Controls.Add(loginState);

            var loginBtn = new Button();
            loginBtn.SetBounds(270, y - 2, 100, 28);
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

            var ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(226, 390, 80, 30);
            ok.DialogResult = DialogResult.OK;
            ok.Click += delegate { TryAccept(); };
            Controls.Add(ok);

            var cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(312, 390, 80, 30);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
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
            c.SetBounds(x, y, 320, 24);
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
            cfg.ApplyStartup();
            cfg.Save();
        }
    }
}

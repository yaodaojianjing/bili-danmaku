using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;

namespace BiliDanmaku
{
    public class LoginForm : Form
    {
        readonly AppConfig cfg;
        PictureBox pic;
        Label status;
        Button refresh;
        System.Windows.Forms.Timer timer;
        QrLoginSession session;
        volatile bool polling;
        int lastState = -1;

        public LoginForm(AppConfig config)
        {
            cfg = config;
            Text = "登录 B 站";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            ClientSize = new Size(320, 430);
            BackColor = Color.FromArgb(24, 26, 33);
            ForeColor = Color.FromArgb(232, 234, 240);
            Font = new Font("Microsoft YaHei UI", 9f);

            var tip = new Label();
            tip.Text = "用手机 B 站 App 扫一扫";
            tip.SetBounds(20, 14, 280, 22);
            tip.TextAlign = ContentAlignment.MiddleCenter;
            tip.ForeColor = Color.FromArgb(232, 234, 240);
            Controls.Add(tip);

            pic = new PictureBox();
            pic.SetBounds(30, 42, 260, 260);
            pic.BackColor = Color.White;
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            Controls.Add(pic);

            status = new Label();
            status.SetBounds(20, 310, 280, 40);
            status.TextAlign = ContentAlignment.MiddleCenter;
            status.ForeColor = Color.FromArgb(150, 156, 170);
            status.Text = "正在获取二维码…";
            Controls.Add(status);

            refresh = new Button();
            refresh.Text = "刷新二维码";
            refresh.SetBounds(40, 366, 110, 32);
            refresh.Click += delegate { LoadQr(); };
            Controls.Add(refresh);

            var close = new Button();
            close.Text = "关闭";
            close.SetBounds(170, 366, 110, 32);
            close.DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            CancelButton = close;

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1500;
            timer.Tick += delegate { PollOnce(); };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LoadQr();
        }

        void LoadQr()
        {
            timer.Stop();
            status.Text = "正在获取二维码…";
            pic.Image = null;
            session = null;

            ThreadPool.QueueUserWorkItem(delegate
            {
                var s = BiliLogin.Generate();
                Post(delegate
                {
                    if (s == null)
                    {
                        status.Text = "获取二维码失败，检查网络后点刷新";
                        return;
                    }
                    session = s;
                    try { pic.Image = MakeQr(s.Url); }
                    catch (Exception ex) { Log.Write(ex); status.Text = "二维码生成失败"; return; }
                    status.Text = "请用手机 B 站 App 扫描二维码";
                    lastState = -1;
                    timer.Start();
                });
            });
        }

        void PollOnce()
        {
            if (session == null || polling) return;
            polling = true;
            string key = session.Key;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string sess, jct;
                long uid;
                int r = BiliLogin.Poll(key, out sess, out jct, out uid);
                polling = false;
                Post(delegate { OnPollResult(r, sess, jct, uid); });
            });
        }

        void OnPollResult(int r, string sess, string jct, long uid)
        {
            if (IsDisposed) return;

            if (r == 0)
            {
                timer.Stop();
                Log.Write("扫码成功 sess=" + sess.Length + " jct=" + jct.Length + " uid=" + uid);
                if (jct.Length == 0 || sess.Length == 0)
                {
                    status.Text = "登录信息不完整，点下面刷新重试";
                    return;
                }
                status.Text = "登录成功，正在读取昵称…";
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Net.Cookie = "SESSDATA=" + sess + "; bili_jct=" + jct + "; DedeUserID=" + uid;
                    Net.Uid = uid;
                    string uname = BiliLogin.FetchUname(uid);
                    Post(delegate
                    {
                        cfg.SessData = sess;
                        cfg.BiliJct = jct;
                        cfg.Uid = uid;
                        cfg.Uname = uname;
                        cfg.Save();
                        AppConfigStatic.Jct = jct;
                        Log.Write("登录成功 uid=" + uid + " uname=" + uname);
                        DialogResult = DialogResult.OK;
                        Close();
                    });
                });
                return;
            }

            if (r == 1)
            {
                if (lastState != 1) { status.Text = "等待扫码…"; lastState = 1; }
            }
            else if (r == 2)
            {
                if (lastState != 2) { status.Text = "已扫码，请在手机上点「确认登录」"; lastState = 2; }
            }
            else if (r == 3)
            {
                timer.Stop();
                status.Text = "二维码已过期，点下面刷新";
            }
            else
            {
                if (lastState != -1) { status.Text = "网络异常，正在重试…"; lastState = -1; }
            }
        }

        void Post(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch { }
        }

        static Bitmap MakeQr(string text)
        {
            bool[,] m = QrCode.Encode(text);
            int n = m.GetLength(0);
            int quiet = 4;
            int total = n + quiet * 2;
            int scale = Math.Max(2, 260 / total);
            int px = total * scale;

            var bmp = new Bitmap(px, px, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.SmoothingMode = SmoothingMode.None;
                using (var b = new SolidBrush(Color.Black))
                {
                    for (int y = 0; y < n; y++)
                        for (int x = 0; x < n; x++)
                            if (m[y, x])
                                g.FillRectangle(b, (x + quiet) * scale, (y + quiet) * scale, scale, scale);
                }
            }
            return bmp;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            timer.Dispose();
            if (pic.Image != null) { pic.Image.Dispose(); pic.Image = null; }
            base.OnFormClosed(e);
        }
    }
}

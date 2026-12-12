using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Threading;
using System.Windows.Forms;

namespace BiliDanmaku
{
    public class OverlayForm : SurfaceForm
    {
        const int MaxFaces = 6;
        const int MaxMessages = 400;
        const int PresentWindowSeconds = 300;

        readonly AppConfig cfg;
        readonly AvatarCache avatars = new AvatarCache();
        DanmuClient client;

        float s = 1f;
        float uiScale = 1f;
        Font fName, fText, fBig, fSmall, fBody;   // fBody = 弹幕正文（加粗），fText = 界面文字
        int fontStamp = 1;
        int pad, padR, headerH, footerH, msgGap;   // pad = 左/上下内边距，padR = 右边距（单独可调）

        readonly List<Danmaku> msgs = new List<Danmaku>();
        readonly Queue<Danmaku> inbox = new Queue<Danmaku>();
        readonly object sync = new object();
        readonly Dictionary<long, DateTime> active = new Dictionary<long, DateTime>();
        readonly List<Danmaku> faces = new List<Danmaku>();
        readonly Dictionary<long, DateTime> enterSeen = new Dictionary<long, DateTime>();   // 入场去重：60 秒/人

        long watched;
        long popularity;
        int present;
        int conn;
        string connText = "连接中";
        string toast = "";
        DateTime toastAt = DateTime.MinValue;
        string lastSentText = "";
        string roomTitle = "";
        DateTime lastSentAt = DateTime.MinValue;

        System.Windows.Forms.Timer ui;
        System.Windows.Forms.Timer saveTimer;
        System.Windows.Forms.Timer settle;
        System.Windows.Forms.Timer zk;
        DateTime lastResize = DateTime.MinValue;
        NotifyIcon tray;
        InputPopup popup;

        readonly Rectangle[] btn = new Rectangle[4];
        int hoverBtn = -1;
        Rectangle inputRect;

        float scrollPx;             // 当前渲染用的上翻像素（0 = 跟随最新）
        float scrollTarget;         // 滚轮要滚到的目标值
        float animFrom;             // 本次动画的起点位置
        int animStart;              // 本次动画开始的 TickCount
        const float AnimMs = 200f;  // 一格滚动的动画时长（毫秒）
        bool scrolling;             // 正在做滚动动画
        float contentH;             // 弹幕总高度（限制上翻范围）
        int knownCount = -1;        // 上一帧已知的条数，用来给新弹幕补高度
        float lineH = 16f;          // 一行正文的高度，滚轮步长按它算

        static readonly Color BgColor = Color.FromArgb(16, 18, 24);
        static readonly Color LineColor = Color.FromArgb(46, 50, 62);
        static readonly Color TextColor = Color.FromArgb(238, 240, 246);
        static readonly Color DimColor = Color.FromArgb(158, 164, 178);
        static readonly Color Accent = Color.FromArgb(251, 114, 153);
        static readonly Color FieldColor = Color.FromArgb(30, 33, 43);

        static readonly StringFormat NoWrap = CreateFormat();
        static readonly StringFormat WrapFmt = CreateWrapFormat();
        static StringFormat CreateWrapFormat()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.NoClip;
            return f;
        }
        static StringFormat CreateFormat()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
            return f;
        }

        public OverlayForm(AppConfig config)
        {
            cfg = config;
            Text = "弹幕浮窗";
            TopMost = config.TopMost;
            KeyPreview = true;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            if (s <= 0) s = 1f;

            uiScale = 1f;
            LayoutMetrics();
            BuildFonts();
            ApplyMinimumSize();

            int w = cfg.W > 0 ? Px(cfg.W) : Px(380);
            int h = cfg.H > 0 ? Px(cfg.H) : Px(560);
            ClientSize = new Size(w, h);

            var wa = Screen.PrimaryScreen.WorkingArea;
            h = Math.Min(h, wa.Height - S(24));
            if (h != ClientSize.Height) ClientSize = new Size(w, h);
            int x = cfg.X >= 0 ? S(cfg.X) : wa.Right - w - S(16);
            int y = cfg.Y >= 0 ? S(cfg.Y) : wa.Top + (wa.Height - h) / 2;
            Location = new Point(Math.Max(wa.Left, Math.Min(x, wa.Right - w)),
                                 Math.Max(wa.Top, Math.Min(y, wa.Bottom - h)));

            UpdateUiScale();   // 按初始宽度算一遍倍率

            AppConfigStatic.Jct = cfg.BiliJct;
            Net.Uid = cfg.Uid;
            if (cfg.SessData.Length > 0)
                Net.Cookie = "SESSDATA=" + cfg.SessData + "; bili_jct=" + cfg.BiliJct +
                             (cfg.Uid > 0 ? "; DedeUserID=" + cfg.Uid : "");

            LayoutButtons();
            BuildTray();

            avatars.Updated += delegate { Post(delegate { DisposeRings(); InvalidateSurface(); }); };

            popup = new InputPopup(fText);
            popup.Submitted += delegate(string text) { OnSubmit(text); };
            popup.VisibleChanged += delegate { InvalidateSurface(); };   // 提示文字随开关切换
            PushSkin();      // 先按当前输入条摆好，主窗的占位文字才能和小窗对齐

            ui = new System.Windows.Forms.Timer();
            ui.Interval = 16;
            ui.Tick += delegate { Pump(); AnimateScroll(); Tick(); };
            ui.Start();

            // 自测入口：启动 1.2 秒后自动执行一次 /测试1（值为 2 时执行 /测试2），方便脚本化验证
            string testCmd = Environment.GetEnvironmentVariable("BILIDANMAKU_TEST_CMD");
            if (testCmd == "1" || testCmd == "2")
            {
                var tc = new System.Windows.Forms.Timer();
                tc.Interval = 1200;
                tc.Tick += delegate { tc.Stop(); tc.Dispose(); OnSubmit(testCmd == "2" ? "/测试2" : "/测试1"); };
                tc.Start();
            }

            saveTimer = new System.Windows.Forms.Timer();
            saveTimer.Interval = 700;
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveState(); };

            settle = new System.Windows.Forms.Timer();
            settle.Interval = 180;
            settle.Tick += delegate { settle.Stop(); Settle(); };

            StartClient();
            Log.Write("窗口就绪 " + Width + "x" + Height);
            StartSizeGuard();

            if (Environment.GetEnvironmentVariable("BILIDANMAKU_TOAST") == "1")
                ShowToast("已复制直播间标题和地址");

            // 顺手把 buvid 拿下来，发弹幕时要带
            ThreadPool.QueueUserWorkItem(delegate { try { Wbi.Prepare(); } catch { } });

            if (Environment.GetEnvironmentVariable("BILIDANMAKU_DEMO") == "1") StartDemo();
        }

        // 界面自测用：注入假弹幕，方便在没人开播时验证排版
        void StartDemo()
        {
            conn = 1; connText = "已连接（演示）"; watched = 27; popularity = 1324;

            var samples = new string[]
            {
                "主播这波操作太秀了|小明同学|3",
                "晚上好呀|隔壁老王|12",
                "这个皮肤是氪了多少抽到的？|抽卡破产|0",
                "哈哈哈哈哈哈笑死我了朋友们这也能打？|笑不活了|0",
                "1|000|0",
                "今天播到几点？|夜猫子|7",
                "刚才那下是不是卡了，画面顿了一下|细节帝|0",
                "关注了，明天还来|新粉丝|0",
                "This is a long English sentence to test word wrapping behaviour in the overlay|EnglishUser|0",
                "背景音乐叫什么名字啊好想知道求歌名|音乐控|21",
            };
            int i = 0;
            var t = new System.Windows.Forms.Timer();
            t.Interval = 900;
            t.Tick += delegate
            {
                var parts = samples[i % samples.Length].Split('|');
                var d = new Danmaku();
                d.Text = parts[0];
                d.Name = parts[1];
                d.Uid = 1000 + (i % samples.Length);
                d.MedalName = parts[2] == "0" ? "" : "老粉";
                d.MedalLevel = parts[2] == "0" ? 0 : int.Parse(parts[2]);
                d.NameColor = i % 3 == 0 ? Color.FromArgb(0x8F, 0xD3, 0xFF) : Color.FromArgb(0xFF, 0xC1, 0x6B);
                i++;
                lock (sync) inbox.Enqueue(d);
            };
            t.Start();
        }

        void BuildFonts()
        {
            // 字号按临界值 8/12/16 pt 插值，直接就是 Font 认的单位，不用再换算
            // （离屏面跟系统 DPI 走，125% 下 16pt 会画成约 26.7 物理像素）
            float size = FontPtForUi(uiScale);
            if (fName != null) fName.Dispose();
            if (fText != null) fText.Dispose();
            if (fBody != null) fBody.Dispose();
            if (fBig != null) fBig.Dispose();
            if (fSmall != null) fSmall.Dispose();
            fName = new Font("Microsoft YaHei UI", size, FontStyle.Bold);
            fText = new Font("Microsoft YaHei UI", size, FontStyle.Regular);
            fBody = new Font("Microsoft YaHei UI", size, FontStyle.Bold);
            fBig = new Font("Microsoft YaHei UI", size * 1.45f, FontStyle.Bold);
            // 下限跟着正文字号走，否则小窗口下小字反而比正文还大
            fSmall = new Font("Microsoft YaHei UI", Math.Max(4.5f, size * 0.72f), FontStyle.Regular);
            fontStamp++;
            if (popup != null) popup.SetFont(fText);
        }

        int S(int v) { return (int)Math.Round(v * s * uiScale); }
        int S(float v) { return (int)Math.Round(v * s * uiScale); }

        // 窗口宽度 → UI 倍率（分段线性）
        //   ≤a      : 1.00（窗口已到最小宽度）
        //   a~b     : 1.00 → S1
        //   b~c     : 保持不变
        //   c~d     : S1 → S2
        //   ≥d      : S2
        // 这几个值都可以在设置里改（改完立即生效），所以是字段而不是常量
        float UI_A = 160f, UI_B = 240f, UI_C = 340f, UI_D = 520f;
        float UI_S1 = 1.35f, UI_S2 = 1.95f;

        // 正文字号（pt，直接给 Font 用）：临界处分别落到 F0 / F1 / F2
        float UI_F0 = 8f, UI_F1 = 12f, UI_F2 = 16f;

        /// <summary>从配置读缩放参数（启动时和"设置确定"后各调用一次）</summary>
        void LoadScaleFromCfg()
        {
            UI_A = cfg.ScaleA;
            UI_B = cfg.ScaleB;
            UI_C = cfg.ScaleC;
            UI_D = cfg.ScaleD;
            UI_S1 = (float)cfg.ScaleS1;
            UI_S2 = (float)cfg.ScaleS2;
            UI_F0 = (float)cfg.FontP0;
            UI_F1 = (float)cfg.FontP1;
            UI_F2 = (float)cfg.FontP2;
        }

        /// <summary>逻辑像素 → 物理像素，只乘 DPI，不乘 UI 倍率（窗口尺寸必须用它）</summary>
        int Px(int v) { return (int)Math.Round(v * s); }

        float FontPtForUi(float u)
        {
            if (u <= 1f) return UI_F0;
            if (u <= UI_S1) return UI_F0 + (u - 1f) / (UI_S1 - 1f) * (UI_F1 - UI_F0);
            if (u <= UI_S2) return UI_F1 + (u - UI_S1) / (UI_S2 - UI_S1) * (UI_F2 - UI_F1);
            return UI_F2;
        }

        float UiForWidth(float w)
        {
            float v;
            if (w <= UI_A) v = 1f;
            else if (w < UI_B) v = 1f + (w - UI_A) / (UI_B - UI_A) * (UI_S1 - 1f);
            else if (w <= UI_C) v = UI_S1;
            else if (w < UI_D) v = UI_S1 + (w - UI_C) / (UI_D - UI_C) * (UI_S2 - UI_S1);
            else v = UI_S2;
            // 量化成 5% 一档，免得拖动时每个像素都重建字体
            return (float)Math.Round(v / 0.05f) * 0.05f;
        }

        void LayoutMetrics()
        {
            pad = S(12);
            padR = (int)Math.Round(8 * s);   // 右边距固定 8 逻辑像素，给弹幕多让出几个像素
            headerH = S(50);    // 原来是 62：两行内容贴紧，把高度让给弹幕
            footerH = S(38);    // 原来是 48
            msgGap = S(5);
        }

        void ApplyMinimumSize()
        {
            int minW = (int)Math.Round(UI_A * s);          // 宽度最小就是 a
            int minH = Math.Max((int)Math.Round(100 * s), headerH + footerH + S(14));
            MinimumSize = new Size(minW, minH);
        }

        /// <summary>宽度变了就重算 UI 倍率；跨过一档才真正重排，避免拖动卡顿</summary>
        void UpdateUiScale()
        {
            if (s <= 0) return;
            float target = UiForWidth(Width / s);
            if (Math.Abs(target - uiScale) < 0.001f) return;

            uiScale = target;
            LayoutMetrics();
            BuildFonts();
            lock (sync) ReleaseAll();
            bgStamp = -1;
            LayoutButtons();
            ApplyMinimumSize();
            InvalidateSurface();
        }

        // 圆角随窗口大小走，拉大后不会显得"角变尖"
        int CornerRadius()
        {
            int min = Math.Min(Width, Height);
            int r = (int)Math.Round(min * 0.016f);
            return Math.Max(S(8), Math.Min(S(16), r));
        }
        float SF(float v) { return v * s * uiScale; }

        void LayoutButtons()
        {
            // 窄窗口时按钮整体缩小，否则 4 个按钮会把头部占满
            bool narrow = Width < S(260);
            int size = narrow ? S(16) : S(22);
            int gap = narrow ? S(3) : S(8);
            int right = Width - S(10), top = narrow ? S(5) : S(8);
            btn[3] = new Rectangle(right - size, top, size, size);              // 关闭
            btn[2] = new Rectangle(right - size * 2 - gap, top, size, size);     // 最小化
            btn[1] = new Rectangle(right - size * 3 - gap * 2, top, size, size); // 设置
            btn[0] = new Rectangle(right - size * 4 - gap * 3, top, size, size); // 分享

            inputRect = new Rectangle(pad, Height - footerH + S(6), Width - pad * 2, S(26));
        }

        // ---------------- 数据 ----------------

        void StartClient()
        {
            if (client != null) { try { client.Dispose(); } catch { } }
            lock (sync)
            {
                ReleaseAll();
                msgs.Clear(); inbox.Clear(); active.Clear(); faces.Clear();
            }
            watched = 0; present = 0; popularity = 0;

            client = new DanmuClient(cfg.RoomId);
            client.OnDanmaku += delegate(Danmaku d)
            {
                // 自己发的那条已经有本地回显了，别重复显示
                if (d.Uid == cfg.Uid && d.Text == lastSentText &&
                    (DateTime.Now - lastSentAt).TotalSeconds < 20) return;
                if (!AcceptsKind(d)) return;
                lock (sync) { inbox.Enqueue(d); }
            };
            client.OnSuperChatDelete += delegate(long id)
            {
                Post(delegate
                {
                    lock (sync)
                    {
                        for (int i = msgs.Count - 1; i >= 0; i--)
                            if (msgs[i].MsgId == id) { ReleaseBitmap(msgs[i]); msgs.RemoveAt(i); }
                    }
                    InvalidateSurface();
                });
            };
            client.OnWatched += delegate(long n) { Post(delegate { watched = n; InvalidateSurface(); }); };
            client.OnPopularity += delegate(long n) { Post(delegate { popularity = n; InvalidateSurface(); }); };
            client.OnState += delegate(int code, string text)
            {
                Post(delegate { conn = code; connText = text; InvalidateSurface(); });
            };
            client.Start();

            // 顺手把直播间标题拿下来，分享时要用
            ThreadPool.QueueUserWorkItem(delegate
            {
                var info = BiliApi.GetRoom(cfg.RoomId);
                if (info != null && info.Title.Length > 0)
                    Post(delegate { roomTitle = info.Title; });
            });
        }

        void Post(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch { }
        }

        void Pump()
        {
            bool changed = false;
            lock (sync)
            {
                while (inbox.Count > 0)
                {
                    var d = inbox.Dequeue();
                    msgs.Add(d);
                    active[d.Uid] = DateTime.Now;
                    faces.RemoveAll(delegate(Danmaku f) { return f.Uid == d.Uid; });
                    faces.Insert(0, d);
                    if (faces.Count > MaxFaces) faces.RemoveRange(MaxFaces, faces.Count - MaxFaces);
                    changed = true;
                }
                if (msgs.Count > MaxMessages)
                {
                    int cut = msgs.Count - MaxMessages;
                    for (int i = 0; i < cut; i++) ReleaseBitmap(msgs[i]);
                    msgs.RemoveRange(0, cut);
                }

                var now = DateTime.Now;
                var dead = new List<long>();
                foreach (var kv in active) if ((now - kv.Value).TotalSeconds > PresentWindowSeconds) dead.Add(kv.Key);
                foreach (var k in dead) active.Remove(k);
                int p = active.Count;
                if (p != present) { present = p; changed = true; }
            }
            if (toast.Length > 0 && (DateTime.Now - toastAt).TotalSeconds > 3.5) { toast = ""; changed = true; }
            if (changed) InvalidateSurface();
        }

        // ---------------- 绘制 ----------------

        protected override void OnRender(Graphics g)
        {
            EnsureBg();
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(bgCache, 0, 0);
            g.CompositingMode = CompositingMode.SourceOver;

            DrawHeader(g);
            DrawMessages(g, 0);
            DrawFooter(g);

            DrawToast(g);
        }

        Bitmap bgCache;
        int bgStamp = -1;

        /// <summary>背景（面板、描边、分隔线、输入条）只有尺寸/透明度变化时才重建</summary>
        void EnsureBg()
        {
            int stamp = (int)(cfg.Opacity * 1000) + Width * 31 + Height * 7 + CornerRadius();
            if (bgCache != null && bgCache.Width == Width && bgCache.Height == Height && bgStamp == stamp) return;

            if (bgCache != null) bgCache.Dispose();
            bgCache = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bgCache))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                int alpha = (int)Math.Round(Math.Max(0.25, Math.Min(1.0, cfg.Opacity / 100.0)) * 255);
                using (var path = Round(new Rectangle(0, 0, Width, Height), CornerRadius()))
                {
                    using (var b = new SolidBrush(Color.FromArgb(alpha, BgColor))) g.FillPath(b, path);
                    using (var p = new Pen(Color.FromArgb(Math.Min(255, alpha), 58, 62, 76))) g.DrawPath(p, path);
                }

                using (var p = new Pen(LineColor))
                {
                    g.DrawLine(p, S(1), headerH, Width - S(1), headerH);
                    g.DrawLine(p, S(1), Height - footerH, Width - S(1), Height - footerH);
                }

                using (var path = Round(inputRect, S(8)))
                {
                    using (var b = new SolidBrush(FieldColor)) g.FillPath(b, path);
                    using (var p = new Pen(Color.FromArgb(60, 70, 76, 92))) g.DrawPath(p, path);
                }
            }
            bgStamp = stamp;
        }

        void DrawHeader(Graphics g)
        {
            int top = S(5);
            int x = pad;
            x = DrawStat(g, x, top, "看过", watched > 0 ? watched.ToString() : "--");
            // 窗口窄的时候只保留"看过"，避免和右上角按钮打架
            if (Width > S(320))
                DrawStat(g, x + S(14), top, "在场", present.ToString());

            // 按钮
            DrawButton(g, btn[0], 3, 0);   // 分享
            DrawButton(g, btn[1], 0, 1);   // 设置
            DrawButton(g, btn[2], 1, 2);   // 最小化
            DrawButton(g, btn[3], 2, 3);   // 关闭

            // 状态行
            int sy = S(30);
            Color c = conn == 1 ? Color.FromArgb(0x5B, 0xD8, 0x8A)
                    : conn == 2 ? Color.FromArgb(0xF0, 0xB4, 0x4A)
                    : conn == 3 ? Color.FromArgb(0x8A, 0x90, 0xA0)
                    : Color.FromArgb(0xE0, 0x5A, 0x5A);
            using (var b = new SolidBrush(c)) g.FillEllipse(b, pad, sy + S(4), S(6), S(6));

            // 先算头像条占位，状态文字别压到头像上（窄窗时头像会一路往左排）
            int avSize = S(20), avGap = S(4);
            int avCount = 0;
            if (cfg.ShowAvatars && faces.Count > 0)
                while (avCount < faces.Count)
                {
                    int ax = Width - pad - avSize - avCount * (avSize + avGap);
                    if (ax < Width / 2) break;
                    avCount++;
                }
            int statLeft = pad + S(11);
            int statRight = avCount > 0
                ? Width - pad - avCount * avSize - (avCount - 1) * avGap - S(6)
                : Width - pad;

            string status = connText;
            if (popularity > 0) status += "   ·   人气 " + popularity;
            if (statRight > statLeft + S(10))
            {
                var clip = g.Save();
                g.SetClip(new Rectangle(statLeft, sy, statRight - statLeft, S(18)), CombineMode.Intersect);
                DrawText(g, status, fSmall, DimColor, statLeft, sy);
                g.Restore(clip);
            }

            // 头像条（右对齐）
            for (int i = 0; i < avCount; i++)
            {
                int ax = Width - pad - avSize - i * (avSize + avGap);
                DrawAvatar(g, new Rectangle(ax, sy - S(2), avSize, avSize), faces[i]);
            }
        }

        int DrawStat(Graphics g, int x, int top, string label, string value)
        {
            var vs = g.MeasureString(value, fBig, new PointF(0, 0), NoWrap);
            DrawText(g, value, fBig, TextColor, x, top);
            float ly = top + vs.Height - S(13);
            DrawText(g, label, fSmall, DimColor, x + vs.Width + S(4), ly);
            return (int)(x + vs.Width + S(4) + g.MeasureString(label, fSmall, new PointF(0, 0), NoWrap).Width);
        }

        void DrawButton(Graphics g, Rectangle r, int kind, int idx)
        {
            bool hot = hoverBtn == idx;
            if (hot)
            {
                using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
                using (var p = Round(r, S(6)))
                    g.FillPath(b, p);
            }
            Color c = hot ? Color.White : Color.FromArgb(170, 176, 190);
            using (var pen = new Pen(c, S(1.6f)))
            {
                int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                int d = S(5);
                if (kind == 1)
                {
                    g.DrawLine(pen, cx - d, cy, cx + d, cy);
                }
                else if (kind == 2)
                {
                    g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                    g.DrawLine(pen, cx - d, cy + d, cx + d, cy - d);
                }
                else if (kind == 3)
                {
                    // 分享：一个向上的箭头
                    g.DrawLine(pen, cx - d + S(1), cy + d - S(1), cx + d - S(1), cy - d + S(1));
                    g.DrawLine(pen, cx + d - S(1), cy - d + S(1), cx + d - S(5), cy - d + S(1));
                    g.DrawLine(pen, cx + d - S(1), cy - d + S(1), cx + d - S(1), cy - d + S(5));
                }
                else
                {
                    // 三条滑杆，表示设置
                    int w = S(6);
                    g.DrawLine(pen, cx - w, cy - S(4), cx + w, cy - S(4));
                    g.DrawLine(pen, cx - w, cy, cx + w, cy);
                    g.DrawLine(pen, cx - w, cy + S(4), cx + w, cy + S(4));
                    using (var b = new SolidBrush(c))
                    {
                        g.FillEllipse(b, cx + w - S(2), cy - S(5.5f), S(3), S(3));
                        g.FillEllipse(b, cx - w, cy - S(1.5f), S(3), S(3));
                        g.FillEllipse(b, cx + w - S(4), cy + S(2.5f), S(3), S(3));
                    }
                }
            }
        }

        readonly Dictionary<long, Bitmap> rings = new Dictionary<long, Bitmap>();
        int ringSize;

        void DrawAvatar(Graphics g, Rectangle rect, Danmaku d)
        {
            var bmp = GetRing(d, rect.Width);
            if (bmp != null) g.DrawImage(bmp, rect.X, rect.Y);
        }

        /// <summary>圆头像合成一次就缓存，避免每帧做裁剪+缩放</summary>
        Bitmap GetRing(Danmaku d, int size)
        {
            if (size <= 2) return null;
            if (ringSize != size) { DisposeRings(); ringSize = size; }

            Bitmap cached;
            if (rings.TryGetValue(d.Uid, out cached)) return cached;

            var src = avatars.Get(d.Uid, d.Face);
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var r = new Rectangle(1, 1, size - 2, size - 2);
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(r);
                    g.SetClip(path, CombineMode.Intersect);
                    if (src != null)
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, r);
                    }
                    else
                    {
                        using (var b = new SolidBrush(Color.FromArgb(255, 52, 56, 70))) g.FillEllipse(b, r);
                        string ch = d.Name.Length > 0 ? d.Name.Substring(0, 1) : "?";
                        var sz = g.MeasureString(ch, fSmall, new PointF(0, 0), NoWrap);
                        using (var b = new SolidBrush(DimColor))
                            g.DrawString(ch, fSmall, b, (size - sz.Width) / 2f, (size - sz.Height) / 2f, NoWrap);
                    }
                    g.ResetClip();
                }
                using (var p = new Pen(Color.FromArgb(90, 255, 255, 255))) g.DrawEllipse(p, 0, 0, size - 1, size - 1);
            }
            rings[d.Uid] = bmp;
            return bmp;
        }

        void DisposeRings()
        {
            foreach (var b in rings.Values) { try { b.Dispose(); } catch { } }
            rings.Clear();
        }

        void DrawMessages(Graphics g, int alpha)
        {
            int top = headerH + S(1);
            int bottom = Height - footerH - S(1);
            int width = Width - pad - padR;
            if (width <= S(40) || bottom <= top) return;

            // 内容变短（窗口变大/弹幕被裁）时，把位置拉回合法范围
            float maxS = MaxScroll();
            if (scrollPx > maxS) { scrollPx = maxS; if (scrollTarget > maxS) scrollTarget = maxS; }

            var st = g.Save();
            g.SetClip(new Rectangle(0, top, Width, bottom - top), CombineMode.Intersect);

            if (msgs.Count == 0)
            {
                string hint = conn == 1 ? "还没有人说话…"
                            : conn == 3 ? "直播还没开始，开播后自动连上"
                            : "连接中…";
                var sz = g.MeasureString(hint, fSmall, new PointF(0, 0), NoWrap);
                // 窄窗里放不下就换短句，否则两端都被裁掉
                if (sz.Width > width && conn == 3)
                {
                    hint = "直播还没开始";
                    sz = g.MeasureString(hint, fSmall, new PointF(0, 0), NoWrap);
                }
                DrawText(g, hint, fSmall, DimColor, (Width - sz.Width) / 2, top + (bottom - top) / 2);
                g.Restore(st);
                return;
            }

            // 上翻状态下新来的弹幕在视口下方，把它的高度补进当前位置和目标值，画面就不会被顶着走。
            // 只在"确实翻上去了"时补；贴着底部的几像素算跟随，不然会和往下滚的动作打架
            if (scrollPx > lineH && knownCount >= 0 && msgs.Count > knownCount)
            {
                float add = 0;
                for (int i = knownCount; i < msgs.Count; i++)
                    add += EnsureMessageBitmap(g, msgs[i], width) + msgGap;
                float lim = MaxScroll();
                scrollPx = Math.Min(scrollPx + add, lim);
                scrollTarget = Math.Min(scrollTarget + add, lim);
                animFrom = Math.Min(animFrom + add, lim);
            }
            knownCount = msgs.Count;

            // 从最新一条往上排；scrollPx > 0 = 内容整体下移，露出更早的弹幕
            float y = bottom - S(4) + scrollPx;
            int oldestDrawn = -1;
            for (int i = msgs.Count - 1; i >= 0; i--)
            {
                var m = msgs[i];
                float h = EnsureMessageBitmap(g, m, width);
                y -= h;
                if (y + h <= top) break;           // 已经全部滚到上方，更早的不用画
                if (y < bottom && m.Bitmap != null) g.DrawImage(m.Bitmap, pad, y);
                if (y < bottom) oldestDrawn = i;   // 顶部超出的部分交给 clip 裁
                y -= msgGap;
            }

            // 上翻范围要按全部内容算；视口上方没排到的用缓存高度估（不触发重排）
            // N 条之间只有 N-1 个间隔，别多算一个，否则顶部会多滑出一段空白
            float total = 0;
            for (int i = 0; i < msgs.Count; i++)
                total += (msgs[i].Height > 0 ? msgs[i].Height : lineH * 2f) + msgGap;
            contentH = msgs.Count > 0 ? Math.Max(0, total - msgGap) : 0;

            g.Restore(st);

            // 滚出视野上方（或彻底不可见）的弹幕释放缓存图，控制内存
            if (oldestDrawn >= 0)
                for (int i = 0; i < oldestDrawn; i++) ReleaseBitmap(msgs[i]);
        }

        /// <summary>
        /// 把一条弹幕渲染成一张小图并缓存。宽度按 8 像素量化，
        /// 拖动缩放时只有跨过一档才重新排版，避免每个像素都重排一次。
        /// </summary>
        float EnsureMessageBitmap(Graphics g, Danmaku m, int width)
        {
            int qw = Math.Max(S(80), (width / 8) * 8);
            bool resizing = (DateTime.Now - lastResize).TotalMilliseconds < 180;

            if (m.Bitmap != null && m.BitmapFont == fontStamp)
            {
                // 拖动过程中不重排，直接用现有图，保证跟手
                if (resizing) return m.Bitmap.Height;
                if (m.BitmapWidth == qw) return m.Bitmap.Height;
            }

            ReleaseBitmap(m);

            string prefix = "";
            Color bodyColor = TextColor;
            if (m.Kind == DanmakuKind.Normal)
            {
                if (cfg.ShowMedals && m.MedalName.Length > 0)
                    prefix = "[" + m.MedalName + m.MedalLevel + "] ";
            }
            else if (m.Kind == DanmakuKind.Super && m.Extra.Length > 0)
            {
                prefix = m.Name + " " + m.Extra + "  ";   // SC 把金额放进前缀，一眼看到
            }
            else
            {
                prefix = m.Name + " ";
            }
            if (m.Kind == DanmakuKind.Normal) prefix += m.Name + "：";

            switch (m.Kind)
            {
                case DanmakuKind.Enter: bodyColor = Color.FromArgb(150, 156, 170); break;
                case DanmakuKind.Gift: bodyColor = Color.FromArgb(255, 208, 150); break;
                case DanmakuKind.Guard: bodyColor = Color.FromArgb(222, 190, 255); break;
                case DanmakuKind.Super: bodyColor = Color.FromArgb(255, 214, 226); break;
            }

            float pw = g.MeasureString(prefix, fName, new PointF(0, 0), NoWrap).Width + SF(2);
            if (pw > qw * 0.62f)
            {
                prefix = m.Name + (m.Kind == DanmakuKind.Normal ? "：" : " ");
                pw = g.MeasureString(prefix, fName, new PointF(0, 0), NoWrap).Width + SF(2);
            }

            float lh = g.MeasureString("测Ag", fBody, new PointF(0, 0), NoWrap).Height;
            lineH = lh;
            var lines = new List<string>();
            string body = m.Text.Length > 0 ? m.Text : " ";
            // 礼物 / 舰长的金额跟在正文后面，同一行显示
            if (m.Extra.Length > 0 && (m.Kind == DanmakuKind.Gift || m.Kind == DanmakuKind.Guard))
                body += "  " + m.Extra;
            int pos = 0, line = 0;
            while (pos < body.Length && line < 40)
            {
                float avail = line == 0 ? qw - pw : qw;
                if (avail < SF(24)) avail = SF(24);

                int fit = FitChars(g, body, pos, avail);
                if (pos + fit < body.Length && IsLatin(body[pos + fit]))
                {
                    for (int k = fit - 1; k > Math.Max(0, fit - 18); k--)
                    {
                        if (body[pos + k] == ' ') { fit = k + 1; break; }
                    }
                }
                lines.Add(body.Substring(pos, fit));
                pos += fit;
                line++;
            }

            int h = Math.Max(S(12), (int)Math.Ceiling(lines.Count * lh) + S(3));
            var bmp = new Bitmap(qw, h, PixelFormat.Format32bppArgb);
            using (var bg = Graphics.FromImage(bmp))
            {
                bg.Clear(Color.Transparent);
                bg.SmoothingMode = SmoothingMode.AntiAlias;
                bg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                // 醒目留言给个淡粉底 + 左侧色条，和普通弹幕区分开
                if (m.Kind == DanmakuKind.Super)
                {
                    using (var p = Round(new Rectangle(0, 0, qw, h), S(6)))
                    using (var b = new SolidBrush(Color.FromArgb(52, 251, 114, 153)))
                        bg.FillPath(b, p);
                    using (var b = new SolidBrush(Color.FromArgb(200, 251, 114, 153)))
                        bg.FillRectangle(b, 0, 0, Math.Max(2, S(3)), h);
                }

                using (var b = new SolidBrush(m.NameColor))
                    bg.DrawString(prefix, fName, b, 0, -SF(1), NoWrap);
                using (var b = new SolidBrush(bodyColor))
                    for (int i = 0; i < lines.Count; i++)
                    {
                        float lx = i == 0 ? pw : 0;
                        bg.DrawString(lines[i], fBody, b, lx, i * lh, NoWrap);
                    }
            }

            m.Height = h;
            m.Bitmap = bmp;
            m.BitmapWidth = qw;
            m.BitmapFont = fontStamp;
            return h;
        }

        int FitChars(Graphics g, string body, int pos, float avail)
        {
            int lo = 1, hi = body.Length - pos, fit = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                float w = g.MeasureString(body.Substring(pos, mid), fBody, new PointF(0, 0), NoWrap).Width;
                if (w <= avail) { fit = mid; lo = mid + 1; } else hi = mid - 1;
            }
            return fit <= 0 ? 1 : fit;
        }

        static void ReleaseBitmap(Danmaku m)
        {
            if (m.Bitmap == null) return;
            m.Bitmap.Dispose();
            m.Bitmap = null;
            m.BitmapWidth = 0;
        }

        static bool IsLatin(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }

        /// <summary>提示条：浮在输入条正上方，带底色和描边，不和弹幕混在一起</summary>
        void DrawToast(Graphics g)
        {
            if (toast.Length == 0) return;
            int maxW = Width - S(16);
            int textMax = Math.Max(S(40), maxW - S(28));
            var sz = g.MeasureString(toast, fText, new SizeF(textMax, 10000f), WrapFmt);
            int w = Math.Min(maxW, (int)Math.Ceiling(sz.Width) + S(28));
            int h = (int)Math.Ceiling(sz.Height) + S(14);
            int x = (Width - w) / 2;
            int y = Height - footerH - h - S(12);
            if (y < headerH) y = headerH + S(2);

            using (var path = Round(new Rectangle(x, y, w, h), S(9)))
            {
                using (var b = new SolidBrush(Color.FromArgb(242, 30, 33, 42))) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(210, 251, 114, 153), S(1.5f))) g.DrawPath(p, path);
            }
            g.DrawString(toast, fText, new SolidBrush(Color.FromArgb(255, 246, 247, 251)),
                new RectangleF(x + S(14), y + S(7), w - S(28), h - S(14)), WrapFmt);
        }
        /// <summary>输入条的几何：主窗画的那一条与弹出的小窗共用这一份，改一处两边同时变</summary>
        struct InputSkin
        {
            public int Pad;         // 左右内边距
            public int Radius;      // 圆角
            public float TextY;     // 占位文字顶部（窗口坐标）
            public int TextW;       // 可输入区宽度
            public Rectangle Send;  // 「发送」区域（窗口坐标）
        }

        static readonly Color FieldBorder = Color.FromArgb(60, 70, 76, 92);
        static readonly Color Placeholder = Color.FromArgb(120, 126, 140);
        static readonly Color SendColor = Color.FromArgb(190, 196, 210);
        static readonly Color SendHotColor = Color.FromArgb(251, 240, 244);

        InputSkin Skin(Graphics g)
        {
            var sk = new InputSkin();
            sk.Pad = S(12);
            sk.Radius = S(8);
            var ph = g.MeasureString("说点什么…", fText, new PointF(0, 0), NoWrap);
            sk.TextY = inputRect.Y + (inputRect.Height - ph.Height) / 2f;
            float sw = g.MeasureString("发送", fText, new PointF(0, 0), NoWrap).Width;
            int sendW = (int)Math.Ceiling(sw) + S(12);
            sk.Send = new Rectangle(inputRect.Right - sk.Pad - sendW, inputRect.Y, sendW, inputRect.Height);
            sk.TextW = Math.Max(S(30), sk.Send.X - (inputRect.X + sk.Pad) - S(4));
            return sk;
        }

        /// <summary>
        /// 输入条上的文字用 GDI（TextRenderer）画：真实 TextBox 也是 GDI 渲染，
        /// 两边用同一套渲染才能做到"看上去完全没变"。底是不透明的，不会丢抗锯齿。
        /// </summary>
        static void DrawGdi(Graphics g, string text, Font font, Color color, int x, int y)
        {
            TextRenderer.DrawText(g, text, font, new Point(x, y), color,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top);
        }

        /// <summary>「发送」的排版：主窗和输入小窗都调这里，字体、颜色、渲染方式一致</summary>
        static void DrawSendText(Graphics g, Font font, Rectangle r, bool hot)
        {
            var sz = TextRenderer.MeasureText(text: "发送", font: font);
            var col = hot ? SendHotColor : SendColor;
            DrawGdi(g, "发送", font, col, r.X + (r.Width - sz.Width) / 2, r.Y + (r.Height - sz.Height) / 2);
        }

        void DrawFooter(Graphics g)
        {
            var sk = Skin(g);
            // 提示文字只在"没点开输入框"时画；点开就消失，避免和真实输入框打架
            if (popup == null || !popup.Visible)
            {
                var ph = g.MeasureString("说点什么…", fText, new PointF(0, 0), NoWrap);
                DrawText(g, "说点什么…", fText, Placeholder,
                    inputRect.X + sk.Pad + S(2), inputRect.Y + (inputRect.Height - ph.Height) / 2f);
            }
            DrawSendText(g, fText, sk.Send, false);
        }

        void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (var b = new SolidBrush(color))
                g.DrawString(text, font, b, x, y, NoWrap);
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = Math.Max(2, radius * 2);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---------------- 交互 ----------------

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) // WM_NCHITTEST
            {
                base.WndProc(ref m);
                if (m.Result.ToInt32() == 1)
                {
                    int lp = m.LParam.ToInt32();
                    var p = PointToClient(new Point(unchecked((short)(lp & 0xFFFF)),
                                                   unchecked((short)((lp >> 16) & 0xFFFF))));

                    int g = S(6);
                    bool left = p.X < g, right = p.X >= Width - g;
                    bool top = p.Y < g, bottom = p.Y >= Height - g;

                    // 四边四角都能拖拽改大小
                    if (top && left) { m.Result = (IntPtr)13; return; }   // HTTOPLEFT
                    if (top && right) { m.Result = (IntPtr)14; return; }  // HTTOPRIGHT
                    if (bottom && left) { m.Result = (IntPtr)16; return; }// HTBOTTOMLEFT
                    if (bottom && right) { m.Result = (IntPtr)17; return; }// HTBOTTOMRIGHT
                    if (left) { m.Result = (IntPtr)10; return; }          // HTLEFT
                    if (right) { m.Result = (IntPtr)11; return; }         // HTRIGHT
                    if (top) { m.Result = (IntPtr)12; return; }           // HTTOP
                    if (bottom) { m.Result = (IntPtr)15; return; }        // HTBOTTOM

                    if (ButtonAt(p) >= 0 || inputRect.Contains(p)) return; // HTCLIENT
                    if (p.Y < headerH) { m.Result = (IntPtr)2; return; }   // HTCAPTION
                }
                return;
            }
            // 滚轮只发给焦点窗口；系统"悬停时滚动非活动窗口"会把它发到鼠标下的窗口。
            // 命中本窗口就滚动弹幕，不往下传。
            if (m.Msg == 0x020A && msgs.Count > 0) // WM_MOUSEWHEEL
            {
                long lp = m.LParam.ToInt64();
                var screen = new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));
                if (Bounds.Contains(screen))
                {
                    ScrollMessages(unchecked((short)((m.WParam.ToInt64() >> 16) & 0xFFFF)));
                    return;
                }
            }
            base.WndProc(ref m);
        }

        int ButtonAt(Point p)
        {
            for (int i = 0; i < btn.Length; i++)
                if (btn[i].Width > 0 && btn[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int b = ButtonAt(e.Location);
            if (b != hoverBtn) { hoverBtn = b; InvalidateSurface(); }
            // 输入条上要给"能打字"的光标，不然悬停时还是箭头
            Cursor want = b >= 0 ? Cursors.Hand
                        : inputRect.Contains(e.Location) ? Cursors.IBeam
                        : Cursors.Default;
            if (!object.Equals(Cursor, want)) Cursor = want;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverBtn != -1) { hoverBtn = -1; InvalidateSurface(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            // 在"按下"时就弹出输入框，这样同一次点击的"抬起"会落在输入框上，
            // 焦点自然就归它了，不用事后硬抢
            if (e.Button == MouseButtons.Left && inputRect.Contains(e.Location) &&
                popup != null && !popup.Visible)
            {
                OpenInput();
            }
        }

        /// <summary>上翻的最大位移：内容总高减去可视高度（内容底部本来有 S(4) 内边距）</summary>
        float MaxScroll()
        {
            float viewH = Height - footerH - S(1) - (headerH + S(1));
            return Math.Max(0, contentH - viewH + S(4));
        }

        /// <summary>
        /// 滚动动画：固定时长 + ease-out，跟浏览器/Electron 滚轮一致的手感
        /// （指数收敛会拖一条长尾巴，收尾不干脆；这里是到点就停）
        /// </summary>
        void AnimateScroll()
        {
            if (!scrolling) return;
            float max = MaxScroll();
            if (scrollTarget > max) scrollTarget = max;
            if (scrollTarget < 0) scrollTarget = 0;

            float t = Environment.TickCount - animStart;      // 毫秒
            float p = t / AnimMs;
            if (p >= 1f)
            {
                scrollPx = scrollTarget;
                scrolling = false;
                InvalidateSurface();
                return;
            }
            if (p < 0f) p = 0f;
            float e = 1f - (1f - p) * (1f - p) * (1f - p);    // easeOutCubic
            scrollPx = animFrom + (scrollTarget - animFrom) * e;
            InvalidateSurface();
        }

        /// <summary>一格滚轮 = 3 行；只改目标值，动画交给 AnimateScroll</summary>
        void ScrollMessages(int delta)
        {
            float step = Math.Max(S(14), lineH + msgGap) * 3f;
            // 上翻范围必须用"全部内容"算，没量过的先量一遍（每个只做一次，之后走缓存）
            bool missing = false;
            for (int i = 0; i < msgs.Count; i++) if (msgs[i].Height <= 0) { missing = true; break; }
            if (missing)
            {
                using (var g = CreateGraphics())
                {
                    int width = Width - pad - padR;
                    for (int i = 0; i < msgs.Count; i++)
                        if (msgs[i].Height <= 0) EnsureMessageBitmap(g, msgs[i], width);
                }
                float total = 0;
                for (int i = 0; i < msgs.Count; i++) total += msgs[i].Height + msgGap;
                contentH = msgs.Count > 0 ? Math.Max(0, total - msgGap) : 0;
            }

            float next = scrollTarget + (delta / 120f) * step;   // delta > 0 = 往上滚
            float max = MaxScroll();
            if (next > max) next = max;                      // 到顶就停住，别留空白再弹回来
            if (next < 0) next = 0;
            if (Math.Abs(next - scrollTarget) < 0.5f) return;

            animFrom = scrollPx;                             // 从当前位置起步，打断上一次动画也不闪
            animStart = Environment.TickCount;
            scrollTarget = next;
            scrolling = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int b = ButtonAt(e.Location);
            if (b == 3) { Close(); return; }          // 关闭：真正退出
            if (b == 2) { WindowState = FormWindowState.Minimized; return; } // 最小化到任务栏
            if (b == 1) { OpenSettings(); return; }
            if (b == 0) { ShareRoom(); return; }

            if (inputRect.Contains(e.Location))
            {
                if (popup != null && popup.Visible) popup.FocusInput();
                else OpenInput();
                return;
            }
            if (popup != null && popup.Visible) popup.Hide();
        }

        void ShareRoom()
        {
            string url = "https://live.bilibili.com/" + cfg.RoomId;
            string text = roomTitle.Length > 0 ? roomTitle + Environment.NewLine + url : url;
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    Clipboard.SetText(text);
                    Log.Write("分享已复制: " + text.Replace(Environment.NewLine, " | "));
                    ShowToast("已复制直播间标题和地址");
                    return;
                }
                catch { Thread.Sleep(60); }
            }
            Log.Write("分享复制失败");
            ShowToast("复制失败，剪贴板被别的程序占用了");
        }

        void OpenInput()
        {
            if (AppConfigStatic.Jct.Length == 0)
            {
                using (var lf = new LoginForm(cfg))
                {
                    if (lf.ShowDialog(this) != DialogResult.OK) return;
                }
                // 登录后 token 变成账号绑定的，必须重连一次
                StartClient();
            }
            var p = PointToScreen(new Point(inputRect.X, inputRect.Y));
            popup.Bounds = new Rectangle(p.X, p.Y, inputRect.Width, inputRect.Height);
            if (popup.Owner != this) popup.Owner = this;   // 让输入小窗永远浮在主窗之上
            PushSkin();                                     // 先按主窗的几何摆好，再显示
            popup.Show();
            popup.BringToFront();
            popup.FocusInput();
            StartZKeeper();
            // 点击自身会把焦点还给主窗；等这一下彻底结束再把焦点交给输入框
            var focusTimer = new System.Windows.Forms.Timer();
            focusTimer.Interval = 150;
            focusTimer.Tick += delegate
            {
                focusTimer.Stop();
                focusTimer.Dispose();
                if (popup == null || !popup.Visible) return;
                try
                {
                    Native.SetForegroundWindow(popup.Handle);
                    popup.FocusInput();
                }
                catch { }
            };
            focusTimer.Start();
        }

        /// <summary>按设置过滤消息类型；入场消息还要去重（同一人 60 秒内只显示一次）</summary>
        bool AcceptsKind(Danmaku d)
        {
            switch (d.Kind)
            {
                case DanmakuKind.Enter:
                    if (!cfg.ShowEnter) return false;
                    {
                        DateTime last;
                        if (enterSeen.TryGetValue(d.Uid, out last) &&
                            (DateTime.Now - last).TotalSeconds < 60) return false;
                        enterSeen[d.Uid] = DateTime.Now;
                        if (enterSeen.Count > 800) enterSeen.Clear();
                    }
                    return true;
                case DanmakuKind.Gift: return cfg.ShowGift;
                case DanmakuKind.Guard: return cfg.ShowGuard;
                case DanmakuKind.Super: return cfg.ShowSuper;
                default: return true;
            }
        }

        void OnSubmit(string text)
        {
            if (text.Length == 0) return;
            // 本地测试指令：不发送，只往列表里塞 20 条随机弹幕，方便看排版和滚动
            if (text == "/测试1")
            {
                InjectTestDanmaku(20);
                ShowToast("已插入 20 条测试弹幕");
                return;
            }
            // 本地测试指令：入场 / 礼物 / 舰长 / SC 各来几条，用来验证新消息样式与开关
            if (text == "/测试2")
            {
                InjectTestEvents();
                ShowToast("已插入入场/礼物/舰长/SC 测试消息");
                return;
            }
            if (AppConfigStatic.Jct.Length == 0)
            {
                ShowToast("还没登录，暂时不能发言");
                return;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = BiliApi.SendDanmaku(cfg.RoomId, text);
                Post(delegate
                {
                    if (err != null) { ShowToast(err); return; }
                    // 本地先显示出来，不用等服务端回声（房间没人时可能根本收不到）
                    lastSentText = text;
                    lastSentAt = DateTime.Now;
                    var d = new Danmaku();
                    d.Text = text;
                    d.Name = cfg.Uname.Length > 0 ? cfg.Uname : "我";
                    d.Uid = cfg.Uid;
                    d.NameColor = Color.FromArgb(0xFF, 0xC1, 0x6B);
                    d.At = DateTime.Now;
                    lock (sync) inbox.Enqueue(d);
                });
            });
        }

        void ShowToast(string text)
        {
            toast = text;
            toastAt = DateTime.Now;
            InvalidateSurface();
        }

        // ---------------- 本地测试数据 ----------------

        static readonly string[] TestNames =
        {
            "小明同学", "隔壁老王", "抽卡破产", "笑不活了", "夜猫子", "细节帝", "新粉丝",
            "音乐控", "手滑哥", "深夜食堂", "路人甲", "阿伟", "咸鱼翻身", "不说话", "EnglishUser"
        };

        static readonly string[] TestTexts =
        {
            "主播这波操作太秀了",
            "哈哈哈哈哈哈笑死我了朋友们这也能打？",
            "今天播到几点？",
            "这个皮肤是氪了多少抽到的？",
            "刚才那下是不是卡了，画面顿了一下",
            "关注了，明天还来",
            "背景音乐叫什么名字啊好想知道求歌名",
            "1",
            "666",
            "This is a long English sentence to test word wrapping behaviour in the overlay",
            "这波不亏，血赚！",
            "我直接一个闪现",
            "主播声音好好听",
            "前方高能预警，准备好纸巾",
            "这游戏我玩过，第三章有个隐藏房间在左边墙壁那里，需要先把火把点着才能进去，很多人卡在这",
            "刚来，请问在打什么？",
            "下播了记得说一声",
            "空降成功",
            "这操作我能吹一年",
            "弹幕护体"
        };

        static readonly string[] TestLongTexts =
        {
            "刚来，请问现在打到哪一关了？前面漏看了一段，有没有好心人简单说说剧情，我怕跟不上",
            "这游戏我玩过，第三章有个隐藏房间在左边墙壁那里，需要先把火把点着才能进去，很多人卡在这一步",
            "This is a deliberately long English sentence used to check word wrapping behaviour of the overlay renderer",
        };

        /// <summary>塞各种类型的事件消息，验证样式与开关（不联网）</summary>
        void InjectTestEvents()
        {
            var now = DateTime.Now;
            var list = new List<Danmaku>();

            string[] enterNames = { "路过的猫", "Terraria 玩家", "深夜不睡", "新来的" };
            foreach (var n in enterNames)
            {
                var d = new Danmaku();
                d.Kind = DanmakuKind.Enter;
                d.Name = n;
                d.Uid = 910000 + n.Length;
                d.Text = "进入了直播间";
                d.NameColor = Color.FromArgb(150, 156, 170);
                d.At = now;
                list.Add(d);
            }

            string[] gifts = { "辣条|1|100", "小心心|10|1000", "小花花|1|5000", "打call|1|100" };
            foreach (var g in gifts)
            {
                var p = g.Split('|');
                var d = new Danmaku();
                d.Kind = DanmakuKind.Gift;
                d.Name = TestNames[Math.Abs(g.GetHashCode()) % TestNames.Length];
                d.Uid = 920000 + p[0].Length;
                d.Text = "投喂 " + p[0] + (int.Parse(p[1]) > 1 ? " ×" + p[1] : "");
                d.Extra = "¥" + (int.Parse(p[2]) / 1000.0).ToString("0.##");
                d.NameColor = Color.FromArgb(255, 196, 120);
                d.At = now;
                list.Add(d);
            }

            var guard = new Danmaku();
            guard.Kind = DanmakuKind.Guard;
            guard.Name = "小粉丝";
            guard.Uid = 930001;
            guard.Text = "开通了 舰长";
            guard.Extra = "¥198";
            guard.NameColor = Color.FromArgb(214, 170, 255);
            guard.At = now;
            list.Add(guard);

            var guard2 = new Danmaku();
            guard2.Kind = DanmakuKind.Guard;
            guard2.Name = "土豪观众";
            guard2.Uid = 930002;
            guard2.Text = "开通了 提督 ×3";
            guard2.Extra = "¥1998";
            guard2.NameColor = Color.FromArgb(214, 170, 255);
            guard2.At = now;
            list.Add(guard2);

            var sc1 = new Danmaku();
            sc1.Kind = DanmakuKind.Super;
            sc1.Name = "大方的人";
            sc1.Uid = 940001;
            sc1.Text = "主播这波太秀了，继续加油！这是一条比较长的醒目留言，用来检查换行和高度。";
            sc1.Extra = "¥30";
            sc1.MsgId = 1;
            sc1.NameColor = Color.FromArgb(255, 140, 180);
            sc1.At = now;
            list.Add(sc1);

            var sc2 = new Danmaku();
            sc2.Kind = DanmakuKind.Super;
            sc2.Name = "路过的猫";
            sc2.Uid = 940002;
            sc2.Text = "点首歌";
            sc2.Extra = "¥50";
            sc2.MsgId = 2;
            sc2.NameColor = Color.FromArgb(255, 140, 180);
            sc2.At = now;
            list.Add(sc2);

            lock (sync) foreach (var d in list) if (AcceptsKind(d)) inbox.Enqueue(d);   // 测试消息也受开关约束
            scrollPx = 0;
            scrollTarget = 0;
            scrolling = false;
            InvalidateSurface();
        }

        /// <summary>塞 n 条随机弹幕进列表（不联网、不发送），用来验证排版 / 滚动</summary>
        void InjectTestDanmaku(int n)
        {
            var rnd = new Random();
            var now = DateTime.Now;
            lock (sync)
            {
                for (int i = 0; i < n; i++)
                {
                    var d = new Danmaku();
                    d.Name = TestNames[rnd.Next(TestNames.Length)];
                    // 最后三条固定用超长文案：它们最新，会停在列表底部，方便直接看
                    d.Text = i >= n - TestLongTexts.Length
                        ? TestLongTexts[i - (n - TestLongTexts.Length)]
                        : TestTexts[rnd.Next(TestTexts.Length)];
                    d.Uid = 900000 + rnd.Next(200);
                    d.At = now;
                    // 偶尔带个粉丝牌，检查前缀排版
                    if (rnd.Next(3) == 0)
                    {
                        d.MedalName = "老粉";
                        d.MedalLevel = rnd.Next(1, 25);
                    }
                    d.NameColor = rnd.Next(2) == 0
                        ? Color.FromArgb(0x8F, 0xD3, 0xFF)
                        : Color.FromArgb(0xFF, 0xC1, 0x6B);
                    inbox.Enqueue(d);
                }
            }
            // 回到跟随最新，好让新插入的 20 条直接可见
            scrollPx = 0;
            scrollTarget = 0;
            scrolling = false;
            InvalidateSurface();
        }

        void OpenSettings()
        {
            using (var f = new SettingsForm(cfg, (int)Math.Round(Width / s)))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
            }
            ApplySettings();
        }

        void ApplySettings()
        {
            TopMost = cfg.TopMost;
            LoadScaleFromCfg();           // 设置里改过的临界值/倍率/字号马上生效
            BuildFonts();
            UpdateUiScale();              // 按当前宽度重算倍率与字号
            ApplyMinimumSize();           // 最小宽度跟着 a 走
            if (Width < MinimumSize.Width) Width = MinimumSize.Width;
            if (Height < MinimumSize.Height) Height = MinimumSize.Height;
            lock (sync) ReleaseAll();
            LayoutButtons();
            if (cfg.RoomId > 0 && (client == null || client.RoomId != cfg.RoomId)) StartClient();
            RenderNow();
        }

        void ReleaseAll()
        {
            for (int i = 0; i < msgs.Count; i++) ReleaseBitmap(msgs[i]);
        }

        /// <summary>从托盘 / 第二次启动把它叫到前面</summary>
        public void ShowFromTray()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            // 从最小化还原后系统给的尺寸可能是"最小化尺寸"，这里按存档重新摆一次；
            // 但窗口还没初始化完（字体未建）时不要动尺寸，否则 s 还是默认值会算错
            if (fText != null)
            {
                int w = Math.Max(MinimumSize.Width, Px(Math.Max(200, cfg.W > 0 ? cfg.W : 380)));
                int h = Math.Max(MinimumSize.Height, Px(Math.Max(200, cfg.H > 0 ? cfg.H : 560)));
                if (Width != w || Height != h) ClientSize = new Size(w, h);
            }
            Activate();
            StartSizeGuard();      // 还原时序可能仍把窗口压小，1 秒内再纠一次
            TopMost = cfg.TopMost;
            Native.SetWindowPos(Handle, cfg.TopMost ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST,
                0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE);
            RenderNow();
        }

        // ---------------- 托盘 ----------------

        /// <summary>画一个粉色的弹幕气泡做托盘图标，跟系统默认图标区分开</summary>
        static System.Drawing.Icon MakeTrayIcon()
        {
            try
            {
                using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.Clear(Color.Transparent);
                        using (var b = new SolidBrush(Color.FromArgb(255, 251, 114, 153)))
                            g.FillEllipse(b, 1, 2, 30, 24);
                        using (var b = new SolidBrush(Color.FromArgb(255, 251, 114, 153)))
                        using (var path = new GraphicsPath())
                        {
                            path.AddPolygon(new Point[] { new Point(8, 22), new Point(16, 30), new Point(16, 22) });
                            g.FillPath(b, path);
                        }
                        using (var b = new SolidBrush(Color.White))
                        {
                            g.FillEllipse(b, 8, 11, 4, 4);
                            g.FillEllipse(b, 14, 11, 4, 4);
                            g.FillEllipse(b, 20, 11, 4, 4);
                        }
                    }
                    IntPtr h = bmp.GetHicon();
                    using (var tmp = System.Drawing.Icon.FromHandle(h)) return (System.Drawing.Icon)tmp.Clone();
                }
            }
            catch { return SystemIcons.Application; }
        }

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("显示窗口", null, delegate
            {
                Show();
                Activate();
                TopMost = cfg.TopMost;
                InvalidateSurface();
            });
            menu.Items.Add("设置…", null, delegate { OpenSettings(); });
            menu.Items.Add("重新连接", null, delegate { StartClient(); ShowToast("正在重连…"); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { Close(); });

            tray = new NotifyIcon();
            tray.Icon = SystemIcons.Information;
            tray.Text = "弹幕浮窗";
            tray.Visible = true;
            tray.ContextMenuStrip = menu;
            Log.Write("托盘图标已创建 visible=" + tray.Visible + " hasIcon=" + (tray.Icon != null));
            tray.DoubleClick += delegate
            {
                Show();
                Activate();
                TopMost = cfg.TopMost;
                InvalidateSurface();
            };
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            // 拖动或缩放期间先把输入小窗挪走，等停手 180ms 再归位
            if (popup != null && popup.Visible) ParkPopup();
            if (settle != null) { settle.Stop(); settle.Start(); }
            DebouncedSave();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (fText == null) return;
            lastResize = DateTime.Now;
            if (popup != null && popup.Visible) ParkPopup();
            UpdateUiScale();       // 宽度变了先重算倍率
            LayoutButtons();
            RenderNow();           // 立刻出帧；内部有 10ms 节流，合并 WM_SIZE 风暴
            if (settle != null) { settle.Stop(); settle.Start(); }
            DebouncedSave();
        }

        /// <summary>把输入窗挪到屏幕外（不 Hide：Hide 后再 Show 会清空已输入的文字）</summary>
        void ParkPopup()
        {
            if (popup == null || !popup.Visible) return;
            popup.MoveTo(new Point(-20000, -20000), popup.Size);
        }

        // 缩放/拖动停手后 180ms 再做一次高质量重排
        void Settle()
        {
            bgStamp = -1;                 // 强制重建背景，避免缩放后残留旧尺寸的面板
            lock (sync) ReleaseAll();
            FollowPopup();                // 尺寸定下来之后，输入框一次性归位
            RenderNow();
        }

        void FollowPopup()
        {
            if (popup == null || !popup.Visible) return;
            var p = PointToScreen(new Point(inputRect.X, inputRect.Y));
            popup.MoveTo(new Point(p.X, p.Y), new Size(inputRect.Width, inputRect.Height));
            PushSkin();
        }

        /// <summary>
        /// 输入小窗是独立顶层窗口，和主窗同属 TOPMOST 层；别的置顶窗口可能被插到两者中间。
        /// 输入框打开期间每 400ms 重新压一次：主窗提到最上，小窗紧贴在主窗之上。
        /// </summary>
        void StartZKeeper()
        {
            if (zk == null)
            {
                zk = new System.Windows.Forms.Timer();
                zk.Interval = 400;
                zk.Tick += delegate
                {
                    if (popup == null || !popup.Visible) { zk.Stop(); return; }
                    Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                        Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                    Native.SetWindowPos(popup.Handle, Handle, 0, 0, 0, 0,
                        Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                };
            }
            zk.Start();
        }

        /// <summary>把输入条的几何推给输入小窗：圆角、内边距、占位文字位置、「发送」矩形都取同一份</summary>
        void PushSkin()
        {
            if (popup == null) return;   // 显示前也要推一次，否则第一次打开用的是默认几何
            using (var g = CreateGraphics())
            {
                var sk = Skin(g);
                popup.SetChrome(
                    sk.Pad,
                    sk.Radius,
                    sk.TextY - inputRect.Y,
                    sk.TextW,
                    new Rectangle(sk.Send.X - inputRect.X, sk.Send.Y - inputRect.Y, sk.Send.Width, sk.Send.Height));
            }
        }

        void DebouncedSave()
        {
            if (saveTimer == null) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        /// <summary>
        /// 尺寸自愈：启动后和唤起后各查一次，窗口比"存档尺寸"明显小就按存档摆回来。
        /// 之所以需要它：最小化/还原的某些时序会把窗口压成 MinimumSize，
        /// 而 WinForms 在这种状态下不会再触发一次正常尺寸的 OnResize，只能主动纠正。
        /// </summary>
        void StartSizeGuard()
        {
            var guard = new System.Windows.Forms.Timer();
            guard.Interval = 900;
            guard.Tick += delegate
            {
                guard.Stop();
                guard.Dispose();
                ReassertSize("启动后");
            };
            guard.Start();
        }

        void ReassertSize(string why)
        {
            if (fText == null || WindowState != FormWindowState.Normal) return;
            int wantW = Math.Max(MinimumSize.Width, Px(Math.Max(200, cfg.W > 0 ? cfg.W : 380)));
            int wantH = Math.Max(MinimumSize.Height, Px(Math.Max(200, cfg.H > 0 ? cfg.H : 560)));
            if (Width >= wantW - 2 && Height >= wantH - 2) return;
            int ow = Width, oh = Height;
            ClientSize = new Size(wantW, wantH);
            Log.Write("尺寸自愈（" + why + "）" + ow + "x" + oh + " -> " + Width + "x" + Height);
        }

        void SaveState()
        {
            if (WindowState == FormWindowState.Minimized) return;   // 最小化时的宽高不是"正常尺寸"
            // 最小化/最大化时 Bounds 不可信，用 RestoreBounds 拿正常尺寸
            Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            // 还等于最小尺寸 → 多半是最小化那一瞬抓到的值，宁可不存
            if (b.Width <= MinimumSize.Width + 2 && b.Height <= MinimumSize.Height + 2) return;
            cfg.X = (int)Math.Round(b.X / s);
            cfg.Y = (int)Math.Round(b.Y / s);
            cfg.W = (int)Math.Round(b.Width / s);
            cfg.H = (int)Math.Round(b.Height / s);
            cfg.Save();
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            LayoutButtons();
            SaveState();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SaveState();
            if (ui != null) { ui.Stop(); ui.Dispose(); }
            if (saveTimer != null) { saveTimer.Stop(); saveTimer.Dispose(); }
            if (client != null) client.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (popup != null) popup.Dispose();
            avatars.Clear();
            base.OnFormClosed(e);
        }
    }
}

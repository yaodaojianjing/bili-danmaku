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
        int pad, headerH, footerH, msgGap;

        readonly List<Danmaku> msgs = new List<Danmaku>();
        readonly Queue<Danmaku> inbox = new Queue<Danmaku>();
        readonly object sync = new object();
        readonly Dictionary<long, DateTime> active = new Dictionary<long, DateTime>();
        readonly List<Danmaku> faces = new List<Danmaku>();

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
        Thread frameThread;         // 120fps 排帧线程
        volatile bool frameRun;
        int framePosted;            // 1 = 已投递一帧，合并用
        int frameHz = 180;          // 排帧目标（屏幕 180Hz），跑不动会自动降档
        double frameCostSum;        // 降档评估用：累计帧耗时
        int frameCostN;
        int loopTicks;              // 性能自检：每秒实际排帧数
        int fpsFrames, fpsAt;
        double fpsCost;
        volatile bool scrolling;    // 正在做滚动动画（排帧线程要读）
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

            int w = cfg.W > 0 ? S(cfg.W) : S(380);
            int h = cfg.H > 0 ? S(cfg.H) : S(560);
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
            ui.Tick += delegate { Pump(); if (!scrolling) Tick(); };   // 滚动时交给排帧线程，避免两路抢帧
            ui.Start();
            StartFrames();     // 滚动动画用独立线程按 120fps 驱动（WM_TIMER 下限 10ms，不够）

            saveTimer = new System.Windows.Forms.Timer();
            saveTimer.Interval = 700;
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveState(); };

            settle = new System.Windows.Forms.Timer();
            settle.Interval = 180;
            settle.Tick += delegate { settle.Stop(); Settle(); };

            StartClient();
            Log.Write("窗口就绪 " + Width + "x" + Height);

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
        //   a~b     : 1.00 → 1.35
        //   b~c     : 保持不变
        //   c~d     : 1.35 → 1.95
        //   ≥d      : 1.95
        const float UI_A = 160f, UI_B = 240f, UI_C = 340f, UI_D = 520f;
        const float UI_S1 = 1.35f, UI_S2 = 1.95f;

        // 正文字号（pt，直接给 Font 用）：临界处分别是 8 / 12 / 16，和上面的倍率锚点一一对应。
        // 字号不再等于固定 pt 乘倍率，1.00/1.35/1.95 直接落到这三个值上。
        const float UI_F0 = 8f, UI_F1 = 12f, UI_F2 = 16f;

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
                lock (sync) { inbox.Enqueue(d); }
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
            int width = Width - pad * 2;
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
            if (cfg.ShowMedals && m.MedalName.Length > 0)
                prefix = "[" + m.MedalName + m.MedalLevel + "] ";
            prefix += m.Name + "：";
            float pw = g.MeasureString(prefix, fName, new PointF(0, 0), NoWrap).Width + SF(2);
            if (pw > qw * 0.62f)
            {
                prefix = m.Name + "：";
                pw = g.MeasureString(prefix, fName, new PointF(0, 0), NoWrap).Width + SF(2);
            }

            float lh = g.MeasureString("测Ag", fBody, new PointF(0, 0), NoWrap).Height;
            lineH = lh;
            var lines = new List<string>();
            string body = m.Text.Length > 0 ? m.Text : " ";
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
                using (var b = new SolidBrush(m.NameColor))
                    bg.DrawString(prefix, fName, b, 0, -SF(1), NoWrap);
                using (var b = new SolidBrush(TextColor))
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
        /// 滚动动画的帧驱动。WM_TIMER 最小 10ms（≈100fps 封顶）；普通线程 Sleep 的调度精度也不行
        /// （默认 15.6ms，实测只有 57fps）。所以：先 timeBeginPeriod(1) 把系统定时精度提到 1ms，
        /// 再用独立线程按 Stopwatch 的绝对时间排帧，每帧只往 UI 线程投一次绘制。
        /// </summary>
        void StartFrames()
        {
            Native.TimeBeginPeriod(1);
            frameRun = true;
            frameThread = new Thread(FrameLoop);
            frameThread.IsBackground = true;
            frameThread.Priority = ThreadPriority.Highest;
            frameThread.Start();
        }

        void FrameLoop()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long step = System.Diagnostics.Stopwatch.Frequency / frameHz;
            int lastHz = frameHz;
            long next = 0;
            while (frameRun)
            {
                if (!scrolling)
                {
                    next = 0;
                    Thread.Sleep(4);        // 不动画时不排帧
                    continue;
                }
                if (frameHz != lastHz)      // 降过档就按新帧率重排
                {
                    lastHz = frameHz;
                    step = System.Diagnostics.Stopwatch.Frequency / frameHz;
                    next = 0;
                }
                long now = sw.ElapsedTicks;
                if (next == 0 || now - next > step * 4) next = now;
                if (now < next) { Thread.SpinWait(60); continue; }
                next += step;
                loopTicks++;
                if (Interlocked.Exchange(ref framePosted, 1) == 0)
                {
                    try { BeginInvoke((MethodInvoker)FrameTick); }
                    catch { Interlocked.Exchange(ref framePosted, 0); }
                }
            }
        }

        void StopFrames()
        {
            frameRun = false;
            Native.TimeEndPeriod(1);
        }

        void FrameTick()
        {
            Interlocked.Exchange(ref framePosted, 0);
            AnimateScroll();
            Tick();

            // 自动降档：帧耗时接近预算（180fps 是 5.56ms）就退一档，宁可少几帧也别掉帧
            if (frameHz > 120)
            {
                frameCostSum += SurfaceForm.LastFrameMs;
                frameCostN++;
                if (frameCostN >= frameHz * 2)      // 每 2 秒评估一次
                {
                    double avg = frameCostSum / frameCostN;
                    double budget = 1000.0 / frameHz;
                    if (avg > budget * 0.9)
                    {
                        int nextHz = frameHz >= 180 ? 144 : 120;
                        Log.Write("帧耗时 " + Math.Round(avg, 1) + "ms 超出 " + frameHz + "fps 预算，降到 " + nextHz + "fps");
                        frameHz = nextHz;
                    }
                    frameCostSum = 0;
                    frameCostN = 0;
                }
            }

            if (Environment.GetEnvironmentVariable("BILIDANMAKU_PERF") == "1")
            {
                fpsFrames++;
                fpsCost += SurfaceForm.LastFrameMs;
                int now = Environment.TickCount;
                if (fpsAt == 0) fpsAt = now;
                else if (now - fpsAt >= 1000)
                {
                    Log.Write("fps=" + fpsFrames + " loop=" + loopTicks + " (" + (now - fpsAt) + "ms) avg=" + Math.Round(fpsCost / Math.Max(1, fpsFrames), 1) + "ms");
                    fpsFrames = 0;
                    fpsCost = 0;
                    loopTicks = 0;
                    fpsAt = now;
                }
            }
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
                    int width = Width - pad * 2;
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

            if (fpsFrames > 0) { fpsFrames = 0; fpsCost = 0; fpsAt = 0; loopTicks = 0; }   // 统计按动画段重算，不把空闲时间算进去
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

        void OnSubmit(string text)
        {
            if (text.Length == 0) return;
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

        void OpenSettings()
        {
            using (var f = new SettingsForm(cfg))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
            }
            ApplySettings();
        }

        void ApplySettings()
        {
            TopMost = cfg.TopMost;
            BuildFonts();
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
            Activate();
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

        void SaveState()
        {
            if (WindowState != FormWindowState.Normal) return;
            cfg.X = (int)Math.Round(Left / s);
            cfg.Y = (int)Math.Round(Top / s);
            cfg.W = (int)Math.Round(Width / s);
            cfg.H = (int)Math.Round(Height / s);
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
            StopFrames();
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
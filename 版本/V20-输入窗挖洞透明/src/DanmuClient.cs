using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
using System.Threading;

namespace BiliDanmaku
{
    /// <summary>消息类型：普通弹幕 / 入场 / 礼物 / 舰长 / 醒目留言</summary>
    public enum DanmakuKind { Normal, Enter, Gift, Guard, Super }

    public class Danmaku
    {
        public long Uid;
        public string Name = "";
        public string Text = "";
        public string Face = "";
        public string MedalName = "";
        public int MedalLevel;
        public bool IsAdmin;
        public Color NameColor = Color.FromArgb(0x8F, 0xD3, 0xFF);
        public DateTime At = DateTime.Now;

        // 非普通弹幕用：类型、附加信息（金额/等级）、SC 的 message_id（删除时用）
        public DanmakuKind Kind = DanmakuKind.Normal;
        public string Extra = "";
        public long MsgId;

        // 布局缓存（逐像素窗口里所有排版都自己算）
        public int LayoutWidth = -1;
        public string Prefix = "";
        public float PrefixWidth;
        public List<string> Lines;
        public List<int> LineStart;
        public float LineHeight;
        public float Height;

        // 预渲染成的小图，宽度/字体变化时重建
        public System.Drawing.Bitmap Bitmap;
        public int BitmapWidth;
        public int BitmapFont;
    }

    public class DanmuClient : IDisposable
    {
        public event Action<Danmaku> OnDanmaku;

        /// <summary>SC 被删除（超时/管理员删除）时通知，参数是 message_id</summary>
        public event Action<long> OnSuperChatDelete;
        public event Action<long> OnWatched;
        public event Action<long> OnPopularity;
        public event Action<int> OnRankCount;
        public event Action<int, string> OnState;   // 0=连接中 1=已连接 2=重连中 3=失败

        readonly long roomId;
        readonly object sendLock = new object();

        Thread loopThread;
        Thread beatThread;
        volatile bool running;
        volatile bool connected;
        volatile ClientWebSocket socket;
        DateTime lastRecv = DateTime.MinValue;
        DateTime lastBeat = DateTime.MinValue;
        int dmCount;

        public DanmuClient(long realRoomId) { roomId = realRoomId; }

        public long RoomId { get { return roomId; } }

        public void Start()
        {
            if (running) return;
            running = true;
            loopThread = new Thread(Loop);
            loopThread.IsBackground = true;
            loopThread.Name = "danmu-loop";
            loopThread.Start();

            beatThread = new Thread(Beat);
            beatThread.IsBackground = true;
            beatThread.Name = "danmu-beat";
            beatThread.Start();
        }

        public void Dispose()
        {
            running = false;
            connected = false;
            try { if (socket != null) socket.Abort(); } catch { }
            try { if (loopThread != null) loopThread.Join(1500); } catch { }
        }

        void State(int code, string text)
        {
            var h = OnState;
            if (h != null) { try { h(code, text); } catch { } }
        }

        void Loop()
        {
            int attempt = 0;
            while (running)
            {
                State(0, "连接中…");
                DateTime opened = DateTime.UtcNow;
                try
                {
                    // 没开播的时候 B 站会直接把连接踢掉，这里先判断一下，
                    // 免得界面一直卡在"连接中"
                    var room = BiliApi.GetRoom(roomId);
                    if (room != null && room.LiveStatus == 0)
                    {
                        State(3, "未开播，等待开播…");
                        if (!SleepSeconds(20)) break;
                        continue;
                    }

                    // 房间信息可能被主播改过短号，这里始终用真实房间号
                    var ep = BiliApi.GetEndpoint(roomId);
                    if (ep == null) throw new Exception("拿不到弹幕服务器地址");
                    Log.Write("弹幕服务器 " + ep.Host + ":" + ep.Port);

                    var c = new ClientWebSocket();
                    // ClientWebSocket 把 User-Agent / Origin 当受限头，设置失败不影响连接
                    try { c.Options.SetRequestHeader("User-Agent", Net.UserAgent); } catch { }
                    try { c.Options.SetRequestHeader("Origin", "https://live.bilibili.com"); } catch { }
                    // 不走自动代理探测，否则某些网络下会卡住几十秒
                    try { c.Options.Proxy = null; } catch { }
                    using (var cts = new CancellationTokenSource(12000))
                    {
                        c.ConnectAsync(new Uri("wss://" + ep.Host + ":" + ep.Port + "/sub"), cts.Token)
                            .GetAwaiter().GetResult();
                    }
                    Log.Write("WebSocket 已连接");

                    socket = c;
                    string auth = "{\"uid\":" + Net.Uid + ",\"roomid\":" + roomId +
                                  ",\"protover\":2,\"platform\":\"web\",\"type\":2" +
                                  (Net.Buvid3.Length > 0 ? ",\"buvid\":\"" + Net.Buvid3 + "\"" : "") +
                                  ",\"key\":\"" + ep.Token + "\"}";
                    Log.Write("发认证 uid=" + Net.Uid + " roomid=" + roomId);
                    SendPacket(c, 7, auth);

                    connected = true;
                    lastRecv = DateTime.UtcNow;
                    lastBeat = DateTime.UtcNow;
                    State(1, "已连接");

                    Receive(c);
                }
                catch (Exception ex)
                {
                    Log.Write(ex);
                }

                connected = false;
                socket = null;
                if (!running) break;

                // 连上不到 5 秒就被断开，多半是被限流了，退避要拉长，别越试越糟
                double alive = (DateTime.UtcNow - opened).TotalSeconds;
                if (alive > 30) attempt = 0;
                attempt = Math.Min(attempt + 1, 6);

                int delay;
                if (alive < 5)
                    delay = Math.Min(60, 5 << Math.Min(3, attempt - 1));   // 5 10 20 40 60
                else
                    delay = Math.Min(15, 2 + attempt);

                State(2, "掉线重连 " + delay + "s");
                if (!SleepSeconds(delay)) break;
            }
        }

        bool SleepSeconds(int sec)
        {
            for (int i = 0; i < sec * 10; i++)
            {
                if (!running) return false;
                Thread.Sleep(100);
            }
            return true;
        }

        void Receive(ClientWebSocket c)
        {
            var buf = new byte[8192];
            var ms = new MemoryStream();
            while (running && c.State == WebSocketState.Open)
            {
                var res = c.ReceiveAsync(new ArraySegment<byte>(buf), CancellationToken.None)
                           .GetAwaiter().GetResult();
                if (res.MessageType == WebSocketMessageType.Close)
                {
                    Log.Write("服务端关闭连接 status=" + res.CloseStatus + " desc=" + res.CloseStatusDescription);
                    break;
                }
                ms.Write(buf, 0, res.Count);
                if (!res.EndOfMessage) continue;

                byte[] data = ms.ToArray();
                ms.SetLength(0);
                if (ms.Capacity > 1024 * 1024) ms = new MemoryStream();
                lastRecv = DateTime.UtcNow;

                try { HandleFrame(data); }
                catch (Exception ex) { Log.Write(ex); }
            }
        }

        void Beat()
        {
            while (running)
            {
                Thread.Sleep(1000);
                if (!connected) continue;
                var c = socket;
                if (c == null) continue;

                if ((DateTime.UtcNow - lastBeat).TotalSeconds >= 30)
                {
                    lastBeat = DateTime.UtcNow;
                    SendPacket(c, 2, "");
                }
                if ((DateTime.UtcNow - lastRecv).TotalSeconds > 90)
                {
                    Log.Write("心跳超时，主动断开");
                    try { c.Abort(); } catch { }
                }
            }
        }

        void SendPacket(ClientWebSocket c, int op, string body)
        {
            if (c == null) return;
            byte[] data = Encode(op, body, 1);
            lock (sendLock)
            {
                try
                {
                    c.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, CancellationToken.None)
                     .GetAwaiter().GetResult();
                }
                catch (Exception ex) { Log.Write(ex); }
            }
        }

        static byte[] Encode(int op, string body, int ver)
        {
            byte[] payload = Encoding.UTF8.GetBytes(body ?? "");
            var b = new byte[16 + payload.Length];
            WriteBE32(b, 0, 16 + payload.Length);
            WriteBE16(b, 4, 16);
            WriteBE16(b, 6, ver);
            WriteBE32(b, 8, op);
            WriteBE32(b, 12, 1);
            Buffer.BlockCopy(payload, 0, b, 16, payload.Length);
            return b;
        }

        void HandleFrame(byte[] data)
        {
            int off = 0;
            while (off + 16 <= data.Length)
            {
                int len = ReadBE32(data, off);
                int hlen = ReadBE16(data, off + 4);
                int ver = ReadBE16(data, off + 6);
                int op = ReadBE32(data, off + 8);
                if (len < 16 || off + len > data.Length) break;

                int blen = len - hlen;
                var body = new byte[blen];
                if (blen > 0) Buffer.BlockCopy(data, off + hlen, body, 0, blen);

                Dispatch(op, ver, body);
                off += len;
            }
        }

        void Dispatch(int op, int ver, byte[] body)
        {
            if (op == 8)
            {
                var d = Json.Dict(Encoding.UTF8.GetString(body));
                long code = Json.Lng(Json.Get(d, "code"));
                Log.Write("认证回包 code=" + code);
                if (code != 0)
                    throw new Exception("弹幕服务器认证失败 code=" + code);
                return;
            }

            if (op == 3)
            {
                long pop;
                if (long.TryParse(Encoding.UTF8.GetString(body).Trim(), out pop))
                {
                    var h = OnPopularity;
                    if (h != null && pop > 0) { try { h(pop); } catch { } }
                }
                return;
            }

            if (op != 5) return;

            byte[] plain = Decompress(body);
            if (plain == null)
            {
                Log.Write("未知压缩格式，首字节=" + (body.Length > 0 ? body[0].ToString("x2") : "--"));
                return;
            }

            int off = 0;
            while (off + 16 <= plain.Length)
            {
                int len = ReadBE32(plain, off);
                int hlen = ReadBE16(plain, off + 4);
                if (len < 16 || off + len > plain.Length) break;
                int blen = len - hlen;
                if (blen > 0)
                {
                    string text = Encoding.UTF8.GetString(plain, off + hlen, blen);
                    if (text.Length > 0) OnJson(text);
                }
                off += len;
            }
        }

        static byte[] Decompress(byte[] body)
        {
            if (body.Length == 0) return body;
            if (body[0] == (byte)'{' || body[0] == (byte)'[') return body;
            if (body[0] == 0x78)
            {
                try
                {
                    using (var input = new MemoryStream(body, 2, body.Length - 2))
                    using (var ds = new DeflateStream(input, CompressionMode.Decompress))
                    using (var output = new MemoryStream())
                    {
                        ds.CopyTo(output);
                        return output.ToArray();
                    }
                }
                catch (Exception ex) { Log.Write(ex); return null; }
            }
            return null;
        }

        void OnJson(string text)
        {
            var d = Json.Dict(text);
            if (d == null) return;
            string cmd = Json.Str(Json.Get(d, "cmd"));

            if (cmd.StartsWith("DANMU_MSG"))
            {
                var dm = ParseDanmaku(d);
                if (dm != null)
                {
                    if (System.Threading.Interlocked.Increment(ref dmCount) <= 3)
                        Log.Write("收到弹幕 " + dm.Name + ": " + dm.Text);
                    var h = OnDanmaku;
                    if (h != null) { try { h(dm); } catch { } }
                }
                return;
            }

            if (cmd == "WATCHED_CHANGE")
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                long num = Json.Lng(Json.Get(data, "num"));
                var h = OnWatched;
                if (h != null && num > 0) { try { h(num); } catch { } }
                return;
            }

            if (cmd == "ONLINE_RANK_COUNT")
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                int n = Json.Int(Json.Get(data, "online_count"));
                if (n <= 0) n = Json.Int(Json.Get(data, "count"));
                var h = OnRankCount;
                if (h != null) { try { h(n); } catch { } }
                return;
            }

            if (cmd == "POPULARITY_CHANGE")
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                long v = Json.Lng(Json.Get(data, "value"));
                var h = OnPopularity;
                if (h != null && v > 0) { try { h(v); } catch { } }
                return;
            }

            // ---- 入场 / 礼物 / 舰长 / 醒目留言 ----
            if (cmd == "INTERACT_WORD")
            {
                Emit(ParseInteract(d));
                return;
            }
            if (cmd == "SEND_GIFT")
            {
                Emit(ParseGift(d));
                return;
            }
            if (cmd == "GUARD_BUY")
            {
                Emit(ParseGuard(d));
                return;
            }
            if (cmd == "SUPER_CHAT_MESSAGE")
            {
                Emit(ParseSuperChat(d));
                return;
            }
            if (cmd == "SUPER_CHAT_MESSAGE_DELETE")
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                long id = Json.Lng(Json.Get(data, "message_id"));
                if (id == 0) id = Json.Lng(Json.Get(data, "id"));
                var h = OnSuperChatDelete;
                if (h != null && id > 0) { try { h(id); } catch { } }
            }
        }

        void Emit(Danmaku dm)
        {
            if (dm == null) return;
            var h = OnDanmaku;
            if (h != null) { try { h(dm); } catch { } }
        }

        static string FixUrl(string u)
        {
            if (string.IsNullOrEmpty(u)) return "";
            return u.StartsWith("//") ? "https:" + u : u;
        }

        /// <summary>入场/关注/分享。msg_type: 1 进入, 2 关注, 3 分享</summary>
        static Danmaku ParseInteract(Dictionary<string, object> d)
        {
            try
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return null;
                int mt = Json.Int(Json.Get(data, "msg_type"));
                string verb;
                if (mt == 1) verb = "进入了直播间";
                else if (mt == 2) verb = "关注了主播";
                else if (mt == 3) verb = "分享了直播间";
                else return null;

                var dm = new Danmaku();
                dm.Kind = DanmakuKind.Enter;
                dm.Uid = Json.Lng(Json.Get(data, "uid"));
                dm.Name = Json.Str(Json.Get(data, "uname"));
                if (dm.Name.Length == 0) return null;
                dm.Text = verb;
                dm.NameColor = Color.FromArgb(150, 156, 170);
                dm.Face = FixUrl(Json.Str(Json.Get(data, "face")));
                var medal = Json.AsDict(Json.Get(data, "fans_medal"));
                if (medal != null)
                {
                    string mn = Json.Str(Json.Get(medal, "medal_name"));
                    if (mn.Length > 0) { dm.MedalName = mn; dm.MedalLevel = Json.Int(Json.Get(medal, "medal_level")); }
                }
                return dm;
            }
            catch { return null; }
        }

        /// <summary>礼物。total_coin 单位是金瓜子（1000 = 1 元）</summary>
        static Danmaku ParseGift(Dictionary<string, object> d)
        {
            try
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return null;
                var dm = new Danmaku();
                dm.Kind = DanmakuKind.Gift;
                dm.Uid = Json.Lng(Json.Get(data, "uid"));
                dm.Name = Json.Str(Json.Get(data, "uname"));
                if (dm.Name.Length == 0) return null;
                string gift = Json.Str(Json.Get(data, "giftName"));
                int num = Json.Int(Json.Get(data, "num"));
                dm.Text = "投喂 " + gift + (num > 1 ? " ×" + num : "");
                long coin = Json.Lng(Json.Get(data, "total_coin"));
                if (coin > 0) dm.Extra = "¥" + (coin / 1000.0).ToString("0.##");
                dm.NameColor = Color.FromArgb(255, 196, 120);
                dm.Face = FixUrl(Json.Str(Json.Get(data, "face")));
                var medal = Json.AsDict(Json.Get(data, "medal_info"));
                if (medal != null)
                {
                    string mn = Json.Str(Json.Get(medal, "medal_name"));
                    if (mn.Length > 0) { dm.MedalName = mn; dm.MedalLevel = Json.Int(Json.Get(medal, "medal_level")); }
                }
                return dm;
            }
            catch { return null; }
        }

        /// <summary>上舰。guard_level: 1 总督, 2 提督, 3 舰长</summary>
        static Danmaku ParseGuard(Dictionary<string, object> d)
        {
            try
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return null;
                var dm = new Danmaku();
                dm.Kind = DanmakuKind.Guard;
                dm.Uid = Json.Lng(Json.Get(data, "uid"));
                dm.Name = Json.Str(Json.Get(data, "uname"));
                if (dm.Name.Length == 0) return null;
                int lv = Json.Int(Json.Get(data, "guard_level"));
                string gl = lv == 1 ? "总督" : lv == 2 ? "提督" : "舰长";
                int num = Json.Int(Json.Get(data, "num"));
                if (num <= 0) num = 1;
                dm.Text = "开通了 " + gl + (num > 1 ? " ×" + num : "");
                long price = Json.Lng(Json.Get(data, "price"));
                if (price > 0) dm.Extra = "¥" + (price / 1000.0).ToString("0.#");
                dm.NameColor = Color.FromArgb(214, 170, 255);
                return dm;
            }
            catch { return null; }
        }

        /// <summary>醒目留言。price 单位是元</summary>
        static Danmaku ParseSuperChat(Dictionary<string, object> d)
        {
            try
            {
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return null;
                var dm = new Danmaku();
                dm.Kind = DanmakuKind.Super;
                var ui = Json.AsDict(Json.Get(data, "user_info"));
                if (ui != null)
                {
                    dm.Uid = Json.Lng(Json.Get(ui, "uid"));
                    dm.Name = Json.Str(Json.Get(ui, "uname"));
                    dm.Face = FixUrl(Json.Str(Json.Get(ui, "face")));
                    if (dm.Name.Length == 0)
                    {
                        var b = Json.AsDict(Json.Get(ui, "base"));
                        dm.Name = Json.Str(Json.Get(b, "name"));
                        if (dm.Face.Length == 0) dm.Face = FixUrl(Json.Str(Json.Get(b, "face")));
                    }
                }
                if (dm.Name.Length == 0) return null;
                dm.Text = Json.Str(Json.Get(data, "message"));
                if (dm.Text.Length > 300) dm.Text = dm.Text.Substring(0, 300);
                int price = Json.Int(Json.Get(data, "price"));
                if (price > 0) dm.Extra = "¥" + price;
                dm.MsgId = Json.Lng(Json.Get(data, "message_id"));
                if (dm.MsgId == 0) dm.MsgId = Json.Lng(Json.Get(data, "id"));
                dm.NameColor = Color.FromArgb(255, 140, 180);
                return dm;
            }
            catch { return null; }
        }

        static Danmaku ParseDanmaku(Dictionary<string, object> d)
        {
            try
            {
                var info = Json.AsArr(Json.Get(d, "info"));
                if (info == null || info.Length < 3) return null;

                var dm = new Danmaku();
                dm.Text = Json.Str(info[1]);
                if (dm.Text.Length > 300) dm.Text = dm.Text.Substring(0, 300);

                var user = Json.AsArr(info[2]);
                if (user != null)
                {
                    if (user.Length > 0) dm.Uid = Json.Lng(user[0]);
                    if (user.Length > 1) dm.Name = Json.Str(user[1]);
                    if (user.Length > 2) dm.IsAdmin = Json.Bool(user[2]);
                }

                if (info.Length > 3)
                {
                    var medal = Json.AsArr(info[3]);
                    if (medal != null && medal.Length > 1)
                    {
                        string mn = Json.Str(medal[1]);
                        if (mn.Length > 0) { dm.MedalName = mn; dm.MedalLevel = Json.Int(medal[0]); }
                    }
                }

                // 新版结构：info[0][15].user.base.{face,name,name_color_str}
                var arr0 = Json.AsArr(info[0]);
                if (arr0 != null && arr0.Length > 15)
                {
                    var o15 = Json.AsDict(arr0[15]);
                    var u = Json.AsDict(Json.Get(o15, "user"));
                    var b = Json.AsDict(Json.Get(u, "base"));
                    if (b != null)
                    {
                        string face = Json.Str(Json.Get(b, "face"));
                        if (face.Length > 0)
                        {
                            if (face.StartsWith("//")) face = "https:" + face;
                            dm.Face = face;
                        }
                        if (dm.Name.Length == 0) dm.Name = Json.Str(Json.Get(b, "name"));
                        string col = Json.Str(Json.Get(b, "name_color_str"));
                        Color c2 = ParseColor(col);
                        if (c2 != Color.Empty) dm.NameColor = c2;
                    }
                }

                if (dm.Name.Length == 0) dm.Name = "观众";
                return dm;
            }
            catch { return null; }
        }

        static Color ParseColor(string hex)
        {
            try
            {
                if (string.IsNullOrEmpty(hex) || hex[0] != '#') return Color.Empty;
                int v = Convert.ToInt32(hex.Substring(1), 16);
                return Color.FromArgb(255, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
            }
            catch { return Color.Empty; }
        }

        static int ReadBE32(byte[] b, int i)
        {
            return (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
        }

        static int ReadBE16(byte[] b, int i) { return (b[i] << 8) | b[i + 1]; }

        static void WriteBE32(byte[] b, int i, int v)
        {
            b[i] = (byte)(v >> 24); b[i + 1] = (byte)(v >> 16); b[i + 2] = (byte)(v >> 8); b[i + 3] = (byte)v;
        }

        static void WriteBE16(byte[] b, int i, int v) { b[i] = (byte)(v >> 8); b[i + 1] = (byte)v; }
    }
}

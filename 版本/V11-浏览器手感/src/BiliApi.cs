using System;
using System.Collections.Generic;

namespace BiliDanmaku
{
    public class RoomInfo
    {
        public long RoomId;
        public long ShortId;
        public long Uid;
        public int LiveStatus;
        public string Title = "";
        public string Uname = "";
    }

    public class DanmuEndpoint
    {
        public string Host = "";
        public int Port = 443;
        public string Token = "";
    }

    static class BiliApi
    {
        public static RoomInfo GetRoom(long anyId)
        {
            try
            {
                string url = "https://api.live.bilibili.com/room/v1/Room/get_info?room_id=" + anyId;
                var d = Json.Dict(Net.Get(url, 8000));
                if (Json.Lng(Json.Get(d, "code")) != 0) return null;
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return null;

                var r = new RoomInfo();
                r.RoomId = Json.Lng(Json.Get(data, "room_id"));
                r.ShortId = Json.Lng(Json.Get(data, "short_id"));
                r.Uid = Json.Lng(Json.Get(data, "uid"));
                r.LiveStatus = Json.Int(Json.Get(data, "live_status"));
                r.Title = Json.Str(Json.Get(data, "title"));
                return r;
            }
            catch (Exception ex) { Log.Write(ex); return null; }
        }

        public static DanmuEndpoint GetEndpoint(long realRoomId)
        {
            try
            {
                var par = new Dictionary<string, string>();
                par["id"] = realRoomId.ToString();
                par["type"] = "0";
                string query = Wbi.Sign(par);
                string url = "https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo?" + query;
                var d = Json.Dict(Net.Get(url, 8000));
                long code = Json.Lng(Json.Get(d, "code"));
                if (code != 0)
                {
                    Log.Write("getDanmuInfo code=" + code + " msg=" + Json.Str(Json.Get(d, "message")));
                    Wbi.RefreshKey(true);
                    query = Wbi.Sign(par);
                    d = Json.Dict(Net.Get(url.Split('?')[0] + "?" + query, 8000));
                    if (Json.Lng(Json.Get(d, "code")) != 0) return null;
                }
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return null;

                var ep = new DanmuEndpoint();
                ep.Token = Json.Str(Json.Get(data, "token"));
                var hosts = Json.AsArr(Json.Get(data, "host_list"));
                if (hosts != null && hosts.Length > 0)
                {
                    var h = Json.AsDict(hosts[0]);
                    ep.Host = Json.Str(Json.Get(h, "host"));
                    ep.Port = Json.Int(Json.Get(h, "wss_port"));
                    if (ep.Port <= 0) ep.Port = 443;
                }
                if (ep.Host.Length == 0 || ep.Token.Length == 0) return null;
                return ep;
            }
            catch (Exception ex) { Log.Write(ex); return null; }
        }

        /// <summary>发送弹幕，需要登录 Cookie</summary>
        public static string SendDanmaku(long realRoomId, string text)
        {
            try
            {
                if (Net.Buvid3.Length == 0) Wbi.Prepare();
                string rnd = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds / 1000).ToString();
                var body = new Dictionary<string, string>();
                body["color"] = "16777215";
                body["fontsize"] = "25";
                body["mode"] = "1";
                body["msg"] = text;
                body["rnd"] = rnd;
                body["roomid"] = realRoomId.ToString();
                body["csrf"] = AppConfigStatic.Jct;
                body["csrf_token"] = AppConfigStatic.Jct;

                var parts = new List<string>();
                foreach (var kv in body)
                    parts.Add(Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value));

                string json = Net.Post("https://api.live.bilibili.com/msg/send", string.Join("&", parts.ToArray()), 8000);
                var d = Json.Dict(json);
                long code = Json.Lng(Json.Get(d, "code"));
                string msg = Json.Str(Json.Get(d, "message"));
                Log.Write("发弹幕 房间=" + realRoomId + " code=" + code + " msg=" + msg);
                if (code == 0) return null;

                if (code == -101) return "登录已失效，请在设置里重新扫码";
                if (code == -111 || code == -352) return "被 B 站风控拦下了，过一会儿再试";
                if (code == 1003212) return "发得太快了，等几秒";
                if (code == 10030) return "内容不合规，换个说法";
                if (msg.Length == 0) msg = "发送失败(" + code + ")";
                return msg;
            }
            catch (Exception ex) { Log.Write(ex); return "网络错误：" + ex.Message; }
        }

        public static string Sha1(string text)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                byte[] h = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text));
                var sb = new System.Text.StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }

    /// <summary>供 BiliApi 读取当前登录信息的最小桥接</summary>
    static class AppConfigStatic
    {
        public static string Jct = "";
    }
}

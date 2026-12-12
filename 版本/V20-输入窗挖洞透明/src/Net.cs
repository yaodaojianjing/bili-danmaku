using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace BiliDanmaku
{
    static class Net
    {
        public const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        public static string Buvid3 = "";
        public static string Buvid4 = "";
        public static string Cookie = "";   // 登录后附加
        public static long Uid = 0;         // 登录用户的 uid，弹幕认证要用

        static Net()
        {
            ServicePointManager.SecurityProtocol =
                SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            ServicePointManager.DefaultConnectionLimit = 16;
            ServicePointManager.Expect100Continue = false;
        }

        public static string CookieHeader()
        {
            var sb = new StringBuilder();
            if (Buvid3.Length > 0) sb.Append("buvid3=").Append(Buvid3).Append("; ");
            if (Buvid4.Length > 0) sb.Append("buvid4=").Append(Buvid4).Append("; ");
            if (Cookie.Length > 0) sb.Append(Cookie);
            return sb.ToString().Trim();
        }

        public static string Get(string url, int timeoutMs)
        {
            string ignored;
            return GetWithHeaders(url, out ignored, timeoutMs);
        }

        public static string GetWithHeaders(string url, out string setCookie)
        {
            return GetWithHeaders(url, out setCookie, 10000);
        }

        public static string GetWithHeaders(string url, out string setCookie, int timeoutMs)
        {
            setCookie = "";
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Referer = "https://live.bilibili.com/";
            req.Accept = "application/json, text/plain, */*";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            string ck = CookieHeader();
            if (ck.Length > 0) req.Headers["Cookie"] = ck;

            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                try { setCookie = resp.Headers["Set-Cookie"] ?? ""; } catch { }
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }

        public static string Get(string url, Dictionary<string, string> extraHeaders, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Referer = "https://live.bilibili.com/";
            req.Accept = "application/json, text/plain, */*";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            string ck = CookieHeader();
            if (ck.Length > 0) req.Headers["Cookie"] = ck;
            if (extraHeaders != null)
                foreach (var kv in extraHeaders) req.Headers[kv.Key] = kv.Value;

            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        public static string Post(string url, string body, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.UserAgent = UserAgent;
            req.Referer = "https://live.bilibili.com/";
            req.ContentType = "application/x-www-form-urlencoded";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            string ck = CookieHeader();
            if (ck.Length > 0) req.Headers["Cookie"] = ck;

            byte[] data = Encoding.UTF8.GetBytes(body ?? "");
            req.ContentLength = data.Length;
            using (var s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        public static byte[] GetBytes(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = UserAgent;
            req.Referer = "https://live.bilibili.com/";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var ms = new MemoryStream())
            {
                using (var s = resp.GetResponseStream()) s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        public static string Md5(string text)
        {
            using (var md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes(text));
                var sb = new StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }

    /// <summary>B 站 WBI 签名：getDanmuInfo 现在必须带 w_rid</summary>
    static class Wbi
    {
        static readonly int[] Tab =
        {
            46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35,
            27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13,
            37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4,
            22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52
        };

        static string mixin = "";
        static DateTime mixinAt = DateTime.MinValue;

        public static void Prepare()
        {
            if (Net.Buvid3.Length == 0)
            {
                try
                {
                    var d = Json.Dict(Net.Get("https://api.bilibili.com/x/frontend/finger/spi", 8000));
                    var data = Json.AsDict(Json.Get(d, "data"));
                    Net.Buvid3 = Json.Str(Json.Get(data, "b_3"));
                    Net.Buvid4 = Json.Str(Json.Get(data, "b_4"));
                }
                catch (Exception ex) { Log.Write(ex); }
            }
            RefreshKey(false);
        }

        public static void RefreshKey(bool force)
        {
            if (!force && mixin.Length > 0 && (DateTime.UtcNow - mixinAt).TotalHours < 6) return;
            try
            {
                var d = Json.Dict(Net.Get("https://api.bilibili.com/x/web-interface/nav", 8000));
                var data = Json.AsDict(Json.Get(d, "data"));
                var wbi = Json.AsDict(Json.Get(data, "wbi_img"));
                string img = Json.Str(Json.Get(wbi, "img_url"));
                string sub = Json.Str(Json.Get(wbi, "sub_url"));
                string raw = FileKey(img) + FileKey(sub);
                if (raw.Length < 64) return;
                var sb = new StringBuilder();
                foreach (int i in Tab) sb.Append(raw[i]);
                mixin = sb.ToString().Substring(0, 32);
                mixinAt = DateTime.UtcNow;
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        static string FileKey(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            int slash = url.LastIndexOf('/');
            string name = slash >= 0 ? url.Substring(slash + 1) : url;
            int dot = name.IndexOf('.');
            return dot >= 0 ? name.Substring(0, dot) : name;
        }

        static string Clean(string v)
        {
            if (v == null) return "";
            var sb = new StringBuilder(v.Length);
            foreach (char c in v)
                if (c != '!' && c != '\'' && c != '(' && c != ')' && c != '*') sb.Append(c);
            return sb.ToString();
        }

        public static string Sign(Dictionary<string, string> par)
        {
            if (mixin.Length == 0) RefreshKey(true);
            var p = new Dictionary<string, string>(par);
            p["wts"] = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds).ToString();

            var keys = new List<string>(p.Keys);
            keys.Sort(StringComparer.Ordinal);

            var sb = new StringBuilder();
            foreach (string k in keys)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(Clean(p[k])));
            }
            string query = sb.ToString();
            string rid = Net.Md5(query + mixin);
            return query + "&w_rid=" + rid;
        }
    }
}

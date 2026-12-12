using System;
using System.Collections.Generic;
using System.Text;

namespace BiliDanmaku
{
    public class QrLoginSession
    {
        public string Url = "";
        public string Key = "";
    }

    /// <summary>B 站扫码登录：申请二维码 + 轮询结果</summary>
    public static class BiliLogin
    {
        public static QrLoginSession Generate()
        {
            try
            {
                var d = Json.Dict(Net.Get("https://passport.bilibili.com/x/passport-login/web/qrcode/generate", 10000));
                if (Json.Lng(Json.Get(d, "code")) != 0) return null;
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return null;
                var s = new QrLoginSession();
                s.Url = Json.Str(Json.Get(data, "url"));
                s.Key = Json.Str(Json.Get(data, "qrcode_key"));
                if (s.Url.Length == 0 || s.Key.Length == 0) return null;
                return s;
            }
            catch (Exception ex) { Log.Write(ex); return null; }
        }

        // 0=成功 1=等待扫码 2=已扫码待确认 3=二维码过期 -1=出错
        public static int Poll(string key, out string sessData, out string biliJct, out long uid)
        {
            sessData = ""; biliJct = ""; uid = 0;
            try
            {
                string setCookie;
                string body = Net.GetWithHeaders(
                    "https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key=" +
                    Uri.EscapeDataString(key) + "&source=main-fe-header", out setCookie);

                var d = Json.Dict(body);
                if (Json.Lng(Json.Get(d, "code")) != 0) return -1;
                var data = Json.AsDict(Json.Get(d, "data"));
                if (data == null) return -1;

                int code = Json.Int(Json.Get(data, "code"));
                if (code == 86101) return 1;
                if (code == 86090) return 2;
                if (code == 86038) return 3;
                if (code != 0) return -1;

                ParseCookies(setCookie, ref sessData, ref biliJct, ref uid);
                // 有些情况下只在跳转地址里带 cookie
                if (sessData.Length == 0)
                    ParseCookies(Json.Str(Json.Get(data, "url")), ref sessData, ref biliJct, ref uid);
                return sessData.Length > 0 ? 0 : -1;
            }
            catch (Exception ex) { Log.Write(ex); return -1; }
        }

        static void ParseCookies(string raw, ref string sess, ref string jct, ref long uid)
        {
            if (string.IsNullOrEmpty(raw)) return;
            // .NET 会把多条 Set-Cookie 用逗号拼在一起，而 Expires 里本身就带逗号，
            // 所以不能简单按分号拆，直接在整串里找 名字=值。
            var rx = new System.Text.RegularExpressions.Regex(
                @"(?:^|[;,\s])(SESSDATA|bili_jct|DedeUserID)=([^;,\s]+)");
            foreach (System.Text.RegularExpressions.Match m in rx.Matches(raw))
            {
                string k = m.Groups[1].Value;
                string v = m.Groups[2].Value;
                if (k == "SESSDATA" && sess.Length == 0) sess = v;
                else if (k == "bili_jct" && jct.Length == 0) jct = v;
                else if (k == "DedeUserID")
                {
                    long t;
                    if (long.TryParse(v, out t)) uid = t;
                }
            }
        }

        /// <summary>用 cookie 查自己的昵称，顺便验证登录态是否有效</summary>
        public static string FetchUname(long uid)
        {
            try
            {
                var d = Json.Dict(Net.Get("https://api.bilibili.com/x/web-interface/nav", 8000));
                if (Json.Lng(Json.Get(d, "code")) != 0) return "";
                var data = Json.AsDict(Json.Get(d, "data"));
                return Json.Str(Json.Get(data, "uname"));
            }
            catch { return ""; }
        }
    }
}

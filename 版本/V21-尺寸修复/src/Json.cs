using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace BiliDanmaku
{
    static class Json
    {
        static readonly JavaScriptSerializer Ser = new JavaScriptSerializer();

        static Json()
        {
            Ser.MaxJsonLength = 8 * 1024 * 1024;
            Ser.RecursionLimit = 200;
        }

        public static Dictionary<string, object> Dict(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try { return Ser.DeserializeObject(json) as Dictionary<string, object>; }
            catch { return null; }
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v = null;
            if (d != null) d.TryGetValue(key, out v);
            return v;
        }

        public static Dictionary<string, object> AsDict(object o) { return o as Dictionary<string, object>; }
        public static object[] AsArr(object o) { return o as object[]; }

        public static string Str(object o) { return o == null ? "" : Convert.ToString(o); }

        public static long Lng(object o)
        {
            if (o == null) return 0;
            try { return Convert.ToInt64(o); }
            catch { return 0; }
        }

        public static int Int(object o) { return (int)Lng(o); }

        /// <summary>键不存在时用默认值（bool 的 0/缺失 不能当成 false）</summary>
        public static bool BoolOr(object o, bool def)
        {
            if (o == null) return def;
            try { return Convert.ToBoolean(o); }
            catch { return def; }
        }

        public static double Dbl(object o)
        {
            if (o == null) return 0;
            try { return Convert.ToDouble(o); }
            catch { return 0; }
        }

        public static bool Bool(object o)
        {
            if (o == null) return false;
            try { return Convert.ToBoolean(o); }
            catch { return false; }
        }

        public static string Serialize(object o)
        {
            try { return Ser.Serialize(o); }
            catch { return "{}"; }
        }
    }
}

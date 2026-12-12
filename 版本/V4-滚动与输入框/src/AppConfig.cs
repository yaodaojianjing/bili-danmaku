using System;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace BiliDanmaku
{
    public class AppConfig
    {
        public long RoomId = 0;
        public int X = -1;
        public int Y = -1;
        public int W = 380;
        public int H = 560;
        public int Opacity = 92;      // 背景不透明度，文字不受影响
        public int FontSize = 11;
        public bool TopMost = true;
        public bool ShowAvatars = true;
        public bool ShowMedals = true;
        public bool StartWithWindows = false;

        // 登录态（扫码登录后写入）
        public string SessData = "";
        public string BiliJct = "";
        public long Uid = 0;
        public string Uname = "";

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "BiliDanmaku";

        static string FilePath { get { return Path.Combine(Log.Dir, "config.json"); } }

        public static AppConfig Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new AppConfig();
                var d = Json.Dict(File.ReadAllText(FilePath, Encoding.UTF8));
                if (d == null) return new AppConfig();
                var c = new AppConfig();
                c.RoomId = Json.Lng(Json.Get(d, "RoomId"));
                c.X = Json.Int(Json.Get(d, "X"));
                c.Y = Json.Int(Json.Get(d, "Y"));
                c.W = Json.Int(Json.Get(d, "W"));
                c.H = Json.Int(Json.Get(d, "H"));
                c.Opacity = Json.Int(Json.Get(d, "Opacity"));
                c.FontSize = Json.Int(Json.Get(d, "FontSize"));
                c.TopMost = Json.Bool(Json.Get(d, "TopMost"));
                c.ShowAvatars = Json.Bool(Json.Get(d, "ShowAvatars"));
                c.ShowMedals = Json.Bool(Json.Get(d, "ShowMedals"));
                c.StartWithWindows = Json.Bool(Json.Get(d, "StartWithWindows"));
                c.SessData = Json.Str(Json.Get(d, "SessData"));
                c.BiliJct = Json.Str(Json.Get(d, "BiliJct"));
                c.Uid = Json.Lng(Json.Get(d, "Uid"));
                c.Uname = Json.Str(Json.Get(d, "Uname"));

                if (c.W < 160) c.W = 380;
                if (c.H < 100) c.H = 540;
                if (c.Opacity < 25 || c.Opacity > 100) c.Opacity = 92;
                if (c.FontSize < 8 || c.FontSize > 20) c.FontSize = 11;
                return c;
            }
            catch { return new AppConfig(); }
        }

        public void Save()
        {
            try { File.WriteAllText(FilePath, Json.Serialize(this), Encoding.UTF8); }
            catch (Exception ex) { Log.Write(ex); }
        }

        public void ApplyStartup()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (StartWithWindows)
                        k.SetValue(RunName, "\"" + System.Windows.Forms.Application.ExecutablePath + "\"");
                    else if (k.GetValue(RunName) != null)
                        k.DeleteValue(RunName);
                }
            }
            catch (Exception ex) { Log.Write(ex); }
        }
    }
}

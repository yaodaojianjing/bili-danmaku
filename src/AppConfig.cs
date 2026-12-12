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

        // 消息类型开关（默认全开）
        public bool ShowEnter = true, ShowGift = true, ShowGuard = true, ShowSuper = true;

        // 缩放临界值（逻辑像素）、两个倍率、三个字号锚点（pt）—— 设置界面可改
        public int ScaleA = DefA, ScaleB = DefB, ScaleC = DefC, ScaleD = DefD;
        public double ScaleS1 = DefS1, ScaleS2 = DefS2;
        public double FontP0 = DefF0, FontP1 = DefF1, FontP2 = DefF2;

        // 出厂默认值
        public const int DefA = 160, DefB = 240, DefC = 340, DefD = 520;
        public const double DefS1 = 1.35, DefS2 = 1.95;
        public const double DefF0 = 8, DefF1 = 12, DefF2 = 16;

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
                c.ShowEnter = Json.BoolOr(Json.Get(d, "ShowEnter"), true);
                c.ShowGift = Json.BoolOr(Json.Get(d, "ShowGift"), true);
                c.ShowGuard = Json.BoolOr(Json.Get(d, "ShowGuard"), true);
                c.ShowSuper = Json.BoolOr(Json.Get(d, "ShowSuper"), true);
                c.ScaleA = Json.Int(Json.Get(d, "ScaleA"));
                c.ScaleB = Json.Int(Json.Get(d, "ScaleB"));
                c.ScaleC = Json.Int(Json.Get(d, "ScaleC"));
                c.ScaleD = Json.Int(Json.Get(d, "ScaleD"));
                c.ScaleS1 = Json.Dbl(Json.Get(d, "ScaleS1"));
                c.ScaleS2 = Json.Dbl(Json.Get(d, "ScaleS2"));
                c.FontP0 = Json.Dbl(Json.Get(d, "FontP0"));
                c.FontP1 = Json.Dbl(Json.Get(d, "FontP1"));
                c.FontP2 = Json.Dbl(Json.Get(d, "FontP2"));
                c.SessData = Json.Str(Json.Get(d, "SessData"));
                c.BiliJct = Json.Str(Json.Get(d, "BiliJct"));
                c.Uid = Json.Lng(Json.Get(d, "Uid"));
                c.Uname = Json.Str(Json.Get(d, "Uname"));

                if (c.Opacity < 25 || c.Opacity > 100) c.Opacity = 92;
                if (c.FontSize < 8 || c.FontSize > 20) c.FontSize = 11;
                c.NormalizeScale();
                // 尺寸兜底：最小化时被误存成"最小尺寸"的情况要认出来，否则下次启动窗口缩成一条
                int minW = Math.Max(120, c.ScaleA);
                if (c.W < minW) c.W = 380;
                if (c.H < 130) c.H = 540;
                if (c.W <= minW + 4 && c.H <= 140) { c.W = 380; c.H = 560; }
                return c;
            }
            catch { return new AppConfig(); }
        }

        /// <summary>临界值/倍率/字号锚点不合法就整组回退到出厂默认，避免坏配置把窗口搞乱</summary>
        public void NormalizeScale()
        {
            bool ok = ScaleA >= 120 && ScaleB - ScaleA >= 20 && ScaleC - ScaleB >= 20 && ScaleD - ScaleC >= 20
                      && ScaleD <= 8000
                      && ScaleS1 >= 1.02 && ScaleS2 - ScaleS1 >= 0.05 && ScaleS2 <= 4.0
                      && FontP0 >= 4 && FontP1 - FontP0 >= 0.5 && FontP2 - FontP1 >= 0.5 && FontP2 <= 40;
            if (ok) return;
            ScaleA = DefA; ScaleB = DefB; ScaleC = DefC; ScaleD = DefD;
            ScaleS1 = DefS1; ScaleS2 = DefS2;
            FontP0 = DefF0; FontP1 = DefF1; FontP2 = DefF2;
        }

        public void ResetScale()
        {
            ScaleA = DefA; ScaleB = DefB; ScaleC = DefC; ScaleD = DefD;
            ScaleS1 = DefS1; ScaleS2 = DefS2;
        }

        public void ResetFont()
        {
            FontP0 = DefF0; FontP1 = DefF1; FontP2 = DefF2;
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

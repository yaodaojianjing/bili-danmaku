using System;
using System.IO;
using System.Text;

namespace BiliDanmaku
{
    static class Log
    {
        static readonly object sync = new object();
        static string dir;

        /// <summary>
        /// 数据目录。优先 %APPDATA%，不可写就退到程序目录旁的 BiliDanmakuData，
        /// 再不行退到 %TEMP%，保证配置和日志一定落得下来。
        /// </summary>
        public static string Dir
        {
            get
            {
                if (dir != null) return dir;

                string over = Environment.GetEnvironmentVariable("BILIDANMAKU_HOME");
                if (!string.IsNullOrEmpty(over))
                {
                    dir = over;
                    try { Directory.CreateDirectory(dir); } catch { }
                    return dir;
                }

                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string exeDir = Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath);
                string temp = Path.GetTempPath();

                // 优先放程序旁边（便携、行为可预测），不可写再退 APPDATA / TEMP
                dir = Probe(Path.Combine(exeDir, "BiliDanmakuData"))
                   ?? Probe(Path.Combine(appData, "BiliDanmaku"))
                   ?? Probe(Path.Combine(temp, "BiliDanmaku"))
                   ?? temp;
                return dir;
            }
        }

        static string Probe(string d)
        {
            try
            {
                Directory.CreateDirectory(d);
                string probe = Path.Combine(d, ".write-test");
                File.WriteAllText(probe, "x", Encoding.UTF8);
                File.Delete(probe);
                return d;
            }
            catch { return null; }
        }

        public static void Write(string msg)
        {
            try
            {
                lock (sync)
                {
                    string f = Path.Combine(Dir, "log.txt");
                    if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024) File.Delete(f);
                    File.AppendAllText(f, DateTime.Now.ToString("MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        public static void Write(Exception ex)
        {
            if (ex == null) return;
            Write(ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);
        }
    }
}

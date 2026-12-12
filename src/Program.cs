using System;
using System.Threading;
using System.Windows.Forms;

namespace BiliDanmaku
{
    static class Program
    {
        static EventWaitHandle showEvent;

        [STAThread]
        static void Main()
        {
            // 用命名事件做单实例：第二次启动不再弹"已经在运行"，而是把已有窗口叫到前面
            bool isFirst;
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "BiliDanmaku_Show_v1", out isFirst);
            if (!isFirst)
            {
                try { showEvent.Set(); } catch { }
                Thread.Sleep(250);
                return;
            }
            // 上次运行留下的未消费信号会让 watcher 在启动瞬间就调 ShowFromTray，
            // 那时窗口还没初始化完，尺寸会被算错 —— 先清掉
            try { showEvent.Reset(); } catch { }

            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write(e.ExceptionObject as Exception); };

            var cfg = AppConfig.Load();
            Log.Write("启动，房间=" + cfg.RoomId);

            if (cfg.RoomId <= 0)
            {
                using (var setup = new SettingsForm(cfg))
                {
                    if (setup.ShowDialog() != DialogResult.OK) return;
                }
            }

            var form = new OverlayForm(cfg);

            var watcher = new Thread(delegate()
            {
                while (true)
                {
                    try { showEvent.WaitOne(); } catch { return; }
                    try { form.BeginInvoke((Action)delegate { form.ShowFromTray(); }); } catch { }
                }
            });
            watcher.IsBackground = true;
            watcher.Name = "show-watcher";
            watcher.Start();

            Application.Run(form);
        }
    }
}

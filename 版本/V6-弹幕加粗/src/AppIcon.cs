using System;
using System.Drawing;
using System.IO;

namespace BiliDanmaku
{
    static class AppIcon
    {
        const string Data =
        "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";

        static Icon frame;

        public static Icon Frame
        {
            get
            {
                if (frame != null) return frame;
                try
                {
                    byte[] raw = Convert.FromBase64String(Data);
                    using (var ms = new MemoryStream(raw)) frame = new Icon(ms);
                }
                catch { frame = SystemIcons.Application; }
                return frame;
            }
        }
    }
}

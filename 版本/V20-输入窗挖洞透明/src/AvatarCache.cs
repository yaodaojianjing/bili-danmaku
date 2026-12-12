using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Threading;

namespace BiliDanmaku
{
    /// <summary>头像内存 + 磁盘两级缓存，限制并发下载</summary>
    public class AvatarCache
    {
        readonly object sync = new object();
        readonly Dictionary<long, Bitmap> mem = new Dictionary<long, Bitmap>();
        readonly HashSet<long> busy = new HashSet<long>();
        readonly Dictionary<long, string> pending = new Dictionary<long, string>();
        readonly SemaphoreSlim gate = new SemaphoreSlim(3);
        int workers = 0;

        public event Action Updated;

        public const int Pixel = 64;

        static string CacheDir
        {
            get
            {
                string d = Path.Combine(Log.Dir, "avatars");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }

        public Bitmap Get(long uid, string url)
        {
            if (uid <= 0) return null;
            lock (sync)
            {
                Bitmap b;
                if (mem.TryGetValue(uid, out b)) return b;
            }

            string file = Path.Combine(CacheDir, uid + ".png");
            if (File.Exists(file))
            {
                try
                {
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read))
                    using (var tmp = (Bitmap)Image.FromStream(fs))
                    {
                        var b = new Bitmap(tmp, Pixel, Pixel);
                        lock (sync) { mem[uid] = b; }
                        return b;
                    }
                }
                catch { try { File.Delete(file); } catch { } }
            }

            if (!string.IsNullOrEmpty(url)) Enqueue(uid, url);
            return null;
        }

        void Enqueue(long uid, string url)
        {
            bool spawn = false;
            lock (sync)
            {
                if (busy.Contains(uid) || mem.ContainsKey(uid)) return;
                busy.Add(uid);
                pending[uid] = url;
                if (workers < 3) { workers++; spawn = true; }
            }
            if (spawn) ThreadPool.QueueUserWorkItem(delegate { Worker(); });
        }

        void Worker()
        {
            while (true)
            {
                long uid = 0; string url = null;
                lock (sync)
                {
                    if (pending.Count == 0)
                    {
                        workers--;
                        return;
                    }
                    foreach (var kv in pending) { uid = kv.Key; url = kv.Value; break; }
                    pending.Remove(uid);
                }

                gate.Wait();
                Bitmap bmp = null;
                try { bmp = Download(url, uid); }
                catch (Exception ex) { Log.Write(ex); }
                finally { gate.Release(); }

                lock (sync)
                {
                    busy.Remove(uid);
                    if (bmp != null) mem[uid] = bmp;
                }
                if (bmp != null)
                {
                    var h = Updated;
                    if (h != null) { try { h(); } catch { } }
                }
            }
        }

        static Bitmap Download(string url, long uid)
        {
            byte[] raw = Net.GetBytes(url, 8000);
            if (raw == null || raw.Length == 0) return null;

            Bitmap result;
            using (var ms = new MemoryStream(raw))
            using (var src = (Bitmap)Image.FromStream(ms))
            {
                int side = Math.Min(src.Width, src.Height);
                int sx = (src.Width - side) / 2;
                int sy = (src.Height - side) / 2;
                result = new Bitmap(Pixel, Pixel);
                using (var g = Graphics.FromImage(result))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, Pixel, Pixel),
                                new Rectangle(sx, sy, side, side), GraphicsUnit.Pixel);
                }
            }

            try { result.Save(Path.Combine(CacheDir, uid + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
            catch { }

            return result;
        }

        /// <summary>外部调用：把下载好的位图落到磁盘（下次秒开）</summary>
        public void SaveToDisk(long uid, Bitmap b)
        {
            try { b.Save(Path.Combine(CacheDir, uid + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
            catch { }
        }

        public void Clear()
        {
            lock (sync)
            {
                foreach (var b in mem.Values) { try { b.Dispose(); } catch { } }
                mem.Clear();
                pending.Clear();
            }
        }
    }
}

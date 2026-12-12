// 在指定房间统计 60 秒内收到的各类消息，用于确认房间本身是否有公开弹幕
import zlib from 'node:zlib';
import crypto from 'node:crypto';

const RID = Number(process.argv[2] || 0);
const SECS = Number(process.argv[3] || 30);
const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';
const TAB = [46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52];
const J = { b3: '', b4: '' };
const hd = () => ({ 'User-Agent': UA, Referer: 'https://live.bilibili.com/', Cookie: `buvid3=${J.b3}; buvid4=${J.b4}` });
const gj = async (u) => (await fetch(u, { headers: hd() })).json();
let MK = '';
const s = await gj('https://api.bilibili.com/x/frontend/finger/spi');
J.b3 = s?.data?.b_3 || ''; J.b4 = s?.data?.b_4 || '';
const nav = await gj('https://api.bilibili.com/x/web-interface/nav');
const k = (u) => u.slice(u.lastIndexOf('/') + 1).split('.')[0];
const raw = k(nav?.data?.wbi_img?.img_url || '') + k(nav?.data?.wbi_img?.sub_url || '');
MK = TAB.map((i) => raw[i]).join('').slice(0, 32);
const sign = (p) => {
  const o = {}; for (const [a, b] of Object.entries({ ...p, wts: Math.round(Date.now() / 1000) })) o[a] = String(b).replace(/[!'()*]/g, '');
  const q = Object.keys(o).sort().map((a) => `${encodeURIComponent(a)}=${encodeURIComponent(o[a])}`).join('&');
  return `${q}&w_rid=${crypto.createHash('md5').update(q + MK).digest('hex')}`;
};
const pkts = (b) => { const o = []; let i = 0; while (i + 16 <= b.length) { const l = b.readUInt32BE(i), h = b.readUInt16BE(i + 4), p = b.readUInt32BE(i + 8); if (l < 16 || i + l > b.length) break; o.push({ p, body: b.subarray(i + h, i + l) }); i += l; } return o; };
const dz = (b) => { if (!b.length) return Buffer.alloc(0); if (b[0] === 0x7b) return b; if (b[0] === 0x78) { try { return zlib.inflateSync(b); } catch { } } try { return zlib.brotliDecompressSync(b); } catch { return null; } };
const hdr = (op, body) => { const b = Buffer.from(body, 'utf8'); const o = Buffer.alloc(16 + b.length); o.writeUInt32BE(16 + b.length, 0); o.writeUInt16BE(16, 4); o.writeUInt16BE(1, 6); o.writeUInt32BE(op, 8); o.writeUInt32BE(1, 12); b.copy(o, 16); return o; };

const info = await gj(`https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo?${sign({ id: RID, type: 0 })}`);
if (info.code !== 0) { console.log('getDanmuInfo fail', info.code); process.exit(1); }
const host = info.data.host_list[0];
const ws = new WebSocket(`wss://${host.host}:${host.wss_port}/sub`);
ws.binaryType = 'arraybuffer';
const cnt = {};
ws.onopen = () => ws.send(hdr(7, JSON.stringify({ uid: 0, roomid: RID, protover: 2, platform: 'web', type: 2, key: info.data.token })));
ws.onmessage = (ev) => {
  for (const p of pkts(Buffer.from(ev.data))) {
    if (p.p === 8) console.log('auth', p.body.toString());
    if (p.p !== 5) continue;
    const d = dz(p.body); if (!d) continue;
    for (const q of pkts(d)) {
      try { const j = JSON.parse(q.body.toString()); cnt[j.cmd] = (cnt[j.cmd] || 0) + 1; } catch { }
    }
  }
};
setTimeout(() => { console.log(`房间 ${RID} 在 ${SECS}s 内:`, cnt); process.exit(0); }, SECS * 1000);

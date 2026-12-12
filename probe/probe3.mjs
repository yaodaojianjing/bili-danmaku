// 探针 v4：抓 人数类消息 的原始 JSON
import zlib from 'node:zlib';
import crypto from 'node:crypto';

const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';
const TAB = [46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52];
const J = { b3: '', b4: '' };
const hd = () => ({ 'User-Agent': UA, Referer: 'https://live.bilibili.com/', Cookie: `buvid3=${J.b3}; buvid4=${J.b4}` });
const gj = async (u) => (await fetch(u, { headers: hd() })).json();
let MK = '';
async function wbi() {
  const s = await gj('https://api.bilibili.com/x/frontend/finger/spi');
  J.b3 = s?.data?.b_3 || ''; J.b4 = s?.data?.b_4 || '';
  const n = await gj('https://api.bilibili.com/x/web-interface/nav');
  const k = (u) => u.slice(u.lastIndexOf('/') + 1).split('.')[0];
  const raw = k(n?.data?.wbi_img?.img_url || '') + k(n?.data?.wbi_img?.sub_url || '');
  MK = TAB.map((i) => raw[i]).join('').slice(0, 32);
}
function sign(p) {
  const s = {}; for (const [k, v] of Object.entries({ ...p, wts: Math.round(Date.now() / 1000) })) s[k] = String(v).replace(/[!'()*]/g, '');
  const q = Object.keys(s).sort().map((k) => `${encodeURIComponent(k)}=${encodeURIComponent(s[k])}`).join('&');
  return `${q}&w_rid=${crypto.createHash('md5').update(q + MK).digest('hex')}`;
}
function pkts(b) { const o = []; let i = 0; while (i + 16 <= b.length) { const l = b.readUInt32BE(i), h = b.readUInt16BE(i + 4), v = b.readUInt16BE(i + 6), p = b.readUInt32BE(i + 8); if (l < 16 || i + l > b.length) break; o.push({ v, p, body: b.subarray(i + h, i + l) }); i += l; } return o; }
const dz = (b) => { if (!b.length) return Buffer.alloc(0); if (b[0] === 0x7b) return b; if (b[0] === 0x78) { try { return zlib.inflateSync(b); } catch { } } try { return zlib.brotliDecompressSync(b); } catch { return null; } };
function hdr(op, body) {
  const b = Buffer.from(body, 'utf8'); const o = Buffer.alloc(16 + b.length);
  o.writeUInt32BE(16 + b.length, 0); o.writeUInt16BE(16, 4); o.writeUInt16BE(1, 6);
  o.writeUInt32BE(op, 8); o.writeUInt32BE(1, 12); b.copy(o, 16); return o;
}

const WANT = ['WATCHED_CHANGE', 'POPULARITY_CHANGE', 'ONLINE_RANK_COUNT', 'ROOM_REAL_TIME_MESSAGE_UPDATE', 'INTERACT_WORD', 'SUPER_CHAT_MESSAGE', 'SEND_GIFT', 'GUARD_BUY', 'ENTRY_EFFECT'];
const got = new Set();

async function main() {
  await wbi();
  const list = await gj('https://api.live.bilibili.com/room/v1/room/get_user_recommend?page=1&page_size=8&platform=web');
  const rooms = (list?.data || []).filter((r) => r.online > 0);
  console.log('候选:', rooms.map((r) => r.roomid + ':' + r.title.slice(0, 10)).join(' | '));
  for (const r of rooms.slice(0, 4)) {
    const info = await gj(`https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo?${sign({ id: r.roomid, type: 0 })}`);
    if (info.code !== 0) { console.log('跳过', r.roomid, info.code); continue; }
    const host = info.data.host_list[0];
    const ws = new WebSocket(`wss://${host.host}:${host.wss_port}/sub`);
    ws.binaryType = 'arraybuffer';
    ws.onopen = () => {
      ws.send(hdr(7, JSON.stringify({ uid: 0, roomid: r.roomid, protover: 2, platform: 'web', type: 2, key: info.data.token })));
    };
    ws.onmessage = (ev) => {
      for (const p of pkts(Buffer.from(ev.data))) {
        if (p.p !== 5) continue;
        const d = dz(p.body); if (!d) continue;
        for (const q of pkts(d)) {
          let j; try { j = JSON.parse(q.body.toString()); } catch { continue; }
          if (WANT.includes(j.cmd) && !got.has(j.cmd)) {
            got.add(j.cmd);
            console.log(`\n[${j.cmd}] room=${r.roomid}\n` + JSON.stringify(j).slice(0, 700));
          }
        }
      }
    };
    await new Promise((res) => setTimeout(res, 9000));
    try { ws.close(); } catch { }
  }
  console.log('\n抓到的类型:', [...got].join(', '));
  process.exit(0);
}
main().catch((e) => { console.log('FATAL', e.message); process.exit(1); });

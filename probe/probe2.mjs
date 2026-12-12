// 探针 v3：找一个高热度房间，抓 DANMU_MSG 真实结构 + 人数类消息原文
import zlib from 'node:zlib';
import crypto from 'node:crypto';

const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';
const TAB = [46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52];
const J = { b3: '', b4: '' };
const hd = () => ({ 'User-Agent': UA, Referer: 'https://live.bilibili.com/', Origin: 'https://live.bilibili.com', Cookie: `buvid3=${J.b3}; buvid4=${J.b4}` });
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

async function main() {
  await wbi();
  // 找热度最高的直播房间
  const list = await gj('https://api.live.bilibili.com/room/v1/room/get_user_recommend?page=1&page_size=5&platform=web');
  const rooms = (list?.data || []).slice(0, 5);
  console.log('[推荐房间]', rooms.map((r) => `${r.roomid}:${r.title.slice(0, 12)}`).join(' | ') || '(空)');
  const target = rooms.find((r) => r.online > 0) || rooms[0];
  if (!target) { console.log('拿不到房间列表'); return; }
  const rid = target.roomid;
  console.log('选中', rid, target.title, '人气', target.online);

  const info = await gj(`https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo?${sign({ id: rid, type: 0 })}`);
  if (info.code !== 0) { console.log('getDanmuInfo 失败', info.code); return; }
  const host = info.data.host_list[0];
  const ws = new WebSocket(`wss://${host.host}:${host.wss_port}/sub`);
  ws.binaryType = 'arraybuffer';

  const seen = new Set(); let n = 0; let op5 = 0; const cmds = {};
  setTimeout(() => {
    console.log('\n收到 DANMU_MSG', n, '条; op5 包', op5, '个; cmd 分布:', cmds);
    process.exit(0);
  }, 18000);

  ws.onopen = () => {
    console.log('[ws] open, 发送 auth');
    ws.send(buildAuth(info.data.token, rid));
    setInterval(() => { try { ws.send(hdr(2, '')); } catch { } }, 30000);
  };
  ws.onerror = (e) => console.log('[ws error]', e.message || e.type);
  ws.onclose = (e) => console.log('[ws close]', e.code, e.reason);
  ws.onmessage = (ev) => {
    for (const p of pkts(Buffer.from(ev.data))) {
      if (p.p === 8) { console.log('[auth]', p.body.toString().slice(0, 120)); continue; }
      if (p.p !== 5) continue;
      op5++;
      const d = dz(p.body); if (!d) { console.log('[解压失败]'); continue; }
      for (const q of pkts(d)) {
        let j; try { j = JSON.parse(q.body.toString()); } catch { continue; }
        cmds[j.cmd] = (cmds[j.cmd] || 0) + 1;
        if (j.cmd === 'DANMU_MSG') {
          n++;
          if (n === 1) console.log('\n===== DANMU_MSG 原始 JSON =====\n' + JSON.stringify(j).slice(0, 2200));
          if (!seen.has('medal') && j.info?.[3]?.[1]) { seen.add('medal'); console.log('\n[粉丝牌]', JSON.stringify(j.info[3])); }
        } else if (['WATCHED_CHANGE', 'POPULARITY_CHANGE', 'ONLINE_RANK_COUNT', 'ROOM_REAL_TIME_MESSAGE_UPDATE'].includes(j.cmd) && !seen.has(j.cmd)) {
          seen.add(j.cmd); console.log(`\n[${j.cmd}]`, JSON.stringify(j.data));
        }
      }
    }
  };
}
function hdr(op, body) {
  const b = Buffer.from(body, 'utf8'); const o = Buffer.alloc(16 + b.length);
  o.writeUInt32BE(16 + b.length, 0); o.writeUInt16BE(16, 4); o.writeUInt16BE(1, 6);
  o.writeUInt32BE(op, 8); o.writeUInt32BE(1, 12); b.copy(o, 16); return o;
}
function buildAuth(key, rid) { return hdr(7, JSON.stringify({ uid: 0, roomid: rid, protover: 2, platform: 'web', type: 2, key })); }
main().catch((e) => { console.log('FATAL', e.message); process.exit(1); });

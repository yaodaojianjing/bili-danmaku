// 协议探针 v2：加入 buvid 与 WBI 签名（getDanmuInfo 现今需要）
import zlib from 'node:zlib';
import crypto from 'node:crypto';

const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';
const MIXIN_TAB = [46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52];

const Jar = { buvid3: '', buvid4: '' };
function H(extra = {}) {
  const c = [`buvid3=${Jar.buvid3}`, `buvid4=${Jar.buvid4}`].join('; ');
  return { 'User-Agent': UA, Referer: 'https://live.bilibili.com/', Origin: 'https://live.bilibili.com', Cookie: c, ...extra };
}
async function getJSON(url, extra) {
  const r = await fetch(url, { headers: H(extra) });
  return await r.json();
}

let wbiKeys = null;
async function initWbi() {
  const spi = await getJSON('https://api.bilibili.com/x/frontend/finger/spi');
  Jar.buvid3 = spi?.data?.b_3 || '';
  Jar.buvid4 = spi?.data?.b_4 || '';
  console.log('[spi] buvid3 =', Jar.buvid3 ? Jar.buvid3.slice(0, 12) + '...' : '(空)');

  const nav = await getJSON('https://api.bilibili.com/x/web-interface/nav');
  const img = nav?.data?.wbi_img?.img_url || '';
  const sub = nav?.data?.wbi_img?.sub_url || '';
  const key = (u) => u.slice(u.lastIndexOf('/') + 1).split('.')[0];
  const raw = key(img) + key(sub);
  wbiKeys = MIXIN_TAB.map((i) => raw[i]).join('').slice(0, 32);
  console.log('[wbi] mixin key =', wbiKeys);
}

// 对参数做 WBI 签名
function signWbi(params) {
  const t = Math.round(Date.now() / 1000);
  const safe = {};
  for (const [k, v] of Object.entries({ ...params, wts: t })) {
    safe[k] = String(v).replace(/[!'()*]/g, '');
  }
  const query = Object.keys(safe).sort().map((k) => `${encodeURIComponent(k)}=${encodeURIComponent(safe[k])}`).join('&');
  const w_rid = crypto.createHash('md5').update(query + wbiKeys).digest('hex');
  return `${query}&w_rid=${w_rid}`;
}

function parsePackets(buf) {
  const out = [];
  let off = 0;
  while (off + 16 <= buf.length) {
    const len = buf.readUInt32BE(off);
    const hlen = buf.readUInt16BE(off + 4);
    const ver = buf.readUInt16BE(off + 6);
    const op = buf.readUInt32BE(off + 8);
    if (len < 16 || off + len > buf.length) break;
    out.push({ ver, op, body: buf.subarray(off + hlen, off + len) });
    off += len;
  }
  return out;
}
function decompress(body) {
  if (!body.length) return { flavor: 'empty', data: Buffer.alloc(0) };
  if (body[0] === 0x7b || body[0] === 0x5b) return { flavor: 'plain-json', data: body };
  if (body[0] === 0x78) { try { return { flavor: 'zlib', data: zlib.inflateSync(body) }; } catch { } }
  try { return { flavor: 'brotli', data: zlib.brotliDecompressSync(body) }; } catch { }
  return { flavor: 'unknown', data: null };
}
function build(op, body, proto = 1) {
  const p = Buffer.from(body, 'utf8');
  const b = Buffer.alloc(16 + p.length);
  b.writeUInt32BE(16 + p.length, 0); b.writeUInt16BE(16, 4); b.writeUInt16BE(proto, 6);
  b.writeUInt32BE(op, 8); b.writeUInt32BE(1, 12);
  p.copy(b, 16);
  return b;
}

async function main() {
  await initWbi();

  const candidates = [7734200, 21452505, 5440, 92613, 5050, 1017];
  let room = null;
  for (const id of candidates) {
    const j = await getJSON(`https://api.live.bilibili.com/room/v1/Room/get_info?room_id=${id}`);
    if (j.code === 0 && j.data) {
      console.log(`[get_info] ${id} real=${j.data.room_id} live=${j.data.live_status}`);
      if (j.data.live_status === 1) { room = j.data; break; }
    }
  }
  if (!room) { console.log('无直播中的房间'); return; }
  console.log('选中房间', room.room_id, room.title);

  const q = signWbi({ id: room.room_id, type: 0 });
  const info = await getJSON(`https://api.live.bilibili.com/xlive/web-room/v1/index/getDanmuInfo?${q}`);
  console.log('[getDanmuInfo] code=', info.code, 'msg=', info.message);
  if (info.code !== 0) { console.log(JSON.stringify(info).slice(0, 300)); return; }
  const token = info.data.token;
  const host = info.data.host_list[0];
  console.log('[host]', host.host, host.wss_port, '| token', token.length);

  const ws = new WebSocket(`wss://${host.host}:${host.wss_port}/sub`);
  ws.binaryType = 'arraybuffer';
  const stats = { danmaku: 0, other: {}, flavors: {}, ops: {} };
  let shown = 0;

  const done = () => {
    console.log('\n===== 统计 =====');
    console.log('DANMU_MSG 条数:', stats.danmaku);
    console.log('压缩方式统计:', stats.flavors);
    console.log('op 分布:', stats.ops);
    console.log('其他 cmd:', stats.other);
    process.exit(0);
  };
  setTimeout(done, 15000);

  ws.onopen = () => {
    const auth = JSON.stringify({ uid: 0, roomid: room.room_id, protover: 2, platform: 'web', type: 2, key: token });
    ws.send(build(7, auth));
    console.log('[ws] 已连接');
    setInterval(() => { try { ws.send(build(2, '')); } catch { } }, 30000);
  };
  ws.onerror = (e) => console.log('[ws error]', e.message || e.type);

  ws.onmessage = (ev) => {
    for (const p of parsePackets(Buffer.from(ev.data))) {
      stats.ops[p.op] = (stats.ops[p.op] || 0) + 1;
      if (p.op === 8) console.log('[auth]', p.body.toString('utf8'));
      if (p.op === 3) { const d = decompress(p.body); if (d.data) console.log('[心跳 op3]', d.data.toString().slice(0, 160)); }
      if (p.op !== 5) continue;
      const d = decompress(p.body);
      stats.flavors[d.flavor] = (stats.flavors[d.flavor] || 0) + 1;
      if (!d.data) continue;
      for (const q2 of parsePackets(d.data)) {
        let j; try { j = JSON.parse(q2.body.toString('utf8')); } catch { continue; }
        if (j.cmd === 'DANMU_MSG') {
          stats.danmaku++;
          if (shown++ < 2) {
            const m = j.info;
            console.log('[样本] text=', m[1]);
            console.log('   uid=', m[2][0], 'uname=', m[2][1]);
            console.log('   medal=', JSON.stringify(m[3]));
            console.log('   guard=', m[7], 'user face=', JSON.stringify(m[0][15]));
          }
        } else stats.other[j.cmd] = (stats.other[j.cmd] || 0) + 1;
      }
    }
  };
}
main().catch((e) => { console.log('FATAL', e.message); process.exit(1); });

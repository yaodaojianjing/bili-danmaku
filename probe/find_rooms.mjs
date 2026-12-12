// 找几个正在直播且热度高的房间
import crypto from 'node:crypto';
const UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';
const J = { b3: '', b4: '' };
const hd = () => ({ 'User-Agent': UA, Referer: 'https://live.bilibili.com/', Cookie: `buvid3=${J.b3}; buvid4=${J.b4}` });
const gj = async (u) => (await fetch(u, { headers: hd() })).json();
const TAB = [46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35, 27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13, 37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4, 22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52];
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
const urls = [
  'https://api.live.bilibili.com/xlive/web-interface/v1/second/getList?' + sign({ platform: 'web', parent_area_id: 1, area_id: 0, sort_type: 'online', page: 1 }),
  'https://api.live.bilibili.com/room/v1/room/get_user_recommend?page=1&page_size=6&platform=web',
  'https://api.live.bilibili.com/xlive/web-interface/v1/index/getList?platform=web',
  'https://api.live.bilibili.com/xlive/web-interface/v1/second/getListByArea?platform=web&sort=online&page_size=6&page=1',
];
await wbi();
for (const u of urls) {
  try {
    const j = await gj(u);
    const list = j?.data?.list || j?.data?.rooms || j?.data || [];
    console.log('\n>>>', u.slice(8, 80), 'code=', j.code, 'n=', Array.isArray(list) ? list.length : 'n/a');
    if (Array.isArray(list)) for (const r of list.slice(0, 6)) console.log('   ', r.roomid ?? r.room_id, '|', String(r.title || r.uname || '').slice(0, 16), '| online', r.online ?? r.popularity ?? '');
  } catch (e) { console.log('   失败', e.message); }
}

const r = await fetch('https://api.live.bilibili.com/room/v1/room/get_user_recommend?page=1&page_size=10&platform=web', {
  headers: { 'User-Agent': 'Mozilla/5.0', Referer: 'https://live.bilibili.com/' },
});
const j = await r.json();
for (const x of j.data) console.log(x.roomid, x.online, x.title.slice(0, 18));

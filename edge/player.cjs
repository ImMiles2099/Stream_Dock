// Launch only a fresh Edge profile. No connection to existing browsers or network listeners.
const { chromium } = require('playwright-core');
const probe = '('+require('node:fs').readFileSync(require('node:path').join(__dirname,'probe.js'),'utf8')+')()';
const readline = require('node:readline');
const commands = readline.createInterface({input: process.stdin});
let context, page, closing = false, title = '', timer, scanning=false;
let revision=0, hadPlayback=false;
const emit = item => { if (!closing) process.stdout.write(JSON.stringify(item)+'\n'); };
const message = Message => emit({ Message });
const valid = value => {
  try { const u = new URL(value); return /^https?:$/.test(u.protocol) && !u.username && !u.password; }
  catch { return false; }
};
async function close() {
  if (closing) return;
  closing = true;
  clearInterval(timer);
  commands.close();
  if (context) await context.close().catch(()=>{});
}
async function observePlayback() {
  if (closing || !page || scanning) return;
  scanning=true;
  const version=revision;
  try {
    const observations=await Promise.all(page.frames().map(async frame=>{
      try { return await frame.evaluate(probe); } catch { return null; }
    }));
    if (version===revision) {
      const current=observations.filter(Array.isArray).flat();
      if (current.length || hadPlayback) emit({Playback:current});
      hadPlayback=!!current.length;
    }
  } finally { scanning=false; }
}
function finish() {
  emit({Ready:false,Message:'Окно Edge закрыто. Можно выбрать уже найденный поток.'});
  close();
}
async function locate() {
  if (!page || page.isClosed()) return;
  const found = await page.evaluate(() => {
    const target = Array.from(document.querySelectorAll('video,video-player,iframe,[data-cyb-player-name],.dooplay_player,[id="player"],[class*="__player "]'))
      .find(el => el.offsetWidth>=240 && el.offsetHeight>=100);
    if (!target) return false;
    target.scrollIntoView({block:'center'});
    return true;
  }).catch(()=>false);
  if (!found) message('Выберите плеер на странице Edge и запустите видео.');
}
async function open(url) {
  if (!valid(url)) throw Error('url');
  context = await chromium.launchPersistentContext('', {
    channel:'msedge', headless:false, chromiumSandbox:true, viewport:null,
    timeout:90000, acceptDownloads:false
  });
  if (closing) return context.close();
  page = context.pages()[0] || await context.newPage();
  context.on('close',finish);
  page.on('close',finish);
  page.on('popup', popup=>popup.close().catch(()=>{}));
  page.on('dialog', dialog=>dialog.dismiss().catch(()=>{}));
  page.on('framenavigated', frame=>{
    if (frame===page.mainFrame() && valid(frame.url())) {
      revision++;
      title='';
      emit({Domain:new URL(frame.url()).host});
    }
  });
  page.on('domcontentloaded', async () => {
    title=await page.title().catch(()=>'');
    if (title) emit({Title:title});
    await locate();
  });
  page.on('response', async r=>{
    const url=r.url(), request=r.request();
    if (![200,206].includes(r.status()) || request.method()!=='GET' || !valid(url)) return;
    const mime=r.headers()['content-type']||'';
    if (!/mpegurl|dash\+xml|video\/(mp4|webm)/i.test(mime) && !/\.(m3u8|mpd|mp4|webm)($|[?#])/i.test(url)) return;
    emit({Url:url, Mime:mime, Referer:request.headers().referer, Title:title,
      Size:Number(r.headers()['content-range']?.split('/')[1] || r.headers()['content-length']) || 0});
    if ((/mpegurl|dash\+xml/i.test(mime) || /\.(m3u8|mpd)($|[?#])/i.test(url)) &&
        !(Number(r.headers()['content-length'])>524288)) {
      const version=revision;
      try {
        const text=await r.text();
        if (version===revision && text.length<=524288 && /#EXTM3U|<(?:\w+:)?MPD\b/.test(text))
          emit({Master:url, Playlist:text});
      } catch { /* A cancelled request has no response body. */ }
    }
  });
  timer=setInterval(observePlayback,550);
  emit({Ready:true, Message:'Выберите плеер в Edge и запустите видео.'});
  try {
    const response=await page.goto(url,{waitUntil:'domcontentloaded',timeout:90000});
    if (response?.status()===403) message('Сайт ограничил доступ (403). Если появилась проверка, пройдите её в Edge.');
    else if (response?.status()>=400) message('Ответ сайта в Edge — HTTP '+response.status());
  } catch {
    message('Страница ещё не готова. Проверьте окно Edge или нажмите «Обновить».');
  }
}
let started=false;
commands.on('line', async line=>{
  if (closing) return;
  if (!started) {
    started=true;
    try { await open(line); }
    catch { emit({Ready:false,Message:'Не удалось запустить Microsoft Edge. Проверьте установку браузера.'}); await close(); }
    return;
  }
  if (line==='close') return close();
  if (!page || page.isClosed()) return;
  try {
    if (line==='reload') await page.reload({waitUntil:'domcontentloaded',timeout:90000});
    if (line==='focus') { await page.bringToFront(); await locate(); }
  } catch { message('Проверьте страницу в Edge.'); }
});
commands.on('close',close);
process.stdout.on('error',close);

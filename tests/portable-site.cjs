// Expose only generated media in the local test fixture.
const http = require('node:http');
const fs = require('node:fs');
const files = fs.readdirSync('.').filter(name=>/^(clip\.mp4|manifest\.mpd|(?:init|chunk)-stream[\d-]+\.m4s)$/.test(name));
const server = http.createServer((req, res)=>{
  const name = req.url.slice(1);
  if (!name) {
    res.writeHead(200, {'Content-Type':'text/html;charset=utf-8'});
    return res.end('<title>Portable test</title><video width="500" controls preload="auto" muted src="/clip.mp4"></video>');
  }
  if (!files.includes(name)) { res.writeHead(404); return res.end(); }
  const bytes = fs.readFileSync(name);
  let start=0, end=bytes.length-1, status=200;
  const range = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range||'');
  if (range) {
    start=Number(range[1]);
    if (range[2]) end=Math.min(end,Number(range[2]));
    if (start>end) { res.writeHead(416); return res.end(); }
    status=206;
    res.setHeader('Content-Range','bytes '+start+'-'+end+'/'+bytes.length);
  }
  res.writeHead(status,{'Content-Type':name.endsWith('.mpd') ? 'application/dash+xml' : 'video/mp4',
    'Content-Length':end-start+1,'Accept-Ranges':'bytes','Connection':'close'});
  res.end(bytes.subarray(start,end+1));
});
server.listen(0,'127.0.0.1',()=>console.log('http://127.0.0.1:'+server.address().port+'/'));
process.stdin.resume();
process.stdin.on('end',()=>server.close());

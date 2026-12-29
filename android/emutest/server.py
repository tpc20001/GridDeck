"""模擬器測試用的小網站：每個帳號給一個 cookie，記錄每一下點擊、每秒畫面數。"""
import http.server, json, random, sys, time, http.cookies
PAGE = """<!doctype html><meta name=viewport content="width=device-width"><title>game</title>
<body style="margin:0;overflow:hidden;background:#123"><video id=v autoplay loop src=/a.wav style="position:absolute;width:1px;height:1px"></video><canvas id=c style="display:block"></canvas><script>
const c=document.getElementById('c'),x=c.getContext('2d');let n=0,f=0,last={};
function sz(){c.width=innerWidth;c.height=innerHeight}sz();onresize=sz;
function send(o){fetch('/ev',{method:'POST',body:JSON.stringify(o)})}
const v=document.getElementById('v');setInterval(()=>{if(v.paused)v.play().then(()=>tr='ok',e=>tr=e.name)},4000);
c.addEventListener('click',e=>{if(e.clientX>innerWidth*.88&&e.clientY>innerHeight*.88)v.play()});c.addEventListener('pointerdown',e=>{if(e.clientX<innerWidth*.12&&e.clientY>innerHeight*.88){location.href='/p2';return}n++;last={x:e.clientX,y:e.clientY,t:e.isTrusted}});
function d(t){f++;x.fillStyle='hsl('+(ID%360)+' 60% 30%)';x.fillRect(0,0,c.width,c.height);
x.fillStyle='#fff';x.font='48px sans-serif';x.fillText('ID '+ID+' hits '+n,20,c.height/2);
x.beginPath();x.arc(c.width/2+Math.sin(t/400)*100,c.height*.7,20,0,7);x.fill();if(last.x){x.fillStyle='red';x.fillRect(last.x-8,last.y-8,16,16)}}
setInterval(()=>requestAnimationFrame(d),500);let pf=0;setInterval(()=>{send({video:v.paused?'PAUSED':'PLAYING',tried:window.tr,focus:document.hasFocus(),vis:document.visibilityState,hits:n,fps:(f-pf)/5,w:innerWidth,h:innerHeight,last,ua:navigator.userAgent.slice(0,60)});pf=f},5000);
let up=0;setInterval(()=>{if(up<n){up++;fetch('/up',{method:'POST',body:'1'})}},400);</script>"""
UP = {}   # 真的傳到伺服器的次數（網頁每 0.4 秒慢慢傳一下，模仿遊戲）
class H(http.server.BaseHTTPRequestHandler):
    def cid(self):
        k = http.cookies.SimpleCookie(self.headers.get('Cookie', ''))
        return (k['gid'].value, False) if 'gid' in k else (str(random.randint(1000, 9999)), True)
    def do_GET(self):
        if self.path == '/a.wav':
            import struct, math
            n = 8000 * 4; d = b''.join(struct.pack('<h', int(9000 * math.sin(i / 4))) for i in range(n))
            w = b'RIFF' + struct.pack('<I', 36 + len(d)) + b'WAVEfmt ' + struct.pack('<IHHIIHH', 16, 1, 1, 8000, 16000, 2, 16) + b'data' + struct.pack('<I', len(d)) + d
            self.send_response(200); self.send_header('Content-Type', 'audio/wav'); self.send_header('Content-Length', str(len(w))); self.end_headers(); self.wfile.write(w); return
        if self.path == '/p2':
            self.send_response(200); self.send_header('Content-Type', 'text/html'); self.end_headers(); self.wfile.write(b'<body style="background:#fff;font-size:90px">PAGE 2'); return
        if self.path != '/': self.send_response(404); self.end_headers(); return
        i, new = self.cid(); b = PAGE.replace('ID+', '%s+' % i).replace('(ID%', '(%s%%' % i).encode()
        print(time.strftime('%T'), 'LOAD', i, 'new' if new else 'returning', flush=True)
        self.send_response(200); self.send_header('Content-Type', 'text/html'); self.send_header('Set-Cookie', f'gid={i}; Max-Age=31536000')
        self.end_headers(); self.wfile.write(b)
    def do_POST(self):
        i, _ = self.cid(); b = self.rfile.read(int(self.headers['Content-Length']))
        if self.path == '/up':
            UP[i] = UP.get(i, 0) + 1; open('out/up.json', 'w').write(json.dumps(UP)); self.send_response(204); self.end_headers(); return
        print(time.strftime('%T'), 'EV', i, b.decode(), flush=True); self.send_response(204); self.end_headers()
    def log_message(self, *a): pass
http.server.ThreadingHTTPServer(('0.0.0.0', 8000), H).serve_forever()

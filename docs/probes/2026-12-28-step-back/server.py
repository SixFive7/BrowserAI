# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# The web server the browsers visit. Four sites, each with a session cookie, a lasting cookie (both HttpOnly), local
# storage and IndexedDB; C and D also use the Cache API, as a site with a service worker does. B and D are left alone in
# the step in which the newer browser runs first: A 127.0.0.1, B localhost, C c.localhost, D d.localhost, all port 47613.
# What a request carried in its Cookie header is the server's own evidence of what came back.
import json
import socket
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

PORT = 47613
SITES = {"127.0.0.1": "A", "localhost": "B", "c.localhost": "C", "d.localhost": "D"}
PAGE = """<!doctype html><meta charset=utf-8><title>rollback</title><pre id=o>reading</pre><script>
const CACHE=%(cache)s,R=%(run)s, K=%(step)d, N=%(n)d, ACTIVE=%(active)s;
const wait=ms=>new Promise(r=>setTimeout(r,ms));
const says=e=>e?(e.name+': '+e.message):'none';
function limit(p,what){return Promise.race([p,wait(20000).then(()=>({error:what+' gave no answer in 20 s'}))])}
function readDb(name){return limit(new Promise(res=>{let fresh=false,q;
  try{q=indexedDB.open(name)}catch(e){return res({error:says(e)})}
  q.onupgradeneeded=()=>{fresh=true;q.transaction.abort()};
  q.onerror=e=>{e.preventDefault();res(fresh?{missing:true}:{error:says(q.error)})};
  q.onblocked=()=>res({error:'blocked'});
  q.onsuccess=()=>{const db=q.result;try{const s=db.transaction('s').objectStore('s'),g=s.getAll();
    g.onsuccess=()=>{db.close();res({keys:g.result.filter(v=>v.run===R&&v.m.get('a')===1&&v.b.byteLength===5000).map(v=>v.key)})};
    g.onerror=e=>{e.preventDefault();db.close();res({error:says(g.error)})}}catch(e){db.close();res({error:says(e)})}}}),'open '+name)}
function writeDb(name,key){return limit(new Promise(res=>{let q;
  try{q=indexedDB.open(name,1)}catch(e){return res('error '+says(e))}
  q.onupgradeneeded=()=>q.result.createObjectStore('s',{keyPath:'key'});
  q.onerror=e=>{e.preventDefault();res('error '+says(q.error))};
  q.onsuccess=()=>{const db=q.result;try{const t=db.transaction('s','readwrite');
    t.objectStore('s').put({key,run:R,when:new Date(),m:new Map([['a',1]]),b:new ArrayBuffer(5000)});
    t.oncomplete=()=>{db.close();res('ok')};t.onabort=()=>{db.close();res('error '+says(t.error))}}catch(e){db.close();res('error '+says(e))}}}),'write '+name)}
async function readAll(){const r={ls:[],idb:{},cache:null};
  try{for(let i=0;i<localStorage.length;i++){const k=localStorage.key(i);if(localStorage.getItem(k)===R)r.ls.push(k)}r.ls.sort()}catch(e){r.ls='error '+says(e)}
  for(let i=1;i<=6;i++){const d=await readDb('d'+i);if(!d.missing)r.idb['d'+i]=d.keys?d.keys.join(','):'error '+d.error}
  if(CACHE)try{const c=await limit(caches.open('c').then(c=>c.keys()),'cache');r.cache=c.error?'error '+c.error:c.map(q=>new URL(q.url).pathname.slice(1)).sort()}catch(e){r.cache='error '+says(e)}
  return r}
async function cookies(when){return (await fetch('/cookies?run='+R+'&step='+K+'&when='+when,{cache:'no-store'})).json()}
(async()=>{const o={run:R,step:K,active:ACTIVE,ua:navigator.userAgent};
  o.cookies_early=await cookies('early');o.before=await readAll();
  if(ACTIVE){await wait(4000);o.cookies_late=await cookies('late');
    if(N){await fetch('/login?run='+R+'&step='+K+'&n='+N,{cache:'no-store'});o.wrote={};
      try{localStorage.setItem('ls'+N,R);o.wrote.ls='ok'}catch(e){o.wrote.ls='error '+says(e)}
      o.wrote.d1=await writeDb('d1','k'+N);if(N>1)o.wrote['d'+N]=await writeDb('d'+N,'k'+N);
      if(CACHE)try{const c=await caches.open('c');await c.put('/c'+N,new Response(R));o.wrote.cache='ok'}catch(e){o.wrote.cache='error '+says(e)}
      o.cookies_after=await cookies('after');o.after=await readAll()}}
  document.getElementById('o').textContent=JSON.stringify(o,null,1);
  await fetch('/report',{method:'POST',body:JSON.stringify(o)})})().catch(e=>fetch('/report',{method:'POST',body:JSON.stringify({run:R,step:K,active:ACTIVE,failed:says(e)})}));
</script>"""


class State:
    lock = threading.Lock()
    run, step, n, quiet_b = None, 0, 0, False
    served = set()
    log = None
    reports = []


S = State()


def note(kind, **kw):
    with S.lock:
        if S.log:
            S.log.write(json.dumps({"t": round(time.time(), 3), "kind": kind, "at step": S.step, **kw}) + "\n")
            S.log.flush()


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *a):
        pass

    def answer(self, body, kind="text/html; charset=utf-8", extra=()):
        b = body.encode()
        self.send_response(200)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(b)))
        self.send_header("Cache-Control", "no-store")
        for k, v in extra:
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(b)

    def do_GET(self):
        u = urlsplit(self.path)
        q = {k: v[0] for k, v in parse_qs(u.query).items()}
        site = SITES[(self.headers.get("Host") or "").split(":")[0]]
        got = names(self.headers.get("Cookie"), q.get("run"))
        if u.path != "/favicon.ico":
            note("request", site=site, path=self.path, cookies=got, raw=self.headers.get("Cookie"))
        if u.path == "/page":
            step = int(q["step"])
            if site in "BD" and S.quiet_b:
                return self.answer("<!doctype html><title>idle</title>this site is left alone in this step")
            with S.lock:
                active = q["run"] == S.run and step == S.step and (site, S.run, step) not in S.served
                if active:
                    S.served.add((site, S.run, step))
            return self.answer(PAGE % {"cache": "true" if site in "CD" else "false", "run": json.dumps(q["run"]), "step": step, "n": S.n if active else 0, "active": "true" if active else "false"})
        if u.path == "/login":
            n, run = int(q["n"]), q["run"]
            return self.answer("ok", "text/plain", [("Set-Cookie", f"sess{n}={run}; Path=/; HttpOnly; SameSite=Lax"),
                                                   ("Set-Cookie", f"last{n}={run}; Path=/; Max-Age=2592000; HttpOnly; SameSite=Lax")])
        if u.path == "/cookies":
            return self.answer(json.dumps(got), "application/json")
        self.send_response(404)
        self.send_header("Content-Length", "0")
        self.end_headers()

    def do_POST(self):
        body = self.rfile.read(int(self.headers.get("Content-Length") or 0))
        site = SITES[(self.headers.get("Host") or "").split(":")[0]]
        r = json.loads(body)
        r["site"] = site
        note("report", report=r)
        with S.lock:
            S.reports.append(r)
        self.answer("ok", "text/plain")


def names(header, run):
    """The names of the rig's cookies whose value is this run's own."""
    r = []
    for part in (header or "").split(";"):
        k, _, v = part.strip().partition("=")
        if k and v == run:
            r.append(k)
    return sorted(r)


class V6(ThreadingHTTPServer):
    address_family = socket.AF_INET6


def start():
    for s in (ThreadingHTTPServer(("127.0.0.1", PORT), Handler), V6(("::1", PORT), Handler)):
        s.daemon_threads = True
        threading.Thread(target=s.serve_forever, daemon=True).start()

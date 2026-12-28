# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""Times the end of a session's browser through the published program.

end_rig.py <exe> <out.jsonl> <seconds> <mode,mode,...> [label]

One background and one relay per mode, every one of them started by this process at Normal in
both priorities. Each round opens a Firefox and a Chromium session, puts both on a page that
writes storage, waits, closes both with browserai_close, resumes both, waits, and destroys both.
For every close and destroy: when the answer came, when each process of the session's tree ended,
and when the session's folder could be deleted whole.
"""
import ctypes, ctypes.wintypes as w, http.server, json, os, queue, subprocess, sys, tempfile, threading, time, uuid, shutil

k = ctypes.WinDLL('kernel32', use_last_error=True); nt = ctypes.WinDLL('ntdll')
k.OpenProcess.restype = w.HANDLE; k.OpenProcess.argtypes = (w.DWORD, w.BOOL, w.DWORD)
k.GetCurrentProcess.restype = w.HANDLE; k.WaitForSingleObject.argtypes = (w.HANDLE, w.DWORD); k.CloseHandle.argtypes = (w.HANDLE,)
k.SetPriorityClass.argtypes = (w.HANDLE, w.DWORD); k.GetPriorityClass.argtypes = (w.HANDLE,)
k.CreateJobObjectW.restype = w.HANDLE; k.CreateJobObjectW.argtypes = (ctypes.c_void_p, w.LPCWSTR)
k.SetInformationJobObject.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD); k.AssignProcessToJobObject.argtypes = (w.HANDLE, w.HANDLE)
k.CreateToolhelp32Snapshot.restype = w.HANDLE; k.CreateToolhelp32Snapshot.argtypes = (w.DWORD, w.DWORD)
k.GetExitCodeProcess.argtypes = (w.HANDLE, ctypes.POINTER(w.DWORD))
nt.NtSetInformationProcess.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.ULONG)
nt.NtQueryInformationProcess.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.ULONG, ctypes.c_void_p)

me = k.GetCurrentProcess(); k.SetPriorityClass(me, 0x20)
io = ctypes.c_int(2); nt.NtSetInformationProcess(me, 33, ctypes.byref(io), 4)

class Basic(ctypes.Structure):
    _fields_ = [('a', ctypes.c_int64), ('b', ctypes.c_int64), ('LimitFlags', w.DWORD), ('mn', ctypes.c_size_t), ('mx', ctypes.c_size_t), ('ap', w.DWORD), ('af', ctypes.c_size_t), ('PriorityClass', w.DWORD), ('sc', w.DWORD)]
class Ext(ctypes.Structure):
    _fields_ = [('B', Basic), ('io', ctypes.c_uint64 * 6), ('m', ctypes.c_size_t * 4)]
job = k.CreateJobObjectW(None, None); e = Ext(); e.B.LimitFlags = 0x2000
assert k.SetInformationJobObject(job, 9, ctypes.byref(e), ctypes.sizeof(e)) and k.AssignProcessToJobObject(job, me), ctypes.get_last_error()

class PE(ctypes.Structure):
    _fields_ = [('dwSize', w.DWORD), ('u', w.DWORD), ('pid', w.DWORD), ('heap', ctypes.c_size_t), ('mod', w.DWORD), ('th', w.DWORD), ('ppid', w.DWORD), ('pri', w.LONG), ('fl', w.DWORD), ('exe', w.WCHAR * 260)]
k.Process32FirstW.argtypes = k.Process32NextW.argtypes = (w.HANDLE, ctypes.POINTER(PE))
def children():
    s = k.CreateToolhelp32Snapshot(2, 0); p = PE(); p.dwSize = ctypes.sizeof(PE); kids = {}
    ok = k.Process32FirstW(s, ctypes.byref(p))
    while ok:
        kids.setdefault(p.ppid, []).append((p.pid, p.exe)); ok = k.Process32NextW(s, ctypes.byref(p))
    k.CloseHandle(s); return kids
def tree(root):
    kids = children(); out = []; todo = [root]
    while todo:
        for pid, exe in kids.get(todo.pop(), []): out.append((pid, exe)); todo.append(pid)
    return out
def level(h):
    v = ctypes.c_int(-1); nt.NtQueryInformationProcess(h, 33, ctypes.byref(v), 4, None)
    return f"{k.GetPriorityClass(h):x}/{v.value}"

PAGE = b"""<title>end</title><script>
document.cookie='a=1;max-age=99999';for(let i=0;i<200;i++)localStorage.setItem('k'+i,'x'.repeat(1000));
const r=indexedDB.open('d',1);r.onupgradeneeded=()=>r.result.createObjectStore('s');
r.onsuccess=()=>{const t=r.result.transaction('s','readwrite');for(let i=0;i<200;i++)t.objectStore('s').put('y'.repeat(2000),i)};
</script><h1>end</h1>"""
class H(http.server.BaseHTTPRequestHandler):
    def do_GET(self): self.send_response(200); self.send_header('content-type', 'text/html'); self.end_headers(); self.wfile.write(PAGE)
    def log_message(self, *a): pass
srv = http.server.ThreadingHTTPServer(('127.0.0.1', 0), H); threading.Thread(target=srv.serve_forever, daemon=True).start()
URL = f"http://127.0.0.1:{srv.server_port}/"
PIPE = chr(92) * 2 + '.' + chr(92) + 'pipe' + chr(92)
S = os.path.dirname(os.path.abspath(sys.argv[2])); NW = subprocess.CREATE_NO_WINDOW

class Side:
    def __init__(self, exe, mode, root):
        self.mode, self.root = mode, root; env = dict(os.environ); env['PLANT_PRIORITY'] = mode
        env['CLAUDE_CONFIG_DIR'] = os.path.join(S, 'homes', 'claude'); env['CODEX_HOME'] = os.path.join(S, 'homes', 'codex')
        self.pipe = f"BrowserAI-Background-suite-{os.getpid()}-{uuid.uuid4().hex}"
        self.bg = subprocess.Popen([exe, '--background', '--pipe', PIPE + self.pipe, '--claude-config-dir', env['CLAUDE_CONFIG_DIR'], '--codex-home', env['CODEX_HOME']], cwd=root, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=NW)
        t = time.monotonic()
        while self.pipe not in os.listdir('//./pipe/'):
            assert self.bg.poll() is None and time.monotonic() - t < 60, 'no background'; time.sleep(0.1)
        time.sleep(0.5)
        self.rl = subprocess.Popen([exe, '--mcp', '--pipe', PIPE + self.pipe], cwd=root, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, creationflags=NW)
        self.wait, self.n, self.lock = {}, 0, threading.Lock(); threading.Thread(target=self.read, daemon=True).start()
        self.ask('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {}, 'clientInfo': {'name': 'end-rig', 'version': '1'}}); self.send({'jsonrpc': '2.0', 'method': 'notifications/initialized'}); self.ask('tools/list', {})
    def send(self, m):
        with self.lock: self.rl.stdin.write((json.dumps(m) + '\n').encode()); self.rl.stdin.flush()
    def read(self):
        for line in self.rl.stdout:
            m = json.loads(line)
            if 'id' in m and m['id'] in self.wait: self.wait[m['id']].put((time.perf_counter(), m))
    def ask(self, method, params, timeout=180):
        with self.lock: self.n += 1; i = self.n
        q = self.wait[i] = queue.Queue(); self.send({'jsonrpc': '2.0', 'id': i, 'method': method, 'params': params}); at, m = q.get(timeout=timeout)
        assert 'result' in m, m; return at, m['result']
    def call(self, tool, **a):
        at, r = self.ask('tools/call', {'name': tool, 'arguments': a}); return at, bool(r.get('isError')), ''.join(c.get('text', '') for c in r['content'])

def both(f):
    out = {}; bad = []
    def run(b):
        try: out[b] = f(b)
        except BaseException as x: bad.append((b, repr(x)[:600]))
    th = [threading.Thread(target=run, args=(b,)) for b in ('firefox', 'chromium')]
    [t.start() for t in th]; [t.join() for t in th]
    if bad: raise RuntimeError(str(bad))
    return out

def trees(side):
    """The session's processes by browser: node's subtree, told apart by the browser below it."""
    kids = children(); out = {}
    for pid, exe in kids.get(side.bg.pid, []):
        if exe.lower() != 'node.exe': continue
        t = [(pid, exe)] + tree(pid); names = {x[1].lower() for x in t}
        out['firefox' if 'firefox.exe' in names else 'chromium'] = t
    return out

def watch(procs, t0):
    rows = []; ths = []
    for pid, exe in procs:
        h = k.OpenProcess(0x101000, False, pid)
        if not h: continue
        row = {'exe': exe, 'pid': pid, 'level': level(h)}; rows.append(row)
        def wait(h=h, row=row):
            r = k.WaitForSingleObject(h, 90000); row['gone'] = round(time.perf_counter() - t0[0], 4) if r == 0 else None
            c = w.DWORD(); k.GetExitCodeProcess(h, ctypes.byref(c)); row['code'] = c.value; k.CloseHandle(h)
        ths.append(threading.Thread(target=wait))
    return rows, ths

def end(side, op, folder, i, label):
    t = trees(side); t0 = [0.0]; w8 = {b: watch(t.get(b, []), t0) for b in ('firefox', 'chromium')}
    t0[0] = time.perf_counter(); [x.start() for b in w8 for x in w8[b][1]]
    def one(b):
        at, err, text = side.call(op, why='the rig ending the browser', **{('directory' if op == 'browserai_destroy' else 'session'): folder[b]})
        return at - t0[0], err, text
    def oneAndFree(b):
        a = one(b); return a, gone(b) if op == 'browserai_destroy' else None
    def gone(b):
            while os.path.exists(folder[b]) and time.perf_counter() - t0[0] < 90:
                shutil.rmtree(folder[b], ignore_errors=True); time.sleep(0.01)
            return round(time.perf_counter() - t0[0], 4)
    r = both(oneAndFree); ans = {b: r[b][0] for b in r}; free = {b: r[b][1] for b in r}
    for b in w8:
        [x.join() for x in w8[b][1]]; rows = w8[b][0]; at, err, text = ans[b]
        left = text.split('BUT ')[1].split(' ')[0] if 'BUT ' in text and 'could not be removed' in text else '0'
        node = [r for r in rows if r['exe'].lower() == 'node.exe']; br = [r for r in rows if r['exe'].lower() == b.replace('chromium', 'chrome') + '.exe']
        last = max([r['gone'] or 999 for r in br], default=None)
        rec = {'label': label, 'mode': side.mode, 'round': i, 'op': op, 'browser': b, 'answer': round(at, 3), 'error': err, 'left': int(left), 'node': node[0]['gone'] if node else None, 'nodeCode': node[0]['code'] if node else None,
               'browserLast': last, 'browserCodes': sorted({r['code'] for r in br}), 'aliveAtAnswer': sum((r['gone'] or 999) > at for r in br), 'browsers': len(br), 'free': free.get(b), 'levels': sorted({r['level'] for r in br}), 'text': text if err and left == '0' else ''}
        out.write(json.dumps(rec) + '\n'); out.flush(); print(rec, flush=True)

exe, path, seconds, modes = sys.argv[1], sys.argv[2], float(sys.argv[3]), sys.argv[4].split(','); label = sys.argv[5] if len(sys.argv) > 5 else ''
root = os.path.join(S, 'end-scratch', uuid.uuid4().hex[:8]); os.makedirs(root); out = open(path, 'a', encoding='utf-8')
start = time.monotonic(); sides = [Side(exe, m, root) for m in modes]; i = 0
def opened(side, folder, tool, b, i):
    a = {'directory': folder[b], 'headed': False, 'transcript': False, 'captureNetwork': False, 'idleMinutes': 10}
    a.update({'purpose': 'the rig', 'browser': b} if tool == 'browserai_init' else {'why': 'the rig again'})
    at, err, text = side.call(tool, **a); assert not err, text
    at, err, text = side.call('browser_navigate', url=URL, session=folder[b], why='the rig'); assert not err, text
def round_(side, i):
    folder = {b: os.path.join(root, f"{side.mode}-{i}-{b}") for b in ('firefox', 'chromium')}
    both(lambda b: opened(side, folder, 'browserai_init', b, i)); time.sleep(2)
    if os.environ.get('RIG_ONLY_DESTROY'):
        end(side, 'browserai_destroy', folder, i, label); return
    end(side, 'browserai_close', folder, i, label)
    both(lambda b: opened(side, folder, 'browserai_resume', b, i)); time.sleep(2)
    end(side, 'browserai_destroy', folder, i, label)
while time.monotonic() - start < seconds:
    for s in (sides if i % 2 == 0 else sides[::-1]):
        if time.monotonic() - start >= seconds: break
        try: round_(s, i)
        except Exception as x: print('ROUND FAILED', s.mode, i, repr(x)[:600], flush=True); out.write(json.dumps({'label': label, 'mode': s.mode, 'round': i, 'failed': repr(x)[:600]}) + '\n'); out.flush()
    i += 1
for s in sides: s.rl.stdin.close()
for s in sides: s.rl.wait(30)
for s in sides: s.bg.kill()
shutil.rmtree(root, ignore_errors=True)
print('done', i, flush=True)

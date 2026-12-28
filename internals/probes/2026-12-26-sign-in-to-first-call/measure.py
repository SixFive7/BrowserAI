# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""Times an installed BrowserAI from its sign-in task to the first answered call, and the first
request a Codex thread sends beside it. Installs the suite's own pack into scratch, with scratch
client homes and an empty update feed, and takes it off again at the end. No window.

usage: python -I measure.py <repository> <codex.exe> <provisioned chromium folder> <out folder> <runs>

Every time is taken on one clock, the wall clock's 100 ns ticks, because the start of a process is
read from Windows as a FILETIME and has to be set against moments this script reads itself."""
import ctypes, http.server, json, os, queue, re, shutil, statistics, subprocess, sys, threading, time, uuid
import winreg
from ctypes import wintypes

NO_WINDOW = 0x08000000
PACK = "BrowserAI.app.test"
UNINSTALL_KEY = r"Software\Microsoft\Windows\CurrentVersion\Uninstall" + "\\" + PACK
PARENT = ("CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CONFIG_DIR",
          "ANTHROPIC_BASE_URL", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "CODEX_HOME", "BROWSERAI_ROOT", "BROWSERAI_UPDATE_FEED")
HANG = 600  # seconds, a hang detector on every wait and never a claim about speed

repository, codex, chromium, out, runs = (*map(os.path.abspath, sys.argv[1:5]), int(sys.argv[5]))
setup = os.path.join(repository, "Releases", "test-pack", "BrowserAI.test-installer.exe")
base = os.path.join(os.environ["LOCALAPPDATA"], "BrowserAI-test-scratch", "sign-in-to-first-call-" + uuid.uuid4().hex)
root, data = os.path.join(base, "app"), os.path.join(base, "data")
claude_home, codex_home, feed, project = (os.path.join(out, name) for name in ("claude-home", "codex-home", "feed", "project"))
for folder in (root, data, claude_home, codex_home, feed, project): os.makedirs(folder)
app = os.path.join(root, "current", "BrowserAI.exe")
clean = {name: value for name, value in os.environ.items() if name.upper() not in PARENT}
installers = dict(clean, CLAUDE_CONFIG_DIR=claude_home, CODEX_HOME=codex_home, BROWSERAI_ROOT=data, BROWSERAI_UPDATE_FEED=feed)

log = open(os.path.join(out, "runs.jsonl"), "w", encoding="utf-8", newline="\n")
def ticks(): return time.time_ns() // 100 + 116444736000000000
def ms(later, earlier): return round((later - earlier) / 10000, 1)
def say(kind, **facts):
    log.write(json.dumps({"kind": kind, **facts}) + "\n"); log.flush()
    print(kind, json.dumps(facts)[:400], flush=True)
def quiet(command, env=clean, **more):
    return subprocess.run(command, env=env, stdin=subprocess.DEVNULL, capture_output=True, text=True, errors="replace", creationflags=NO_WINDOW, timeout=HANG, **more)

kernel = ctypes.WinDLL("kernel32", use_last_error=True)
kernel.OpenProcess.restype = kernel.CreateJobObjectW.restype = wintypes.HANDLE
def in_a_job(command, **more):
    """Runs a command whose own children write to its output, in a job that ends them with it: `codex.exe` may be a starter of the
    real one, and a starter that is ended alone leaves the real one holding the output this script reads to its end."""
    job, limits = wintypes.HANDLE(kernel.CreateJobObjectW(None, None)), (ctypes.c_ubyte * 144)()
    limits[17] = 0x20  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, 0x2000, in LimitFlags at byte 16
    if not kernel.SetInformationJobObject(job, 9, limits, len(limits)): raise ctypes.WinError(ctypes.get_last_error())
    process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, errors="replace", creationflags=NO_WINDOW, **more)
    try:
        if not kernel.AssignProcessToJobObject(job, wintypes.HANDLE(int(process._handle))): raise ctypes.WinError(ctypes.get_last_error())
        written, errors = process.communicate(timeout=HANG)
        return subprocess.CompletedProcess(command, process.returncode, written, errors)
    except BaseException: process.kill(); raise
    finally: kernel.CloseHandle(job)
def created_of(pid):
    """The creation time of a live process, or None."""
    handle = kernel.OpenProcess(0x1000, False, pid)
    if not handle: return None
    times = [wintypes.FILETIME() for _ in range(4)]; code = wintypes.DWORD()
    try:
        kernel.GetProcessTimes(wintypes.HANDLE(handle), *(ctypes.byref(one) for one in times))
        kernel.GetExitCodeProcess(wintypes.HANDLE(handle), ctypes.byref(code))
    finally: kernel.CloseHandle(wintypes.HANDLE(handle))
    return (times[0].dwHighDateTime << 32 | times[0].dwLowDateTime) if code.value == 259 else None

def processor_times():
    """How long the processors have been idle and how long they have run, idle time included, since the machine started."""
    idle, system, user = wintypes.FILETIME(), wintypes.FILETIME(), wintypes.FILETIME()
    kernel.GetSystemTimes(ctypes.byref(idle), ctypes.byref(system), ctypes.byref(user))
    value = lambda one: one.dwHighDateTime << 32 | one.dwLowDateTime
    return value(idle), value(system) + value(user)
def free_commit():
    """The memory Windows can still hand out, in GB: a browser started with little of it left can crash, which is no figure of BrowserAI's."""
    status = (ctypes.c_uint64 * 8)(64); kernel.GlobalMemoryStatusEx(ctypes.byref(status))
    return round(status[4] / 2 ** 30, 1)
def busy(since):
    """The share of the machine's processor time that was in use since `since`, whatever used it."""
    idle, total = (now - then for now, then in zip(processor_times(), since))
    return round(100 * (1 - idle / total)) if total else None

RELAYS = []  # every relay this script started and has not closed
class Relay:
    """A relay, started the way the install's registration starts it, spoken to as an MCP client."""
    def __init__(self, entry):
        self.started = ticks()
        self.process = subprocess.Popen([entry["command"], *entry["args"]], env=clean, cwd=project, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=subprocess.DEVNULL, text=True, encoding="utf-8", creationflags=NO_WINDOW)
        self.created = created_of(self.process.pid); self.next = 0; self.lines = queue.Queue(); RELAYS.append(self)
        threading.Thread(target=self.read, daemon=True).start()
    def read(self):
        """Every line the server writes with the moment it arrived, and None when its output ends."""
        for line in self.process.stdout: self.lines.put((ticks(), line))
        self.lines.put((ticks(), None))
    def ask(self, method, parameters):
        self.next += 1
        self.process.stdin.write(json.dumps({"jsonrpc": "2.0", "id": self.next, "method": method, "params": parameters}) + "\n"); self.process.stdin.flush()
        end = time.monotonic() + HANG
        while True:
            try: when, line = self.lines.get(timeout=max(0, end - time.monotonic()))
            except queue.Empty: raise TimeoutError(f"the relay had not answered {method} after {HANG} s") from None
            if line is None: raise RuntimeError(f"the relay ended before it answered {method}")
            answer = json.loads(line)
            if answer.get("id") == self.next and "method" not in answer: return when, answer.get("result") or {"error": answer.get("error")}
    def greet(self):
        first, _ = self.ask("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "sign-in-to-first-call", "version": "1"}})
        self.process.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n'); self.process.stdin.flush()
        second, listed = self.ask("tools/list", {})
        self.version = _["serverInfo"]["version"]
        return first, second, len(listed.get("tools", []))
    def call(self, tool, **arguments):
        when, result = self.ask("tools/call", {"name": tool, "arguments": arguments})
        text = "".join(block.get("text", "") for block in result.get("content", []))
        if result.get("isError") or "error" in result: raise RuntimeError(f"{tool} was refused: {text or result}")
        return when, text
    def close(self):
        self.process.stdin.close(); self.process.wait(HANG); RELAYS.remove(self)

def background():
    """The background's record and its pipe: (pid, creation time, pipe) of a live one, or None."""
    folder = os.path.join(data, "background")
    for name in os.listdir(folder) if os.path.isdir(folder) else ():
        try: record = json.load(open(os.path.join(folder, name), encoding="utf-8-sig"))
        except (OSError, ValueError): continue
        if "ended" not in record and created_of(record["pid"]) == record["created"]: return record["pid"], record["created"], r"\\.\pipe" + "\\" + name[:-len(".json")]
    return None
def wait_for(what, condition, pause=0.005):
    end = time.monotonic() + HANG
    while time.monotonic() < end:
        found = condition()
        if found: return found
        time.sleep(pause)
    raise TimeoutError(what)
def stop():
    """Asks the background to stop through its pipe, as the uninstall hook does, and waits for its end."""
    held = background()
    if not held: return
    def ask():
        with open(held[2], "r+b", buffering=0) as pipe:
            pipe.write(b'{"jsonrpc":"2.0","id":"browserai-start-1","method":"browserai/stop","params":{}}\n')
            answer = b""  # to the end of its line, which is a write of its own: a pipe closed between the two ends the request, and the background stays
            while not answer.endswith(b"\n"):
                part = pipe.read(4096)
                if not part: break
                answer += part
    asking = threading.Thread(target=ask, daemon=True); asking.start(); asking.join(HANG)
    if asking.is_alive(): raise TimeoutError(f"the background had not answered the stop after {HANG} s")
    wait_for("the background's end", lambda: created_of(held[0]) != held[1], 0.05)
def run_the_task():
    """Runs the sign-in task with nothing in place of its $(Arg0), which is what its trigger does."""
    asked = ticks(); ran = quiet(["schtasks.exe", "/run", "/tn", task]); returned = ticks()
    if ran.returncode: raise RuntimeError(ran.stdout + ran.stderr)
    return asked, returned

class Model(http.server.BaseHTTPRequestHandler):
    """Codex's model: it calls browserai_list once when it is offered and `calls` says so, and then ends the turn."""
    protocol_version = "HTTP/1.1"; seen = []; calls = False
    def log_message(self, *_): pass
    def do_GET(self): self.answer(b"{}", "application/json", 404)
    def answer(self, body, kind, status=200):
        self.send_response(status); self.send_header("content-type", kind); self.send_header("content-length", str(len(body))); self.end_headers(); self.wfile.write(body)
    def do_POST(self):
        when = ticks(); body = json.loads(self.rfile.read(int(self.headers.get("content-length", 0))) or b"{}")
        if not self.path.split("?")[0].endswith("/responses"): return self.answer(b"{}", "application/json", 404)
        tools = []
        for tool in body.get("tools") or []:
            inner = [one.get("name") for one in tool.get("tools") or []]
            tools += [(tool.get("name"), name) for name in inner] if tool.get("type") == "namespace" else [(None, tool.get("name") or tool.get("type"))]
        ours = [(space, name) for space, name in tools if "browserai" in f"{space} {name}"]
        outputs = [str(item.get("output"))[:200] for item in body.get("input") or [] if isinstance(item, dict) and item.get("type") == "function_call_output"]
        Model.seen.append({"when": when, "tools": len(tools), "ours": len(ours), "others": [name for space, name in tools if (space, name) not in ours], "outputs": outputs})
        listing = next(((space, name) for space, name in ours if name.endswith("browserai_list")), None)
        number = uuid.uuid4().hex
        if Model.calls and listing and not outputs:
            item = {"type": "function_call", "id": "fc_" + number, "call_id": "call_" + number, "name": listing[1], "arguments": json.dumps({"directory": project})}
            if listing[0]: item["namespace"] = listing[0]
        else: item = {"type": "message", "role": "assistant", "id": "msg_" + number, "content": [{"type": "output_text", "text": "done"}]}
        usage = {"input_tokens": 1, "input_tokens_details": {"cached_tokens": 0}, "output_tokens": 1, "output_tokens_details": None, "total_tokens": 2}
        events = [{"type": "response.created", "response": {"id": "resp_" + number}}, {"type": "response.output_item.done", "item": item},
                  {"type": "response.completed", "response": {"id": "resp_" + number, "usage": usage}}]
        self.answer("".join(f"event: {one['type']}\ndata: {json.dumps(one)}\n\n" for one in events).encode(), "text/event-stream")

def relay_starts():
    """Every relay the data root's process log names, by the line each writes as it starts to watch its client: creation time by pid and creation time, because Windows hands a pid out again."""
    folder, found = os.path.join(data, "logs"), {}
    for name in os.listdir(folder) if os.path.isdir(folder) else ():
        for line in open(os.path.join(folder, name), encoding="utf-8", errors="replace"):
            stamp = re.search(r"pid=(\d+)@(\d+)\s+BrowserAI\.Startup.*Watching the MCP client", line)
            if stamp: found[int(stamp[1]), int(stamp[2])] = int(stamp[2])
    return found
def codex_thread(case, number, calls):
    """One `codex exec`: when its first model request went out after its BrowserAI started, and what it offered."""
    Model.seen, Model.calls = [], calls
    before = set(relay_starts().items()); load, free = processor_times(), free_commit(); task_run = {}
    options = [option for pair in ("approval_policy=\"never\"", "sandbox_mode=\"read-only\"", "project_doc_max_bytes=0", "features.plugins=false", "analytics.enabled=false",
               "check_for_update_on_startup=false", "model=\"scripted\"", "model_provider=\"scripted\"",
               f"model_providers.scripted={{ name = \"scripted\", base_url = \"http://127.0.0.1:{server.server_port}\", wire_api = \"responses\", env_key = \"SCRIPTED_KEY\" }}") for option in ("-c", pair)]
    running = threading.Thread(target=lambda: task_run.update(ran=run_the_task())) if case == "with the task run" else None
    if running: running.start()
    started = ticks()
    ran = in_a_job([codex, "exec", *options, "--json", "--skip-git-repo-check", "-C", project, "Use the BrowserAI tools."], env=dict(clean, CODEX_HOME=codex_home, SCRIPTED_KEY="not-a-key"), cwd=project)
    if running: running.join(HANG)
    asked = task_run["ran"][0] if running else None
    with open(os.path.join(out, f"codex-{case.replace(' ', '-')}-{number}.txt"), "w", encoding="utf-8", newline="\n") as kept: kept.write(ran.stdout + "\n--- standard error ---\n" + ran.stderr)
    relays = sorted(set(relay_starts().items()) - before, key=lambda one: one[1]); first = Model.seen[0] if Model.seen else None
    before_it = [one for one in relays if first and one[1] < first["when"]]  # Codex can start its server twice: the last one before the request is the thread's
    rows.append(("codex", case, ms(first["when"], before_it[-1][1]) if before_it else None, bool(first and first["ours"])))
    say("codex", case=case, run=number, free_commit_gb=free, machine_busy_percent=busy(load), exit=ran.returncode, relays=len(relays), requests=len(Model.seen),
        relays_after_codex_ms=[ms(one[1], started) for one in relays],
        first_request_after_relay_ms=rows[-1][2],
        offered=first and first["ours"], other_tools=first and first["others"],
        task_after_codex_ms=ms(asked, started) if asked else None,
        call_answered_after_first_request_ms=ms(Model.seen[1]["when"], first["when"]) if len(Model.seen) > 1 else None,
        answer=Model.seen[1]["outputs"][:1] if len(Model.seen) > 1 else None)

def spread(values):
    values = sorted(value for value in values if value is not None)
    return f"n={len(values)} min={values[0]} median={round(statistics.median(values), 1)} max={values[-1]}" if values else "none"

def tasks():
    """The sign-in tasks of the suite's pack, by the name its install hook gives them."""
    return {line.split('","')[0].strip('"\\') for line in quiet(["schtasks.exe", "/query", "/fo", "CSV", "/nh"]).stdout.splitlines() if PACK + " sign-in" in line}
CLASSES = r"Software\Classes"; TOASTS = CLASSES + r"\AppUserModelId\velopack." + PACK
def values_under(path):
    """Every value under a key of the user's own, its subkeys included: (key, name, text)."""
    try: key = winreg.OpenKey(winreg.HKEY_CURRENT_USER, path)
    except OSError: return
    with key:
        keys, values, _ = winreg.QueryInfoKey(key)
        for number in range(values):
            name, value, _ = winreg.EnumValue(key, number); yield path, name, str(value)
        below = [winreg.EnumKey(key, number) for number in range(keys)]
    for name in below: yield from values_under(path + "\\" + name)
def names_this_install(text): return base.lower() in text.lower()
def drop_key(path):
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path, 0, winreg.KEY_ALL_ACCESS) as key:
        while winreg.QueryInfoKey(key)[0]: drop_key(path + "\\" + winreg.EnumKey(key, 0))
    winreg.DeleteKey(winreg.HKEY_CURRENT_USER, path)
def path_entries():
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment") as key: text, kind = winreg.QueryValueEx(key, "Path")
    return text.split(";"), kind
def processes_of_this_install():
    """The processes whose program lies in this install's folder, by full path and never by name: (pid, path)."""
    ids, size, found = (wintypes.DWORD * 16384)(), wintypes.DWORD(), []
    kernel.K32EnumProcesses(ids, ctypes.sizeof(ids), ctypes.byref(size))
    for pid in ids[:size.value // ctypes.sizeof(wintypes.DWORD)]:
        handle = kernel.OpenProcess(0x1000, False, pid)
        if not handle: continue
        path, length = ctypes.create_unicode_buffer(32768), wintypes.DWORD(32768)
        if kernel.QueryFullProcessImageNameW(wintypes.HANDLE(handle), 0, path, ctypes.byref(length)) and names_this_install(path.value): found.append((pid, path.value.replace(base, "<scratch>")))
        kernel.CloseHandle(wintypes.HANDLE(handle))
    return found
SHORTCUTS = os.path.join(os.environ["APPDATA"], "Microsoft", "Windows", "Start Menu", "Programs")
def shortcuts_of_this_install():
    for name in os.listdir(SHORTCUTS):
        if name.lower().endswith(".lnk"):
            raw = open(os.path.join(SHORTCUTS, name), "rb").read()
            if any(base.lower().encode(form) in raw.lower() for form in ("utf-16-le", "mbcs")): yield os.path.join(SHORTCUTS, name)
def keys_of_the_pack():
    """The keys an install of the suite's pack makes for the user, by the pack's name: its uninstall entry, the folder links' scheme
    and the class its toasts start. None is there before the install, or the script refuses to run."""
    activator = next((text for _, name, text in values_under(TOASTS) if name == "CustomActivator"), None)
    return [one for one in (UNINSTALL_KEY, CLASSES + r"\browserai-test", CLASSES + r"\CLSID" + "\\" + activator if activator else None) if one and any(True for _ in values_under(one))]
def toasts_named(): return any(name == "CustomActivator" for _, name, _ in values_under(TOASTS))
def drop_toasts():
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, TOASTS, 0, winreg.KEY_SET_VALUE) as key: winreg.DeleteValue(key, "CustomActivator")
def left_here():
    """What of this install is still on the machine, each named so that a person can take it away."""
    return [f"process {pid} {path}" for pid, path in processes_of_this_install()] + [f"task {name}" for name in sorted(tasks())] \
        + [f"PATH entry {one.replace(base, '<scratch>')}" for one in path_entries()[0] if names_this_install(one)] + [f"shortcut {os.path.basename(one)}" for one in shortcuts_of_this_install()] \
        + [f"key HKCU\\{one}" for one in keys_of_the_pack()] \
        + ([f"value HKCU\\{TOASTS}, CustomActivator"] if toasts_named() else [])
def take_off():
    """Takes the install off the machine: through its own uninstaller, then by name what that left, the folder last and
    only when nothing else is left, because the uninstaller is in it. Every step is tried whatever the one before it did."""
    def attempt(what, step):
        try: return step()
        except Exception as error: say("a step of the removal failed", step=what, why=f"{type(error).__name__}: {error}".replace(base, "<scratch>")[:300])
    def close_relays():
        for relay in list(RELAYS):
            try: relay.process.stdin.close(); relay.process.wait(30)
            except (OSError, subprocess.TimeoutExpired): relay.process.kill()
    def uninstall():
        updater = os.path.join(root, "Update.exe")
        if not os.path.exists(updater): return
        say("uninstalled", exit=quiet([updater, "--uninstall", "--silent"], env=installers).returncode)
        wait_for("the uninstall's removal", lambda: not os.path.exists(os.path.join(root, "current")), 0.5)
    def path_entry():
        entries, kind = path_entries(); kept = [one for one in entries if not names_this_install(one)]
        if kept != entries:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Environment", 0, winreg.KEY_SET_VALUE) as key: winreg.SetValueEx(key, "Path", 0, kind, ";".join(kept))
    attempt("the relays", close_relays); attempt("the background", stop); attempt("the uninstaller", uninstall)
    before = attempt("what the uninstaller left", left_here)
    if before: say("the uninstaller left", what=before)
    attempt("the tasks", lambda: [quiet(["schtasks.exe", "/delete", "/f", "/tn", name]) for name in tasks()]); attempt("the PATH entry", path_entry)
    attempt("the shortcuts", lambda: [os.remove(one) for one in shortcuts_of_this_install()]); attempt("the keys", lambda: [drop_key(one) for one in keys_of_the_pack()])
    if toasts_named(): attempt("the toasts' class", drop_toasts)
    if os.path.isdir(os.path.join(data, "logs")): attempt("the logs' copy", lambda: shutil.copytree(os.path.join(data, "logs"), os.path.join(out, "logs")))
    after = attempt("what is left", left_here); after = ["a reading of what is left that failed"] if after is None else after
    if not after:
        shutil.rmtree(base, ignore_errors=True)
        if os.path.exists(base): after = ["folder " + base]
    say("clearance", left=[one.replace(base, "<scratch>") for one in after])
    attempt("the installer lock", lambda: installer_lock("-Release"))
    return after

def installer_lock(what): return quiet(["pwsh.exe", "-NoProfile", "-NonInteractive", "-File", os.path.join(repository, "build", "InstallerLock.ps1"), what, "-HolderPid", str(os.getpid())])
lock = installer_lock("-Take")
if lock.returncode: sys.exit("the installer lock: " + lock.stdout + lock.stderr)
already = left_here()
if already:  # an install this script did not make, so it is not this script's to take off
    installer_lock("-Release"); shutil.rmtree(base, ignore_errors=True); sys.exit("an install of the suite's pack is there already: " + "; ".join(already))
server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Model); server.daemon_threads = True
threading.Thread(target=server.serve_forever, daemon=True).start()
rows, failure = [], None
try:
    with open(os.path.join(claude_home, ".claude.json"), "w", encoding="utf-8") as seed:
        seed.write('{"hasCompletedOnboarding":true,"autoUpdates":false,"bypassPermissionsModeAccepted":false}')
    installed = quiet([setup, "--silent", "--log", os.path.join(out, "setup.log"), "--installto", root], env=installers)
    say("installed", exit=installed.returncode); (task,) = tasks()
    def registered():
        """Claude Code's entry once both clients have one, which the install hook writes, and where it ran out of time the background's pass."""
        try: entry = json.load(open(os.path.join(claude_home, ".claude.json"), encoding="utf-8"))["mcpServers"]["browserai"]; both = "[mcp_servers.browserai]" in open(os.path.join(codex_home, "config.toml"), encoding="utf-8").read()
        except (OSError, ValueError, KeyError): return None
        return entry if both else None
    entry = registered(); by_the_hook = entry is not None
    if not entry: run_the_task(); entry = wait_for("the registration", registered, 0.5); stop()
    say("registered", by_the_hook=by_the_hook, program_is_the_installs=os.path.samefile(entry["command"], app), arguments=[one.replace(base, "<scratch>") for one in entry["args"]],
        codex=open(os.path.join(codex_home, "config.toml"), encoding="utf-8").read().replace(base.replace("\\", "\\\\"), "<scratch>").replace(base, "<scratch>"))
    say("versions", codex=quiet([codex, "--version"], env=dict(clean, CODEX_HOME=codex_home)).stdout.strip())
    target = os.path.join(data, "browsers", os.path.basename(chromium)); marks = ("INSTALLATION_COMPLETE", "DEPENDENCIES_VALIDATED")
    shutil.copytree(chromium, target, ignore=lambda folder, names: marks if os.path.samefile(folder, chromium) else ())
    for mark in marks:
        if os.path.exists(os.path.join(chromium, mark)): shutil.copy2(os.path.join(chromium, mark), target)

    for number in range(1, runs + 1):  # the relay alone, with no background at all
        load, free = processor_times(), free_commit(); relay = Relay(entry); hello, listed, count = relay.greet(); used = busy(load); relay.close()
        rows.append(("alone", ms(hello, relay.created), ms(listed, relay.created))); say("relay alone", run=number, free_commit_gb=free, machine_busy_percent=used, initialize_ms=rows[-1][1], list_ms=rows[-1][2], tools=count, browserai=relay.version)

    for number in range(1, runs + 1):  # the cold path: the task and a client at the same moment
        if background(): raise RuntimeError("a background runs before the task has")
        moment, load, free = {}, processor_times(), free_commit()
        def watch():
            held = wait_for("the background's record", background); moment["record"], moment["held"] = ticks(), held
        watching = threading.Thread(target=watch, daemon=True); asked = ticks(); watching.start()
        running = threading.Thread(target=lambda: moment.update(ran=run_the_task())); running.start()
        relay = Relay(entry); hello, listed, _ = relay.greet()
        sent = ticks(); answered, _ = relay.call("browserai_list", directory=project)
        session = os.path.join(out, "sessions", str(number))
        opened, _ = relay.call("browserai_init", directory=session, purpose="the timing of the first calls after sign-in", headed=False, transcript=False, captureNetwork=False, idleMinutes=10)
        loaded, _ = relay.call("browser_navigate", session=session, url="data:text/html,<title>first</title>", why="the timing of the first page after sign-in")
        used = busy(load); watching.join(HANG); running.join(HANG)
        row = dict(background_created_ms=ms(moment["held"][1], asked), record_ms=ms(moment["record"], asked), initialize_ms=ms(hello, asked), call_sent_ms=ms(sent, asked),
                   first_call_answered_ms=ms(answered, asked), session_open_ms=ms(opened, asked), page_loaded_ms=ms(loaded, asked), scheduler_tool_ms=ms(moment["ran"][1], moment["ran"][0]))
        rows.append(("cold", row)); say("cold path", run=number, free_commit_gb=free, machine_busy_percent=used, **row)
        try: relay.call("browserai_destroy", directory=session, why="the timing is taken")
        except RuntimeError as error: say("the session was not removed whole", run=number, why=str(error).replace(out, "<out>")[:300])
        relay.close(); stop()

    for case, calls in (("with no background", False), ("with the background up", True), ("with the task run", True)):
        for number in range(1, runs + 1):
            if case == "with the background up" and not background(): run_the_task(); wait_for("the background's record", background)
            codex_thread(case, number, calls)
            if case == "with the task run": wait_for("the background's record", background); stop()
        stop()
except BaseException as error:  # reported after the machine is as it was
    failure = error
finally:
    left = take_off()

for title, values in [("relay alone, initialize", [row[1] for row in rows if row[0] == "alone"]), ("relay alone, tools/list", [row[2] for row in rows if row[0] == "alone"])] \
        + [("cold path, " + name, [row[1][name] for row in rows if row[0] == "cold"]) for name in next((row[1] for row in rows if row[0] == "cold"), {})] \
        + [(f"codex {case}, the first request after the server's start, BrowserAI's tools in it {sum(row[3] for row in rows if row[0] == 'codex' and row[1] == case)} of {sum(row[0] == 'codex' and row[1] == case for row in rows)}",
            [row[2] for row in rows if row[0] == "codex" and row[1] == case]) for case in dict.fromkeys(row[1] for row in rows if row[0] == "codex")]:
    say("spread", what=title, ms=spread(values))
if failure: raise failure
if left: sys.exit("left on the machine: " + "; ".join(left))

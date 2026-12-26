# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""Times an installed BrowserAI from its sign-in task to the first answered call, and the first
request a Codex thread sends beside it. Installs the suite's own pack into scratch, with scratch
client homes and an empty update feed, and takes it off again at the end. No window.

usage: python -I measure.py <repository> <codex.exe> <provisioned chromium folder> <out folder> <runs>

Every time is taken on one clock, the wall clock's 100 ns ticks, because the start of a process is
read from Windows as a FILETIME and has to be set against moments this script reads itself."""
import ctypes, http.server, json, os, re, shutil, statistics, subprocess, sys, threading, time, uuid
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
kernel.OpenProcess.restype = wintypes.HANDLE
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
def busy(since):
    """The share of the machine's processor time that was in use since `since`, whatever used it."""
    idle, total = (now - then for now, then in zip(processor_times(), since))
    return round(100 * (1 - idle / total)) if total else None

class Relay:
    """A relay, started the way the install's registration starts it, spoken to as an MCP client."""
    def __init__(self, entry):
        self.started = ticks()
        self.process = subprocess.Popen([entry["command"], *entry["args"]], env=clean, cwd=project, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        stderr=subprocess.DEVNULL, text=True, encoding="utf-8", creationflags=NO_WINDOW)
        self.created = created_of(self.process.pid); self.next = 0
    def ask(self, method, parameters):
        self.next += 1
        self.process.stdin.write(json.dumps({"jsonrpc": "2.0", "id": self.next, "method": method, "params": parameters}) + "\n"); self.process.stdin.flush()
        for line in self.process.stdout:
            answer = json.loads(line)
            if answer.get("id") == self.next and "method" not in answer: return ticks(), answer.get("result") or {"error": answer.get("error")}
        raise RuntimeError(f"the relay ended before it answered {method}")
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
        self.process.stdin.close(); self.process.wait(HANG)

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
    with open(held[2], "r+b", buffering=0) as pipe:
        pipe.write(b'{"jsonrpc":"2.0","id":"browserai-start-1","method":"browserai/stop","params":{}}\n'); pipe.read(4096)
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
    """Every relay the data root's process log names, by the line each writes as it starts to watch its client: creation time by pid."""
    folder, found = os.path.join(data, "logs"), {}
    for name in os.listdir(folder) if os.path.isdir(folder) else ():
        for line in open(os.path.join(folder, name), encoding="utf-8", errors="replace"):
            stamp = re.search(r"pid=(\d+)@(\d+)\s+BrowserAI\.Startup.*Watching the MCP client", line)
            if stamp: found.setdefault(int(stamp[1]), int(stamp[2]))
    return found
def codex_thread(case, number, calls):
    """One `codex exec`: when its first model request went out after its BrowserAI started, and what it offered."""
    Model.seen, Model.calls = [], calls
    before = set(relay_starts().items()); load = processor_times(); asked = run_the_task()[0] if case == "with the task run" else None
    options = [option for pair in ("approval_policy=\"never\"", "sandbox_mode=\"read-only\"", "project_doc_max_bytes=0", "features.plugins=false", "analytics.enabled=false",
               "check_for_update_on_startup=false", "model=\"scripted\"", "model_provider=\"scripted\"",
               f"model_providers.scripted={{ name = \"scripted\", base_url = \"http://127.0.0.1:{server.server_port}\", wire_api = \"responses\", env_key = \"SCRIPTED_KEY\" }}") for option in ("-c", pair)]
    started = ticks()
    ran = quiet([codex, "exec", *options, "--json", "--skip-git-repo-check", "-C", project, "Use the BrowserAI tools."], env=dict(clean, CODEX_HOME=codex_home, SCRIPTED_KEY="not-a-key"), cwd=project)
    with open(os.path.join(out, f"codex-{case.replace(' ', '-')}-{number}.txt"), "w", encoding="utf-8", newline="\n") as kept: kept.write(ran.stdout + "\n--- standard error ---\n" + ran.stderr)
    relays = sorted(set(relay_starts().items()) - before, key=lambda one: one[1]); first = Model.seen[0] if Model.seen else None
    rows.append(("codex", case, ms(first["when"], relays[0][1]) if first and relays else None, bool(first and first["ours"])))
    say("codex", case=case, run=number, machine_busy_percent=busy(load), exit=ran.returncode, relays=len(relays), requests=len(Model.seen),
        relay_after_codex_ms=ms(relays[0][1], started) if relays else None,
        first_request_after_relay_ms=rows[-1][2],
        offered=first and first["ours"], other_tools=first and first["others"],
        task_after_codex_ms=ms(asked, started) if asked else None,
        call_answered_after_first_request_ms=ms(Model.seen[1]["when"], first["when"]) if len(Model.seen) > 1 else None,
        answer=Model.seen[1]["outputs"][:1] if len(Model.seen) > 1 else None)

def spread(values):
    values = sorted(value for value in values if value is not None)
    return f"n={len(values)} min={values[0]} median={round(statistics.median(values), 1)} max={values[-1]}" if values else "none"

lock = quiet(["pwsh.exe", "-NoProfile", "-NonInteractive", "-File", os.path.join(repository, "build", "InstallerLock.ps1"), "-Take", "-HolderPid", str(os.getpid())])
if lock.returncode: sys.exit("the installer lock: " + lock.stdout + lock.stderr)
server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Model); server.daemon_threads = True
threading.Thread(target=server.serve_forever, daemon=True).start()
rows, failure = [], None
try:
    with open(os.path.join(claude_home, ".claude.json"), "w", encoding="utf-8") as seed:
        seed.write('{"hasCompletedOnboarding":true,"autoUpdates":false,"bypassPermissionsModeAccepted":false}')
    tasks = lambda: {line.split('","')[0].strip('"\\') for line in quiet(["schtasks.exe", "/query", "/fo", "CSV", "/nh"]).stdout.splitlines() if PACK + " sign-in" in line}
    if tasks(): sys.exit("a sign-in task of the suite's pack is there already: " + str(tasks()))
    installed = quiet([setup, "--silent", "--log", os.path.join(out, "setup.log"), "--installto", root], env=installers)
    say("installed", exit=installed.returncode); (task,) = tasks()
    entry = json.load(open(os.path.join(claude_home, ".claude.json"), encoding="utf-8"))["mcpServers"]["browserai"]
    say("registered", program_is_the_installs=os.path.samefile(entry["command"], app), arguments=[one.replace(base, "<scratch>") for one in entry["args"]],
        codex=open(os.path.join(codex_home, "config.toml"), encoding="utf-8").read().replace(base.replace("\\", "\\\\"), "<scratch>").replace(base, "<scratch>"))
    say("versions", codex=quiet([codex, "--version"], env=dict(clean, CODEX_HOME=codex_home)).stdout.strip())
    target = os.path.join(data, "browsers", os.path.basename(chromium)); marks = ("INSTALLATION_COMPLETE", "DEPENDENCIES_VALIDATED")
    shutil.copytree(chromium, target, ignore=lambda folder, names: marks if os.path.samefile(folder, chromium) else ())
    for mark in marks:
        if os.path.exists(os.path.join(chromium, mark)): shutil.copy2(os.path.join(chromium, mark), target)

    for number in range(1, runs + 1):  # the relay alone, with no background at all
        load = processor_times(); relay = Relay(entry); hello, listed, count = relay.greet(); used = busy(load); relay.close()
        rows.append(("alone", ms(hello, relay.created), ms(listed, relay.created))); say("relay alone", run=number, machine_busy_percent=used, initialize_ms=rows[-1][1], list_ms=rows[-1][2], tools=count, browserai=relay.version)

    for number in range(1, runs + 1):  # the cold path: the task and a client at the same moment
        if background(): raise RuntimeError("a background runs before the task has")
        moment, load = {}, processor_times()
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
        rows.append(("cold", row)); say("cold path", run=number, machine_busy_percent=used, **row)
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
    try: stop()
    except Exception as error: say("the background was not stopped", why=str(error))
    updater = os.path.join(root, "Update.exe")
    if os.path.exists(updater):
        say("uninstalled", exit=quiet([updater, "--uninstall", "--silent"], env=installers).returncode)
        try: wait_for("the uninstall's removal", lambda: not os.path.exists(os.path.join(root, "current")), 0.5)
        except TimeoutError as error: say("left", what=str(error))
    if os.path.isdir(os.path.join(data, "logs")): shutil.copytree(os.path.join(data, "logs"), os.path.join(out, "logs"))
    shutil.rmtree(base, ignore_errors=True)
    try: winreg.OpenKey(winreg.HKEY_CURRENT_USER, UNINSTALL_KEY).Close(); left = True
    except OSError: left = False
    say("clearance", folder=os.path.exists(base), uninstall_entry=left, tasks=sorted(tasks()))
    quiet(["pwsh.exe", "-NoProfile", "-NonInteractive", "-File", os.path.join(repository, "build", "InstallerLock.ps1"), "-Release", "-HolderPid", str(os.getpid())])

for title, values in [("relay alone, initialize", [row[1] for row in rows if row[0] == "alone"]), ("relay alone, tools/list", [row[2] for row in rows if row[0] == "alone"])] \
        + [("cold path, " + name, [row[1][name] for row in rows if row[0] == "cold"]) for name in next((row[1] for row in rows if row[0] == "cold"), {})] \
        + [(f"codex {case}, the first request after the server's start, BrowserAI's tools in it {sum(row[3] for row in rows if row[0] == 'codex' and row[1] == case)} of {sum(row[0] == 'codex' and row[1] == case for row in rows)}",
            [row[2] for row in rows if row[0] == "codex" and row[1] == case]) for case in dict.fromkeys(row[1] for row in rows if row[0] == "codex")]:
    say("spread", what=title, ms=spread(values))
if failure: raise failure

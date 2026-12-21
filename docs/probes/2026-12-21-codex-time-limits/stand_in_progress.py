# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""A stand-in MCP server that answers late. usage: stand_in_progress.py <log> <initialize delay s> <tool delay s>
Sends notifications/progress every second while a call runs
Newline JSON-RPC over stdio. Logs every frame it receives with a time, and nothing else."""
import json, sys, threading, time
log_path, init_delay, tool_delay = sys.argv[1], float(sys.argv[2]), float(sys.argv[3])
start = time.monotonic()
gate = threading.Lock()
def log(text):
    with gate, open(log_path, "a", encoding="utf-8") as f:
        f.write(f"{time.monotonic() - start:9.3f} {text}\n")
def send(message):
    with gate:
        try:
            sys.stdout.write(json.dumps(message) + "\n"); sys.stdout.flush()
        except OSError:
            return
def later(delay, message, label):
    def go():
        time.sleep(delay); send(message); log("answered " + label)
    threading.Thread(target=go, daemon=True).start()
log("started")
for line in sys.stdin:
    try:
        m = json.loads(line)
    except ValueError:
        continue
    method, ident = m.get("method"), m.get("id")
    log(f"received {method} id={ident} " + (json.dumps(m.get("params")) if method and method.startswith("notifications/cancel") else ""))
    if method == "initialize":
        later(init_delay, {"jsonrpc": "2.0", "id": ident, "result": {"protocolVersion": m["params"].get("protocolVersion", "2025-06-18"), "capabilities": {"tools": {}}, "serverInfo": {"name": "demo", "version": "1"}}}, "initialize")
    elif method == "tools/list":
        send({"jsonrpc": "2.0", "id": ident, "result": {"tools": [{"name": "wait", "description": "answers late", "inputSchema": {"type": "object", "properties": {}}, "annotations": {"readOnlyHint": True}}]}})
    elif method == "tools/call":
        log("call params " + json.dumps(m.get("params"))[:400])
        token = ((m.get("params") or {}).get("_meta") or {}).get("progressToken")
        def beat(token=token):
            for n in range(1, int(tool_delay)):
                time.sleep(1); send({"jsonrpc": "2.0", "method": "notifications/progress", "params": {"progressToken": token, "progress": n, "total": tool_delay, "message": "still working"}})
            log("progress sent")
        if token is not None: threading.Thread(target=beat, daemon=True).start()
        later(tool_delay, {"jsonrpc": "2.0", "id": ident, "result": {"content": [{"type": "text", "text": "done"}]}}, "tools/call")
    elif ident is not None and method:
        send({"jsonrpc": "2.0", "id": ident, "error": {"code": -32601, "message": "no such method"}})
log("stdin ended")

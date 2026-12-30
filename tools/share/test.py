"""Checks sharing of match logs against a stand-in for the relay, which first fails and then answers with a redirect as Google does.

    python tools/share/test.py
"""
import base64
import gzip
import http.server
import json
import os
import pathlib
import shutil
import subprocess
import sys
import threading

ROOT = pathlib.Path(__file__).resolve().parents[2]
LOGS = ROOT / "build/sharetest"
got, broken = [], True


class Relay(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass

    def answer(self, code, text=b"", **headers):
        self.send_response(code)
        for k, v in headers.items(): self.send_header(k, v)
        self.send_header("Content-Length", str(len(text))); self.end_headers(); self.wfile.write(text)

    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"]))
        if broken: return self.answer(500, b"broken")
        got.append(json.loads(body))
        self.answer(302, Location="/result")

    def do_GET(self): self.answer(200, b"ok")


def play(port):
    r = subprocess.run([os.environ["GODOT"], "--path", ROOT / "game", "--", "--scene=share", f"--relay=http://127.0.0.1:{port}/", f"--logs={LOGS}"], capture_output=True, text=True, timeout=120)
    out = [l for l in (r.stdout + r.stderr).splitlines() if l.startswith("news") or "ERROR" in l or "Exception" in l]
    print("\n".join(out)); return "\n".join(out)


shutil.rmtree(LOGS, ignore_errors=True); LOGS.mkdir(parents=True)
server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Relay)
threading.Thread(target=server.serve_forever, daemon=True).start()
ok = "Not sent yet" in play(server.server_port) and len((LOGS / "to-share.txt").read_text().split()) == 2 and not got
broken = False
ok &= "Thank you" in play(server.server_port) and len(got) == 4 and (LOGS / "to-share.txt").read_text() == ""
for m in got:
    ok &= m["format"] == "gungrid-log-1" and m["summary"] == (LOGS / f"{m['name']}.md").read_text() and gzip.decompress(base64.b64decode(m["log"])).decode() == (LOGS / f"{m['name']}.jsonl").read_text()
print("SHARE TEST PASSED" if ok else "SHARE TEST FAILED")
if got: (ROOT / "build/sharetest/request.json").write_text(json.dumps(got[0]))
sys.exit(not ok)

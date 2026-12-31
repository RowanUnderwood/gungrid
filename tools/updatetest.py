"""Updates a real build of the game through its menu, against a stand-in for GitHub: python tools/updatetest.py FOLDER PACKAGE

FOLDER holds an unpacked game and is changed. PACKAGE is the download it is offered as version 99.0.0.
"""
import glob
import hashlib
import http.server
import json
import os
import pathlib
import platform
import subprocess
import sys
import threading
import time

folder, package = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(glob.glob(sys.argv[2])[0]).resolve()
windows = os.name == "nt"
program = folder / ("GunGrid.exe" if windows else "GunGrid.x86_64")
target = package.name.split("-", 2)[2]
data, out = package.read_bytes(), folder.parent / "update-result.txt"
log = folder.parent / "update-output.txt"
damaged = False


class GitHub(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass

    def do_GET(self):
        if self.path == "/feed":
            url = f"http://127.0.0.1:{self.server.server_port}/file"
            body = json.dumps([{"tag_name": "v99.0.0", "draft": False, "body": "New in 99.0.0:\n- A test\n", "assets": [
                {"name": f"GunGrid-99.0.0-{target}", "size": len(data), "digest": "sha256:" + hashlib.sha256(data).hexdigest(), "browser_download_url": url}]}]).encode()
        else:
            body = data[:-1] + bytes([data[-1] ^ 1]) if damaged else data
        self.send_response(200); self.send_header("Content-Length", str(len(body))); self.end_headers(); self.wfile.write(body)


def state(): return {str(p.relative_to(folder)): (p.stat().st_size, p.stat().st_ino) for p in folder.rglob("*") if p.is_file()}


def run(want):
    out.unlink(missing_ok=True)
    args = [program, "--headless", "--", "--scene=update", f"--feed=http://127.0.0.1:{server.server_port}/feed", f"--out={out}"]
    with open(log, "wb") as f: code = subprocess.run(args, timeout=180, stdin=subprocess.DEVNULL, stdout=f, stderr=f, cwd=folder).returncode
    end = time.time() + 90
    while time.time() < end and not (out.exists() and out.read_text()): time.sleep(0.5)
    text = out.read_text() if out.exists() else "nothing"
    print(f"{'ok  ' if want in text else 'FAIL'} wanted '{want}', got '{text}'")
    if want not in text: print(f"exit code {code}; output of both versions:\n" + log.read_text(errors="replace")[-6000:])
    return want in text


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), GitHub)
threading.Thread(target=server.serve_forever, daemon=True).start()
print(platform.platform(), platform.machine())
(folder / "gungrid-settings.json").write_text("{}"); stray = next(p for p in folder.iterdir() if p.is_dir() and p.name.startswith("data_")) / "obsolete.txt"; stray.write_text("old")

before = state()
damaged = True; ok = run("damaged") and state() == before
print("unchanged after a damaged download:", state() == before)
damaged = False
if windows: subprocess.run(["icacls", str(folder), "/deny", "*S-1-1-0:(WD,AD)"], check=True, stdout=subprocess.DEVNULL)
else: folder.chmod(0o555)
ok &= run("may not write") and state() == before
if windows: subprocess.run(["icacls", str(folder), "/remove:d", "*S-1-1-0"], check=True, stdout=subprocess.DEVNULL)
else: folder.chmod(0o755)
if windows:
    # Another program keeps a file open. Everything moved so far has to go back.
    import ctypes
    kernel = ctypes.windll.kernel32; kernel.CreateFileW.restype = ctypes.c_void_p
    held = kernel.CreateFileW(str(stray), 0x80000000, 1, None, 3, 0, None)
    ok &= run("could not be written or replaced") and state() == before
    kernel.CloseHandle(ctypes.c_void_p(held))
ok &= run("clean")
after = state()
swapped = after[program.name][1] != before[program.name][1] and not stray.exists() and (folder / "gungrid-settings.json").read_text() == "{}"
print("files replaced, settings kept:", swapped)
print("UPDATE TEST PASSED" if ok and swapped else "UPDATE TEST FAILED")
sys.exit(not (ok and swapped))

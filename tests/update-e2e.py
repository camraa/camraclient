"""The update between two real builds of the app: the new version is kept when it opens, and the previous one comes back when the
new one is frozen, crashes or cannot start. Windows, macOS and Linux (with a screen, or xvfb-run and dbus-run-session).

  python tests/update-e2e.py <app> <newer build> <its version> [frozen exe]

<app>: CamraClient.exe, CAMRA.app or the folder of the Linux package. [frozen exe], Windows: a build whose window opens and
never answers (0.20.1); elsewhere a program that only waits. The builds are copied first: nothing is changed where they are.
"""
import hashlib, http.server, json, os, shutil, subprocess, sys, tempfile, threading, time

WIN, MAC = os.name == "nt", sys.platform == "darwin"
app, newer, version = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2]), sys.argv[3]
frozen = os.path.abspath(sys.argv[4]) if len(sys.argv) > 4 else None
WAIT = 30                                   # seconds before a version that does not answer is given up (120 in real life)
tmp = os.path.realpath(tempfile.mkdtemp(prefix="camra-update-"))
reports, manifest, files = [], {}, {}


class Site(http.server.BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def reply(self, body, code=200):
        self.send_response(code); self.send_header("Content-Length", str(len(body))); self.end_headers(); self.wfile.write(body)
    def do_GET(self):
        path = self.path.split("?")[0]
        if path == "/version.json": self.reply(json.dumps(manifest).encode())
        elif path in files: self.reply(open(files[path], "rb").read())
        else: self.reply(b"{}", 404)
    def do_POST(self):
        body = self.rfile.read(int(self.headers.get("Content-Length") or 0))
        if self.path == "/api/app/update-result": reports.append((json.loads(body), "Authorization" in self.headers))
        self.reply(b"{}")


site = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Site)
threading.Thread(target=site.serve_forever, daemon=True).start()
base = f"http://127.0.0.1:{site.server_port}"


def sha(f): return hashlib.sha256(open(f, "rb").read()).hexdigest()
def read(f):
    try: return json.load(open(f))
    except (OSError, ValueError): return None
def copy(a, b): shutil.copy2(a, b) if os.path.isfile(a) else shutil.copytree(a, b, symlinks=True)


class Case:
    """One computer: its own folder for the app and its own data."""
    def __init__(self, name, **env):
        self.name, self.dir = name, os.path.join(tmp, name)
        self.data = os.path.join(self.dir, "data")
        os.makedirs(self.data)
        json.dump({"siteUrl": base, "baseUrl": base + "/v1", "language": "fr"}, open(os.path.join(self.data, "settings.json"), "w"))
        self.root = os.path.join(self.dir, "CamraClient.exe" if WIN else "CAMRA.app" if MAC else "camra")
        self.exe = self.root if WIN else os.path.join(self.root, *(["Contents", "MacOS"] if MAC else []), "CamraClient")
        self.kept = os.path.join(self.dir, "CamraClient.old.exe") if WIN else self.root + ".old" + self.exe[len(self.root):]
        self.vars = {"CAMRA_DATA_DIR": self.data, "CAMRA_HOME": self.dir, "CAMRA_UPDATE_URL": base + "/version.json", "CAMRA_SITE_URL": base,
                     "CAMRA_BASE_URL": base + "/v1", "CAMRA_UPDATE_WAIT": str(WAIT), **env}
        if MAC:                              # "open" does not pass the variables on
            for k, v in self.vars.items(): subprocess.run(["launchctl", "setenv", k, v], check=True)
        reports.clear()

    def run(self, exe, *args): subprocess.Popen([exe, *args], env={**os.environ, **self.vars}, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

    def swapped(self, new):
        """As just after the update: the new version in place, the previous one aside. `new` puts the new one there."""
        copy(app, self.root + ".old" if not WIN else self.kept)
        new(self)
        json.dump({"from": "0.0.1", "to": version, "exe": self.exe, "kept": self.kept, "staged": True, "tries": 0}, open(os.path.join(self.data, "update.json"), "w"))
        manifest.clear(); manifest.update(version=version, url=base + "/again", sha256="0" * 64)      # still offered: must not be installed again
        self.run(self.kept, "--watch-update")

    def until(self, what, test, seconds):
        end = time.time() + seconds
        while not test():
            if time.time() > end:
                crashes = os.path.join(self.data, "crashes")
                for f in os.listdir(crashes) if os.path.isdir(crashes) else []: print(open(os.path.join(crashes, f)).read())
                print({f: read(os.path.join(self.data, f)) for f in ("update.json", "update-failed.json", "update-report.json")}, os.listdir(self.dir), reports)
                sys.exit(f"FAIL {self.name}: {what}")
            time.sleep(0.3)

    def accepted(self, build):
        self.until("the new version was not accepted", lambda: not os.path.exists(os.path.join(self.data, "update.json")) and reports, 120)
        assert reports == [({"version": version, "result": "ok"}, False)], reports
        assert sha(self.exe) == sha(build), "the new version is not in place"

    def returned(self, build):
        # "told": the page of the previous version opened and showed the message
        self.until("the previous version did not come back", lambda: (read(os.path.join(self.data, "update-failed.json")) or {}).get("told") and reports, WAIT + 120)
        assert read(os.path.join(self.data, "update-failed.json"))["version"] == version
        assert reports == [({"version": version, "result": "rollback"}, False)], reports
        assert sha(self.exe) == sha(build), "the previous version is not in place"
        assert not os.path.exists(os.path.join(self.data, "update.json"))

    def close(self):
        if WIN: subprocess.run(["taskkill", "/F", "/T", "/IM", "CamraClient.exe"], capture_output=True)
        else: subprocess.run(["pkill", "-KILL", "-f", self.dir])
        time.sleep(1)
        print("ok  ", self.name, flush=True)


def binary(root): return root if WIN else os.path.join(root, *(["Contents", "MacOS"] if MAC else []), "CamraClient")
def program(text):
    """A program that is not CAMRA in the place of the new version."""
    def put(case):
        if not WIN: copy(app, case.root)
        with open(case.exe, "w", newline="\n") as f: f.write(text)
    return put


try:
    if WIN:                                  # the whole way: start, find it, download it, replace, restart
        c = Case("installed at the start, by the first customers")
        copy(app, c.root)
        files["/new.exe"] = newer
        manifest.update(version="0.0.1", next={"version": version, "url": base + "/new.exe", "sha256": sha(newer), "percent": 100})
        c.run(c.exe)
        c.until("no update", lambda: os.path.exists(c.kept), 60)
        c.accepted(newer); c.close()

    c = Case("a version that opens is kept")
    c.swapped(lambda c: copy(newer, c.root)); c.accepted(binary(newer)); c.close()

    c = Case("computer restarted before the version was ready")
    copy(app, c.kept if WIN else c.root + ".old"); copy(newer, c.root)
    json.dump({"from": "0.0.1", "to": version, "exe": c.exe, "kept": c.kept, "staged": True, "tries": 1}, open(os.path.join(c.data, "update.json"), "w"))
    c.run(c.exe); c.accepted(binary(newer)); c.close()

    c = Case("a frozen version goes away", **({"CAMRA_NO_UPDATE": "1"} if WIN else {}))
    c.swapped((lambda c: copy(frozen, c.root)) if WIN else program("#!/bin/sh\nexec sleep 600\n")); c.returned(binary(app)); c.close()

    c = Case("a version that crashes goes away")
    c.swapped((lambda c: copy(os.path.join(os.environ["SystemRoot"], "System32", "where.exe"), c.root)) if WIN else program("#!/bin/sh\nexit 1\n")); c.returned(binary(app)); c.close()

    c = Case("a version that cannot start goes away")
    c.swapped(program("not a program")); c.returned(binary(app)); c.close()
finally:
    if MAC:
        for k in ("DATA_DIR", "HOME", "UPDATE_URL", "SITE_URL", "BASE_URL", "UPDATE_WAIT"): subprocess.run(["launchctl", "unsetenv", "CAMRA_" + k])
print("update test ok")

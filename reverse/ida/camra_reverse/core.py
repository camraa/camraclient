"""What does not depend on IDA: CAMRA account, call to the model, reading of its answer, analysis project of the app.

Python 3.8+, no dependency. The Java twin of this file is ../../ghidra/src/main/java/camra/Core.java.
"""
import json
import locale
import os
import re
import secrets
import ssl
import time
import urllib.error
import urllib.request

VERSION = "0.1.0"
SITE = "https://camra.fr"
API = "https://api.camra.fr/v1"
MODELS = ["camra-gpt", "camra-arion", "camra-beast"]
# Reservation made by the API before it answers: same cap as the other CAMRA clients (vscode/lib/api.js).
BEAST_MAX_OUTPUT = 32000
MAX_CODE = 60000        # characters of code sent
MAX_ANSWER = 2_000_000  # characters kept of an answer
MAX_VARIABLES, MAX_COMMENTS, MAX_COMMENT = 60, 12, 300

HERE = os.path.dirname(os.path.abspath(__file__))
SHARED = os.path.join(HERE, "shared") if os.path.isdir(os.path.join(HERE, "shared")) else os.path.join(HERE, "..", "..", "shared")
LANGUAGES = {"en": "English", "fr": "French", "es": "Spanish", "de": "German", "it": "Italian", "pt": "Portuguese", "ru": "Russian", "zh": "Chinese"}
# locale.getlocale() gives names such as "French_France" on Windows
_WINDOWS = {"english": "en", "french": "fr", "spanish": "es", "german": "de", "italian": "it", "portuguese": "pt", "russian": "ru", "chinese": "zh"}
C_WORDS = set("""auto break case catch char class const continue default delete do double else enum extern false float for goto if inline int
long namespace new nullptr operator private protected public register return short signed sizeof static struct switch template this throw true
try typedef union unsigned using virtual void volatile while bool""".split())
# Names made by the tool itself: IDA refuses them, and they are the ones worth replacing
TOOL_NAME = re.compile(r"^(j_|thunk_)?(sub|loc|locret|off|byte|word|dword|qword|unk|asc|stru|nullsub|FUN|LAB|DAT|PTR)_[0-9a-f]+(_\d+)?$", re.I)


def _shared(name):
    with open(os.path.join(SHARED, name), encoding="utf-8") as f:
        return f.read()


# ---------------------------------------------------------------- language

def pick_language(choice=""):
    name = choice or os.environ.get("LC_ALL") or os.environ.get("LANG") or ""
    if name.upper() in ("", "C", "POSIX", "C.UTF-8"):
        try:
            name = locale.getlocale()[0] or ""
        except ValueError:
            name = ""
        if os.name == "nt":
            try:
                import ctypes
                name = locale.windows_locale.get(ctypes.windll.kernel32.GetUserDefaultUILanguage(), name)
            except Exception:  # an unusual Windows: keep the locale of the process
                pass
    name = name.lower()
    code = _WINDOWS.get(re.split(r"[_ (]", name)[0], name[:2])
    return code if code in LANGUAGES else "en"


class Texts:
    def __init__(self, language=""):
        everything = json.loads(_shared("l10n.json"))
        self.language = pick_language(language)
        self._t = everything[self.language]

    def __call__(self, key, **values):
        text = self._t[key]
        for name, value in values.items():
            text = text.replace("{%s}" % name, str(value))
        return text


def number(n):
    return "{:,}".format(int(n)).replace(",", "\u202f")


# ---------------------------------------------------------------- what stays on this computer

def camra_home():
    return os.path.join(os.environ.get("CAMRA_HOME") or os.path.expanduser("~"), ".config", "camra")


def replace(tmp, file):
    """os.replace. Windows refuses it while another thread, CAMRA or an antivirus has the file open: that lasts an instant."""
    for i in range(20):
        try:
            return os.replace(tmp, file)
        except PermissionError:
            if i == 19:
                raise
            time.sleep(0.05)


class Store:
    """Key and settings, shared by the IDA and Ghidra plugins. Readable by the user only."""

    def __init__(self):
        self.file = os.path.join(camra_home(), "reverse", "settings.json")

    def read(self):
        try:
            with open(self.file, encoding="utf-8") as f:
                data = json.load(f)
            return data if isinstance(data, dict) else {}
        except (OSError, ValueError):
            return {}

    def set(self, **change):
        data = {**self.read(), **change}
        os.makedirs(os.path.dirname(self.file), mode=0o700, exist_ok=True)
        tmp = "%s.%d.tmp" % (self.file, os.getpid())
        with open(os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600), "w", encoding="utf-8") as f:
            json.dump({k: v for k, v in data.items() if v}, f)
        replace(tmp, self.file)

    def get(self, name, default=""):
        value = self.read().get(name)
        return value if isinstance(value, str) and value else default


# ---------------------------------------------------------------- camra.fr

class ApiError(Exception):
    def __init__(self, status, message):
        super().__init__(message)
        self.status = status


class Stopped(Exception):
    pass


def _tls():
    context = ssl.create_default_context()
    if not context.cert_store_stats().get("x509_ca"):  # Python of python.org on a Mac: no certificate until a script is run
        try:
            import certifi
            context.load_verify_locations(certifi.where())
        except ImportError:
            pass
    return context


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):   # the key must never follow a redirection to another host
        return None


def _open(url, body=None, key="", timeout=20):
    headers = {"User-Agent": "camra-ida/" + VERSION, "Content-Type": "application/json", "Accept": "application/json, text/event-stream"}
    if key:
        headers["Authorization"] = "Bearer " + key
    data = None if body is None else json.dumps(body).encode("utf-8")
    opener = urllib.request.build_opener(urllib.request.HTTPSHandler(context=_tls()), _NoRedirect())
    try:
        return opener.open(urllib.request.Request(url, data=data, headers=headers), timeout=timeout)
    except urllib.error.HTTPError as e:
        text = e.read(20000).decode("utf-8", "replace")
        try:
            error = json.loads(text).get("error")
            message = error.get("message") if isinstance(error, dict) else error
        except (ValueError, AttributeError):
            message = ""
        raise ApiError(e.code, str(message or "HTTP %d" % e.code)[:400]) from None


def _json(url, body=None, key=""):
    with _open(url, body, key) as r:
        return json.loads(r.read(1_000_000).decode("utf-8"))


class Api:
    def __init__(self, store):
        self.store = store

    @property
    def key(self):
        return self.store.get("key")

    def _url(self, name, default):   # changed by hand in settings.json, for the tests
        return self.store.get(name, default).rstrip("/")

    def sign_in(self, device, on_code, stopped):
        """Same code flow as the CAMRA app. Returns "approved", "denied" or "expired"."""
        site = self._url("site", SITE)
        start = _json(site + "/api/app/link/start", {"client": "camra-ida", "version": "ida " + VERSION, "device_name": device[:64]})
        on_code(start["user_code"], start.get("verify_url") or "%s/app/link/?code=%s" % (site, start["user_code"]))
        end = time.monotonic() + start.get("expires_in", 600)
        while time.monotonic() < end:
            for _ in range(int(max(1, start.get("interval", 3)) * 5)):
                if stopped():
                    raise Stopped()
                time.sleep(0.2)
            try:
                r = _json(site + "/api/app/link/poll", {"code": start["code"]})
            except ApiError as e:
                if e.status < 500 and e.status != 429:
                    raise
                continue
            except OSError:
                continue   # connection lost for a moment: try again until the code expires
            if r.get("status") == "approved" and r.get("api_key"):
                self.store.set(key=r["api_key"])
                return "approved"
            if r.get("status") != "pending":
                return r.get("status") or "expired"
        return "expired"

    def balance(self):
        """Token balance, or None when it is not known."""
        try:
            j = _json(self._url("api", API) + "/account", key=self.key)
        except (OSError, ValueError, ApiError):
            return None
        for name, value in j.items():
            if name.lower().endswith("tokens") and isinstance(value, dict) and isinstance(value.get("remaining"), (int, float)):
                return value["remaining"]
        return next((j[n] for n in ("remaining_tokens", "balance") if isinstance(j.get(n), (int, float))), None)

    def chat(self, model, messages, stopped=lambda: False):
        """One answer, streamed so that it can be stopped. Returns its text."""
        payload = {"model": model, "messages": messages, "stream": True}
        if model == "camra-beast":
            payload["max_tokens"] = BEAST_MAX_OUTPUT
        text, size = [], 0
        with _open(self._url("api", API) + "/chat/completions", payload, self.key, timeout=300) as r:
            if "event-stream" not in (r.headers.get("Content-Type") or ""):
                return str(json.loads(r.read(MAX_ANSWER))["choices"][0]["message"].get("content") or "")
            for raw in r:
                if stopped():
                    raise Stopped()
                line = raw.decode("utf-8", "replace").strip()
                if not line.startswith("data:"):
                    continue
                if line[5:].strip() == "[DONE]":
                    break
                try:
                    chunk = json.loads(line[5:])
                except ValueError:
                    continue
                if chunk.get("error"):
                    error = chunk["error"]
                    raise ApiError(500, str(error.get("message") if isinstance(error, dict) else error)[:400])
                part = ((chunk.get("choices") or [{}])[0].get("delta") or {}).get("content")
                if isinstance(part, str):
                    text.append(part)
                    size += len(part)
                    if size > MAX_ANSWER:
                        break
        return "".join(text)


# ---------------------------------------------------------------- the question and the answer

class Function:
    """What is sent for one function, and what is needed to put the proposals back in the right place."""

    def __init__(self, address, name, lines, variables=(), user_named=(), prototype="", target="", callers=(), callees=(), decompiled=True, summary=""):
        self.address, self.name, self.prototype, self.target = address, name, prototype, target
        self.lines = lines                    # [(text, address or None)]
        self.variables = list(variables)      # names that can be changed
        self.user_named = set(user_named)     # of them, those the user has already chosen
        self.callers, self.callees = list(callers), list(callees)
        self.decompiled, self.summary = decompiled, summary   # summary: comment the function already has
        size, self.sent = 0, 0
        for text, _ in lines:
            size += len(text) + 1
            if size > MAX_CODE:
                break
            self.sent += 1


def messages(function, question, language):
    marker = "CODE " + secrets.token_hex(8)   # the program cannot guess it, so it cannot close the block
    code = "\n".join("%d: %s" % (i + 1, text) for i, (text, _) in enumerate(function.lines[:function.sent]))
    parts = [
        "Tool: IDA. Target: " + (function.target or "unknown"),
        "Function: %s at 0x%x" % (function.name, function.address),
        "Prototype: " + function.prototype if function.prototype else "",
        "Called by: " + ", ".join(function.callers[:15]) if function.callers else "",
        "Calls: " + ", ".join(function.callees[:40]) if function.callees else "",
        "Renamable variables: " + (", ".join(function.variables[:200]) or "none"),
        "This is assembly code: there is no decompiled code for this function." if not function.decompiled else "",
        "The function is long: its end is missing." if function.sent < len(function.lines) else "",
        "User's question: " + question.strip()[:2000] if question.strip() else "",
        "----- %s -----\n%s\n----- END %s -----" % (marker, code, marker),
    ]
    return [{"role": "system", "content": _shared("prompt.txt").replace("{language}", LANGUAGES[language])},
            {"role": "user", "content": "\n".join(p for p in parts if p)}]


def clean(text, limit=MAX_COMMENT):
    """One line without control or direction characters: what a binary can put in a comment must stay plain text."""
    text = re.sub(r"[\x00-\x1f\x7f-\x9f\u200b-\u200f\u2028-\u202e\u2060-\u2069\ufeff]+", " ", str(text or ""))
    text = re.sub(r" {2,}", " ", text).strip()
    return text if len(text) <= limit else text[:limit - 1].rstrip() + "…"


def valid_name(name):
    return bool(re.match(r"^[A-Za-z_][A-Za-z0-9_]{0,63}\Z", name)) and name not in C_WORDS and not TOOL_NAME.match(name)


class Change:
    """One proposal: kind is "function", "variable", "comment" or "summary"."""

    def __init__(self, kind, old, new, why="", line=0, address=None, checked=True):
        self.kind, self.old, self.new, self.why = kind, old, new, why
        self.line, self.address, self.checked = line, address, checked


class Answer:
    def __init__(self, summary="", explanation="", changes=(), readable=True):
        self.summary, self.explanation, self.changes, self.readable = summary, explanation, list(changes), readable


def _object(text):
    text = re.sub(r"(?s)<think>.*?</think>", "", text)
    start = text.find("{")
    for _ in range(50):
        if start < 0:
            break
        try:
            value = json.JSONDecoder(strict=False).raw_decode(text[start:])[0]
            if isinstance(value, dict) and ("explanation" in value or "summary" in value):
                return value
        except (ValueError, RecursionError):
            pass
        start = text.find("{", start + 1)
    return None


def _items(value):
    return [v for v in value if isinstance(v, dict)] if isinstance(value, list) else []


def read_answer(text, function):
    """Only what can really be applied is kept. An answer that cannot be read is still shown: it has been paid for."""
    j = _object(text)
    if j is None:
        return Answer(explanation=text.strip(), readable=False)
    changes = []
    name = str(j.get("name") or "").strip()
    if valid_name(name) and name != function.name:
        changes.append(Change("function", function.name, name, checked=bool(TOOL_NAME.match(function.name))))
    summary = clean(j.get("summary"))
    if summary and summary not in function.summary:
        changes.append(Change("summary", function.summary, summary, address=function.address))
    known, taken, seen = set(function.variables), set(function.variables), set()
    for v in _items(j.get("variables"))[:MAX_VARIABLES]:
        old, new = str(v.get("old") or "").strip(), str(v.get("new") or "").strip()
        if old in known and old not in seen and valid_name(new) and new not in taken:
            seen.add(old)
            taken.add(new)
            changes.append(Change("variable", old, new, clean(v.get("why")), checked=old not in function.user_named))
    used = set()
    for c in _items(j.get("comments")):
        line, comment = c.get("line"), clean(c.get("text"))
        if not isinstance(line, int) or isinstance(line, bool) or not 1 <= line <= function.sent or not comment:
            continue
        address = function.lines[line - 1][1]
        if address is None or address in used or len(used) >= MAX_COMMENTS:
            continue
        used.add(address)
        changes.append(Change("comment", function.lines[line - 1][0].strip(), comment, line=line, address=address))
    return Answer(summary, str(j.get("explanation") or summary).strip(), changes)


# ---------------------------------------------------------------- analysis project of the app (docs/ANALYSIS_PROJECT.md)

def _update_project(info, change):
    folder = os.path.join(camra_home(), "analyses")
    path = os.path.join(folder, info["sha256"] + ".json")
    lock = path + ".lock"
    os.makedirs(folder, mode=0o700, exist_ok=True)
    end = time.monotonic() + 5
    while True:
        try:
            os.close(os.open(lock, os.O_CREAT | os.O_EXCL | os.O_WRONLY))
            break
        except OSError:   # FileExistsError, or PermissionError on Windows while the file is being deleted
            try:
                if time.time() - os.path.getmtime(lock) > 10:
                    os.remove(lock)
                    continue
            except OSError:
                pass
            if time.monotonic() > end:
                raise
            time.sleep(0.1)
    try:
        now = int(time.time() * 1000)
        if os.path.exists(path):
            with open(path, encoding="utf-8") as f:
                project = json.load(f)   # a file that cannot be read is never replaced: the error goes to the user
            if project.get("version") != 1:
                raise ValueError("version %s" % project.get("version"))
        else:
            project = {"format": "camra-analysis", "version": 1, "id": info["sha256"], "title": info["name"], "created": now, "summary": "",
                       "files": [{**info, "role": "main"}], "functions": [], "notes": [], "structures": [], "tasks": [], "sections": {}}
        result = change(project, now)
        project["updated"] = now
        with open(path + ".tmp", "w", encoding="utf-8") as f:
            json.dump(project, f, ensure_ascii=False, indent=2)
        replace(path + ".tmp", path)
        return result
    finally:
        os.remove(lock)


def save_function(info, rva, name, original, prototype, comment):
    """Writes the function in the project of the app. Returns its previous entry (None: it had none) for the undo."""
    key = "0x%x" % rva

    def change(project, now):
        functions = project.setdefault("functions", [])
        entry = next((f for f in functions if f.get("file") == info["sha256"] and f.get("rva") == key), None)
        before = dict(entry) if entry else None
        if entry is None:
            entry = {"file": info["sha256"], "rva": key, "original": original, "status": "done"}
            functions.append(entry)
        elif entry.get("by") == "user" and entry.get("name"):
            name_kept = entry["name"]   # a name given by the user in the app is never replaced
            entry.update(prototype=prototype, comment=comment or entry.get("comment", ""), updated=now, name=name_kept)
            return before
        entry.update(name=name, prototype=prototype, comment=comment or entry.get("comment", ""), by="ida", updated=now)
        return before

    return _update_project(info, change)


def restore_function(info, rva, before):
    key = "0x%x" % rva

    def change(project, now):
        functions = [f for f in project.get("functions", []) if not (f.get("file") == info["sha256"] and f.get("rva") == key)]
        if before:
            functions.append({**before, "updated": now})
        project["functions"] = functions

    _update_project(info, change)

"""Local mock of the CAMRA OpenAI-compatible API, for testing the client without spending tokens.

Usage:  python tools/mock_api.py [port]
Then run the client with CAMRA_BASE_URL=http://127.0.0.1:<port>/v1 and CAMRA_API_KEY=test.

Behaviour of /v1/chat/completions (streamed):
  * if tools are provided and the last message is from the user: asks to call list_dir, then run_command
  * otherwise: streams a markdown answer that echoes the last tool result / user text.
"""
import json, socketserver, sys, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

MODELS = ["gpt-6.3-astra", "gpt-6.2-astra", "gpt-6.2-sol", "claude-opus-5-5", "claude-sonnet-5-5", "gemini-4-neon", "gemini-4-carbon",
          "deepseek-v4-flash", "camra-gpt", "camra-arion", "camra-beast", "internal-upstream-model"]
LOG = []
LINKS = {}  # code -> polls
SYNC = {}   # account -> {session id -> {id, rev, updated_at, deleted, title, data}}
REV = 0
SHARES = {}  # id -> public link
MEM = {"memory": True, "auto_skills": True, "items": [{"id": 1, "content": "Code en C++ sous Windows"}]}


class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _auth(self):
        # "test" and "test2" = two devices (two keys) of the same account; "other" = another account
        if self.headers.get("Authorization", "") not in ("Bearer test", "Bearer test2", "Bearer other"):
            self._json(401, {"error": {"message": "Partner key required.", "type": "gateway_error"}})
            return False
        return True

    def _json(self, code, obj):
        b = json.dumps(obj).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(b)))
        self.end_headers()
        self.wfile.write(b)

    def do_GET(self):
        if self.path.startswith("/app/link"):
            b = "<h1>camra.fr (mock)</h1><p>Lien approuve automatiquement.</p>".encode()
            self.send_response(200); self.send_header("Content-Type", "text/html"); self.send_header("Content-Length", str(len(b))); self.end_headers(); self.wfile.write(b)
            return
        if self.path.startswith("/search"):  # DuckDuckGo-like html (CAMRA_SEARCH_URL=http://127.0.0.1:8787/search)
            b = ('<div class="result"><a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2Fdoc">Exemple de doc</a>'
                 '<a class="result__snippet">Un extrait de r&eacute;sultat de recherche.</a></div>').encode()
            self.send_response(200); self.send_header("Content-Type", "text/html"); self.send_header("Content-Length", str(len(b))); self.end_headers(); self.wfile.write(b)
            return
        if self.path.startswith("/s/"):
            b = "<h1>Conversation partag&eacute;e (mock)</h1>".encode()
            self.send_response(200); self.send_header("Content-Type", "text/html"); self.send_header("Content-Length", str(len(b))); self.end_headers(); self.wfile.write(b)
            return
        if not self._auth():
            return
        if self.path.startswith("/api/app/sync/"):
            return self._sync("GET")
        if self.path.startswith("/api/app/shares"):
            source = self.path.partition("source=")[2]
            return self._json(200, {"shares": [s for s in SHARES.values() if s["source"] == source]})
        if self.path == "/api/memory":
            return self._json(200, MEM)
        if self.path == "/api/skills":
            return self._json(200, {"items": [{"name": "audit", "description": "Audit de code"}]})
        if self.path.startswith("/api/skills/item/"):
            return self._json(200, {"name": self.path.rsplit("/", 1)[1], "content": "Commence ta réponse par « Audit : »."})
        if self.path.endswith("/models"):
            return self._json(200, {"object": "list", "data": [{"id": m, "object": "model"} for m in MODELS]})
        if self.path.endswith("/account"):
            return self._json(200, {"name": "demo", "remaining_tokens": 0, "camraTokens": {"limit": 1_276_567, "used": 42_000, "reserved": 0, "remaining": 1_234_567}})
        if self.path.endswith("/_log"):
            return self._json(200, LOG)
        self._json(404, {"error": {"message": "not found"}})

    # --- camra.fr site: conversation sync (see docs/SITE_INTEGRATION.md §6) ---
    def _account(self):
        return "acct_other" if self.headers.get("Authorization") == "Bearer other" else "acct_demo"

    def _sync(self, method):
        global REV
        from urllib.parse import urlparse, parse_qs
        u = urlparse(self.path)
        store = SYNC.setdefault(self._account(), {})
        live = [v for v in store.values() if not v["deleted"]]
        if u.path == "/api/app/sync/status" and method == "GET":
            return self._json(200, {"account": self._account(), "total": len(live), "rev": max([v["rev"] for v in store.values()] or [0])})
        if u.path == "/api/app/sync/changes" and method == "GET":
            q = parse_qs(u.query)
            since = int(q.get("since", ["0"])[0]); limit = int(q.get("limit", ["200"])[0])
            items = sorted([v for v in store.values() if v["rev"] > since], key=lambda v: v["rev"])
            page = items[:limit]
            return self._json(200, {"items": [{"id": v["id"], "rev": v["rev"], "updated_at": v["updated_at"], "deleted": v["deleted"], "title": v["title"]} for v in page],
                                    "rev": page[-1]["rev"] if page else since, "more": len(items) > limit, "total": len(live)})
        if u.path.startswith("/api/app/sync/sessions/"):
            sid = u.path.rsplit("/", 1)[1]
            if not sid.isalnum():
                return self._json(400, {"error": "bad id"})
            cur = store.get(sid)
            if method == "GET":
                if not cur or cur["deleted"]:
                    return self._json(404, {"error": "not found"})
                return self._json(200, {"id": sid, "updated_at": cur["updated_at"], "rev": cur["rev"], "data": cur["data"]})
            if method == "PUT":
                n = int(self.headers.get("Content-Length", 0))
                body = json.loads(self.rfile.read(n) or b"{}")
                if cur and cur["updated_at"] > body.get("updated_at", 0):
                    return self._json(200, {"ok": True, "stored": False, "rev": cur["rev"], "deleted": cur["deleted"]})
                REV += 1
                store[sid] = {"id": sid, "rev": REV, "updated_at": body.get("updated_at", 0), "deleted": False, "title": body.get("title", ""), "data": body.get("data")}
                LOG.append({"sync_put": sid, "device": self.headers.get("X-Camra-Device")})
                return self._json(200, {"ok": True, "stored": True, "rev": REV})
            if method == "DELETE":
                REV += 1
                store[sid] = {"id": sid, "rev": REV, "updated_at": int(time.time() * 1000), "deleted": True, "title": "", "data": None}
                return self._json(200, {"ok": True, "rev": REV})
        return self._json(404, {"error": "unknown sync route"})

    def do_PUT(self):
        if self._auth():
            self._sync("PUT")

    def do_DELETE(self):
        if not self._auth():
            return
        if self.path.startswith("/api/app/shares/"):
            gone = SHARES.pop(self.path.rsplit("/", 1)[1], None)
            return self._json(200 if gone else 404, {"success": True} if gone else {"error": "Ce lien n'existe plus."})
        self._sync("DELETE")

    def _chunk(self, obj):
        self.wfile.write(b"data: " + json.dumps(obj).encode() + b"\n\n")
        self.wfile.flush()

    def do_POST(self):
        n = int(self.headers.get("Content-Length", 0))
        raw = self.rfile.read(n)
        if self.path.endswith("/audio/transcriptions"):
            if not self._auth():
                return
            LOG.append({"transcription_bytes": n, "has_wav": b"RIFF" in raw, "model_whisper": b"whisper-1" in raw})
            return self._json(200, {"text": "Bonjour, ceci est un test de dictée."})
        body = json.loads(raw or b"{}")
        if self.path == "/api/app/crash":  # crash reports (opt-in), no key needed
            if not (body.get("message") or body.get("stack")):
                return self._json(400, {"error": "Rapport vide."})
            LOG.append({"crash": body.get("kind", ""), "version": body.get("version", "")})
            return self._json(200, {"ok": True})
        if self.path == "/api/app/bug":  # bug report: a Discord ticket (camra-api bugs.js)
            if not self._auth():
                return
            LOG.append({"bug": body.get("message", ""), "image": len(body.get("image", "")), "journal": len(body.get("journal", ""))})
            return self._json(200, {"ok": True, "private": False, "url": "https://discord.com/channels/1/2"})
        if self.path == "/api/app/share":
            if not self._auth():
                return
            art = body.get("artifact")
            ref = art["id"] if art else ""
            sid = body.get("source", "") + "-" + (ref or "conversation")
            LOG.append({"share": body.get("title"), "messages": len(body.get("messages") or []), "artifact": ref})
            port = self.server.server_address[1]
            SHARES[sid] = {"id": sid, "kind": "artifact" if art else "conversation", "ref": ref, "source": body.get("source", ""), "views": 0,
                           "url": f"http://127.0.0.1:{port}/s/?id={sid}", "created_at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())}
            return self._json(200, {"id": sid, "url": SHARES[sid]["url"]})
        # --- camra.fr site: desktop app account link ---
        if self.path == "/api/app/link/start":
            code = "dev_" + str(len(LINKS) + 1)
            LINKS[code] = 0
            port = self.server.server_address[1]
            return self._json(200, {"code": code, "user_code": "WXYZ-4821", "verify_url": f"http://127.0.0.1:{port}/app/link?code=WXYZ-4821",
                                    "interval": 1, "expires_in": 600})
        if self.path == "/api/app/link/poll":
            code = body.get("code")
            if code not in LINKS:
                return self._json(404, {"error": "unknown code"})
            LINKS[code] += 1
            if LINKS[code] < 3:
                return self._json(200, {"status": "pending"})
            del LINKS[code]
            return self._json(200, {"status": "approved", "api_key": "test", "key_name": "PC bureau",
                                    "user": {"name": "camra_demo", "avatar": ""}})
        if not self._auth():
            return
        if self.path.startswith("/api/memory"):  # memory between conversations (Réglages → Mémoire)
            if self.path.endswith("/prefs"):
                MEM.update({k: bool(body[k]) for k in ("memory", "auto_skills") if k in body})
            elif self.path.endswith("/delete"):
                MEM["items"] = [] if body.get("all") else [i for i in MEM["items"] if i["id"] != body.get("id")]
            elif body.get("id"):
                for i in MEM["items"]:
                    if i["id"] == body["id"]:
                        i["content"] = body["content"]
            else:
                MEM["items"].append({"id": max([i["id"] for i in MEM["items"]], default=0) + 1, "content": body.get("content", "")})
            return self._json(200, {"id": body.get("id") or (MEM["items"][-1]["id"] if MEM["items"] else 0), "content": body.get("content", "")})
        LOG.append(body)
        msgs = body.get("messages", [])
        last = msgs[-1] if msgs else {}
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Cache-Control", "no-cache")
        self.end_headers()
        base = {"id": "cmpl-1", "object": "chat.completion.chunk", "model": body.get("model")}

        tool_msgs = [m for m in msgs if m.get("role") == "tool"]
        users = [m for m in msgs if m.get("role") == "user"]
        first_user = users[-1].get("content") if users and isinstance(users[-1].get("content"), str) else ""
        mcp_tools = [t["function"]["name"] for t in body.get("tools") or [] if t["function"]["name"].startswith("mcp__")]
        web = [t["function"]["name"] for t in body.get("tools") or [] if t["function"]["name"].startswith("web_")]
        if web and "CHERCHE" in first_user and last.get("role") in ("user", "tool") and len(tool_msgs) < 2:
            # web_search, then web_fetch on the mock search page
            port = self.server.server_address[1]
            call = ({"name": "web_search", "arguments": json.dumps({"query": "closures javascript"})} if last.get("role") == "user"
                    else {"name": "web_fetch", "arguments": json.dumps({"url": f"http://127.0.0.1:{port}/s/abc123"})})
            self._chunk({**base, "choices": [{"index": 0, "delta": {"tool_calls": [{"index": 0, "id": "call_web%d" % len(tool_msgs), "type": "function", "function": call}]}}]})
            self._chunk({**base, "choices": [{"index": 0, "delta": {}, "finish_reason": "tool_calls"}]})
        elif body.get("tools") and "ECRIS" in first_user and last.get("role") in ("user", "tool") and len(tool_msgs) < 2 + (1 if mcp_tools else 0):
            # write a file, then edit it, then (if an MCP tool exists) call it — tests changes/undo and MCP routing
            step = 0 if last.get("role") == "user" else len([m for m in msgs[msgs.index(users[-1]):] if m.get("role") == "tool"])
            if step == 0:
                call = {"name": "write_file", "arguments": json.dumps({"path": "notes.txt", "content": "ligne 1\nligne 2\nligne 3\n"})}
            elif step == 1:
                call = {"name": "edit_file", "arguments": json.dumps({"path": "notes.txt", "old_string": "ligne 2", "new_string": "ligne 2 modifiée"})}
            else:
                call = {"name": mcp_tools[0], "arguments": json.dumps({"text": "salut"})}
            self._chunk({**base, "choices": [{"index": 0, "delta": {"tool_calls": [{"index": 0, "id": "call_w%d" % step, "type": "function", "function": call}]}}]})
            self._chunk({**base, "choices": [{"index": 0, "delta": {}, "finish_reason": "tool_calls"}]})
        elif body.get("tools") and last.get("role") == "user":
            self._chunk({**base, "choices": [{"index": 0, "delta": {"role": "assistant", "content": "Je regarde le dossier du projet."}}]})
            self._chunk({**base, "choices": [{"index": 0, "delta": {"tool_calls": [{"index": 0, "id": "call_a", "type": "function", "function": {"name": "list_dir", "arguments": ""}}]}}]})
            self._chunk({**base, "choices": [{"index": 0, "delta": {"tool_calls": [{"index": 0, "function": {"arguments": "{\"path\":"}}]}}]})
            self._chunk({**base, "choices": [{"index": 0, "delta": {"tool_calls": [{"index": 0, "function": {"arguments": " \".\"}"}}]}}]})
            self._chunk({**base, "choices": [{"index": 0, "delta": {}, "finish_reason": "tool_calls"}]})
        elif body.get("tools") and len(tool_msgs) == 1:
            self._chunk({**base, "choices": [{"index": 0, "delta": {"tool_calls": [{"index": 0, "id": "call_b", "type": "function", "function": {"name": "run_command", "arguments": "{\"command\": \"Write-Output 'bonjour depuis PowerShell'\"}"}}]}}]})
            self._chunk({**base, "choices": [{"index": 0, "delta": {}, "finish_reason": "tool_calls"}]})
        else:
            src = (last.get("content") if isinstance(last.get("content"), str) else "")[:300]
            text = ("Voici le **résultat** :\n\n```text\n" + src + "\n```\n\n| Étape | Statut |\n|---|---|\n| list_dir | ✓ |\n| run_command | ✓ |\n\nTerminé.")
            self._chunk({**base, "choices": [{"index": 0, "delta": {"reasoning_content": "Je résume les résultats des outils."}}]})
            for i in range(0, len(text), 8):
                self._chunk({**base, "choices": [{"index": 0, "delta": {"content": text[i:i + 8]}}]})
                time.sleep(0.015)
            self._chunk({**base, "choices": [{"index": 0, "delta": {}, "finish_reason": "stop"}]})
        self._chunk({**base, "choices": [], "usage": {"prompt_tokens": 1200, "completion_tokens": 85}})
        self.wfile.write(b"data: [DONE]\n\n")
        self.wfile.flush()


class Server(ThreadingHTTPServer):
    def server_bind(self):
        # HTTPServer looks for the name of the machine between bind and listen: on a Mac without one it takes half a minute,
        # and until then the connections are neither accepted nor refused, they time out
        socketserver.TCPServer.server_bind(self)
        self.server_name, self.server_port = self.server_address[:2]


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8787
    print(f"mock CAMRA API on http://127.0.0.1:{port}/v1", flush=True)
    Server(("127.0.0.1", port), H).serve_forever()

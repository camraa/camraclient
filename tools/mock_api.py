"""Local mock of the CAMRA OpenAI-compatible API, for testing the client without spending tokens.

Usage:  python tools/mock_api.py [port]
Then run the client with CAMRA_BASE_URL=http://127.0.0.1:<port>/v1 and CAMRA_API_KEY=test.

Behaviour of /v1/chat/completions (streamed):
  * if tools are provided and the last message is from the user: asks to call list_dir, then run_command
  * otherwise: streams a markdown answer that echoes the last tool result / user text.
"""
import json, sys, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

MODELS = ["gpt-6.2-astra", "gpt-6.2-sol", "claude-opus-5-5", "claude-sonnet-5-5", "gemini-4-carbon",
          "deepseek-v4-flash", "camra-gpt", "camra-arion", "internal-upstream-model"]
LOG = []
LINKS = {}  # code -> polls


class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _auth(self):
        if self.headers.get("Authorization", "") != "Bearer test":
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
        if self.path.endswith("/models"):
            return self._json(200, {"object": "list", "data": [{"id": m, "object": "model"} for m in MODELS]})
        if self.path.endswith("/account"):
            return self._json(200, {"object": "account", "balance": 1_234_567, "used": 42_000, "status": "active"})
        if self.path.endswith("/_log"):
            return self._json(200, LOG)
        self._json(404, {"error": {"message": "not found"}})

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
        if self.path == "/api/app/share":
            if not self._auth():
                return
            LOG.append({"share": body.get("title"), "chars": len(body.get("markdown") or "")})
            port = self.server.server_address[1]
            return self._json(200, {"url": f"http://127.0.0.1:{port}/s/abc123"})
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


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 8787
    print(f"mock CAMRA API on http://127.0.0.1:{port}/v1", flush=True)
    ThreadingHTTPServer(("127.0.0.1", port), H).serve_forever()

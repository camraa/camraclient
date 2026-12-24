"""camra.fr and its API, for the tests of the IDA and Ghidra plugins. `python mock_api.py 8123` keeps it open."""
import json
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ANSWER = {
    "summary": "Checks the CMC1 header of a packet, then its CRC.",
    "explanation": "The function first refuses a buffer shorter than 4 bytes or without the \"CMC1\" signature.\n\n"
                   "It then reads the size of the content at offset 4 and gives the content to the CRC check. It returns the result of this check, 0 in case of error.\n\n"
                   "<b>The meaning of the second field is a guess</b>: it is only used as a size here.",
    "name": "check_packet",
}


class Mock:
    def __init__(self, port=0):
        self.requests, self.balance, self.answer, self.status = [], 5_000_000, ANSWER, 200
        self.polls, self.delay, self.raw = 0, 0, None
        mock = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *a):
                pass

            def send(self, status, body, kind="application/json"):
                data = body if isinstance(body, bytes) else json.dumps(body).encode()
                self.send_response(status)
                self.send_header("Content-Type", kind)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def do_GET(self):
                if self.headers.get("Authorization") != "Bearer sk-test":
                    return self.send(401, {"error": {"message": "bad key"}})
                self.send(200, {"remaining_tokens": 1, "customTokens": {"remaining": mock.balance}})

            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                mock.requests.append((self.path, body, dict(self.headers)))
                if self.path.endswith("/link/start"):
                    return self.send(200, {"code": "c" * 40, "user_code": "ABCD-EFGH", "verify_url": "http://127.0.0.1:1/link", "interval": 1, "expires_in": 60})
                if self.path.endswith("/link/poll"):
                    mock.polls += 1
                    return self.send(200, {"status": "approved", "api_key": "sk-test", "user": {"name": "camra"}} if mock.polls > 1 else {"status": "pending"})
                if self.headers.get("Authorization") != "Bearer sk-test":
                    return self.send(401, {"error": {"message": "bad key"}})
                if mock.status != 200:
                    return self.send(mock.status, {"error": {"message": "Not enough tokens"}})
                time.sleep(mock.delay)
                mock.balance -= 146_724
                text = mock.raw if mock.raw is not None else json.dumps(mock.answer)
                chunks = [text[i:i + 40] for i in range(0, len(text), 40)]
                lines = ["data: " + json.dumps({"choices": [{"delta": {"content": c}}]}) for c in chunks]
                self.send(200, ("\n\n".join([": ping"] + lines + ["data: [DONE]"]) + "\n\n").encode(), "text/event-stream")

        self.server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
        self.url = "http://127.0.0.1:%d" % self.server.server_port
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def close(self):
        self.server.shutdown()
        self.server.server_close()


if __name__ == "__main__":
    mock = Mock(int(sys.argv[1]))
    if len(sys.argv) > 2:
        with open(sys.argv[2], encoding="utf-8") as f:
            mock.answer = json.load(f)
    print(mock.url, flush=True)
    while True:
        time.sleep(3600)

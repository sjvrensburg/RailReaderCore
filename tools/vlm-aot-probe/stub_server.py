# Minimal stand-in for the Anthropic Messages API, for vlm-aot-probe (#232): checks the headers,
# logs the request shape to stderr, and answers with a thinking block plus a text block.
# Usage: python3 stub_server.py [port]
import json, sys
from http.server import BaseHTTPRequestHandler, HTTPServer
class H(BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['content-length'])))
        ok = self.path.startswith('/v1/messages') and self.headers.get('x-api-key') == 'probe-key' \
             and self.headers.get('anthropic-version') == '2023-06-01'
        types = [b['type'] for b in body['messages'][0]['content']]
        sys.stderr.write(f"{self.path} model={body['model']} max_tokens={body['max_tokens']} content={types} output_config={'output_config' in body}\n")
        text = '{"latex":"a+b"}' if 'output_config' in body else 'x^2'
        reply = {"id":"m","type":"message","role":"assistant","model":body['model'],
                 "content":[{"type":"thinking","thinking":"t","signature":"s"},{"type":"text","text":text}],
                 "stop_reason":"end_turn","usage":{"input_tokens":1,"output_tokens":1}} if ok else \
                {"type":"error","error":{"type":"authentication_error","message":"bad headers"}}
        data = json.dumps(reply).encode()
        self.send_response(200 if ok else 401); self.send_header('content-type','application/json')
        self.send_header('content-length', str(len(data))); self.end_headers(); self.wfile.write(data)
    def log_message(self, *a): pass
port = int(sys.argv[1]) if len(sys.argv) > 1 else 8765
HTTPServer(("127.0.0.1", port), H).serve_forever()

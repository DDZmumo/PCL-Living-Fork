#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Local protocol fixture for the opt-in chat bridge. Listens only on loopback."""
import json
import sys
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer


class Mock(BaseHTTPRequestHandler):
    def log_message(self,*_):
        pass

    def do_GET(self):
        if self.path != "/v1/models":
            self.send_error(404)
            return
        json_data=json.dumps({"data":[{"id":"fixture","object":"model","owned_by":"local"}]}).encode()
        self.send_response(200)
        self.send_header('Content-Type','application/json')
        self.send_header('Content-Length',str(len(json_data)))
        self.end_headers()
        self.wfile.write(json_data)

    def do_POST(self):
        if self.path != '/v1/chat/completions':
            self.send_error(404)
            return
        body=json.loads(self.rfile.read(int(self.headers.get('content-length','0'))))
        if not body.get('stream') or body['model']!='fixture':self.send_error(400);return
        self.send_response(200)
        self.send_header('Content-Type','text/event-stream')
        self.end_headers()

        def reply(delta,finish=None):
            data={"id":"chatcmpl-local","object":"chat.completion.chunk","created":1719099985,"model":"fixture",
                  "choices":[{"index":0,"delta":delta,"finish_reason":finish}]}
            self.wfile.write(('data: '+json.dumps(data)+'\n\n').encode())
            self.wfile.flush()

        if body.get("tools") and body["messages"][-1]["role"]=="user":
            def tool(i,name,value):
                return {"index":i,"id":"call_test_"+str(i),"type":"function",
                        "function":{"name":"propose_setting","arguments":json.dumps({"name":name,"value":value})}}
            reply({"role":"assistant","tool_calls":[tool(0,"LaunchShowLog","true"),
                    tool(1,"LaunchAdvanceRun","untrusted"),tool(2,"UiPanelOpacity","9001")]})
            reply({},"tool_calls")
        else:
            reply({"role":"assistant","content":"本地"})
            reply({"content":"响应"},"stop")
        self.wfile.write(b'data: [DONE]\n\n')
        self.wfile.flush()


if __name__=="__main__":
    server=ThreadingHTTPServer(('127.0.0.1',0),Mock)
    print(server.server_port,flush=True)
    server.serve_forever()

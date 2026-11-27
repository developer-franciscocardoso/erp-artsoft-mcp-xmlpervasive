"""Check an installed MCP over stdio without making an ERP request."""
import json
from pathlib import Path
import queue
import subprocess
import sys
import threading


def smoke(config_path):
    config = json.loads(Path(config_path).read_text(encoding="utf-8"))
    server = config["mcpServers"]["service-query-engine"]
    import os
    process = subprocess.Popen([server["command"], *server["args"]],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
        text=True, encoding="utf-8", env={**os.environ, **server["env"]})
    replies = queue.Queue()
    def consume():
        for line in process.stdout:
            replies.put(line)
        replies.put(None)
    reader = threading.Thread(target=consume, daemon=True)
    reader.start()
    def send(message):
        process.stdin.write(json.dumps(message) + "\n")
        process.stdin.flush()
    def receive(request_id):
        for _ in range(100):
            line = replies.get(timeout=30)
            if line is None:
                raise RuntimeError("MCP process closed unexpectedly")
            reply = json.loads(line)
            if reply.get("id") == request_id:
                if "error" in reply:
                    raise RuntimeError("MCP returned a protocol error")
                return reply["result"]
        raise RuntimeError("Too many protocol notifications")
    try:
        send({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {
            "protocolVersion": "2024-11-05", "capabilities": {},
            "clientInfo": {"name": "sqe-install-smoke", "version": "1.0"}}})
        receive(1)
        send({"jsonrpc": "2.0", "method": "notifications/initialized"})
        send({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
        tools = receive(2)["tools"]
        names = {tool["name"] for tool in tools}
        required = {"search_documentation", "resolve_project_context", "read_page"}
        if not required.issubset(names):
            raise RuntimeError("Required MCP tools are missing")
        send({"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {
            "name": "search_documentation", "arguments": {"query": "installation smoke"}}})
        if receive(3).get("isError"):
            raise RuntimeError("Offline search failed")
        print("Installed MCP passed: initialize,", len(tools), "tools, offline search.")
    finally:
        process.stdin.close()
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            process.terminate()
            process.wait(timeout=5)
        reader.join(timeout=5)
        process.stdout.close()


if __name__ == "__main__":
    smoke(sys.argv[1])

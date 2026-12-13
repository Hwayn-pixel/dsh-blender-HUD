"""Mock Blender bridge for testing the DSH plugin without Blender.

Speaks the same newline-delimited JSON protocol as blender_mode_bridge.py and
returns canned results.
"""

import json
import socket
import threading
import time

HOST = "127.0.0.1"
PORT = 9876


def handle(request):
    method = request.get("method")
    if method == "ping":
        return {"ok": True, "result": {"pong": True, "blender": "5.2.2-mock"}}
    if method == "exec":
        code = (request.get("params") or {}).get("code", "")
        time.sleep(0.05)
        return {
            "ok": True,
            "result": {
                "result": f"mock executed {len(code)} chars",
                "resultType": "str",
                "stdout": "mock stdout",
                "stderr": "",
                "durationMs": 50,
            },
        }
    if method == "scene":
        return {
            "ok": True,
            "result": {
                "scene": "Scene",
                "blenderVersion": "5.2.2-mock",
                "frame": 1,
                "engine": "BLENDER_EEVEE_NEXT",
                "mode": "OBJECT",
                "activeObject": "Cube",
                "totalObjects": 2,
                "objects": [
                    {
                        "name": "Cube",
                        "type": "MESH",
                        "parent": "",
                        "location": [0.0, 0.0, 0.0],
                        "rotation": [0.0, 0.0, 0.0],
                        "scale": [1.0, 1.0, 1.0],
                        "selected": True,
                        "hidden": False,
                    },
                    {
                        "name": "Light",
                        "type": "LIGHT",
                        "parent": "",
                        "location": [4.076, 1.005, 5.904],
                        "rotation": [0.0, 0.0, 0.0],
                        "scale": [1.0, 1.0, 1.0],
                        "selected": False,
                        "hidden": False,
                    },
                ],
            },
        }
    return {"ok": False, "error": f"unknown method: {method}"}


def serve_client(conn):
    buffer = b""
    with conn:
        while True:
            chunk = conn.recv(65536)
            if not chunk:
                return
            buffer += chunk
            while b"\n" in buffer:
                line, buffer = buffer.split(b"\n", 1)
                if not line.strip():
                    continue
                request = json.loads(line.decode("utf-8"))
                response = handle(request)
                response["id"] = request.get("id")
                conn.sendall((json.dumps(response) + "\n").encode("utf-8"))


def main():
    server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    server.bind((HOST, PORT))
    server.listen(4)
    print(f"mock blender bridge listening on {HOST}:{PORT}", flush=True)
    while True:
        conn, _addr = server.accept()
        threading.Thread(target=serve_client, args=(conn,), daemon=True).start()


if __name__ == "__main__":
    main()

"""End-to-end socket protocol test for the Blender add-on.

Run with: blender --background --factory-startup --python test_socket.py

Background mode has no timer loop, so the test pumps BridgeServer._tick()
manually while a real client speaks the wire protocol over TCP.
"""

import importlib.util
import json
import os
import socket
import sys
import tempfile
import time

import bpy

ADDON = r"C:\Users\admin\Desktop\blender-mode\blender-addon\blender_mode_bridge.py"

spec = importlib.util.spec_from_file_location("blender_mode_bridge", ADDON)
module = importlib.util.module_from_spec(spec)
sys.modules["blender_mode_bridge"] = module
spec.loader.exec_module(module)

server = module.BridgeServer()
server.start()

scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.device = "CPU"
scene.cycles.samples = 1
scene.cycles.use_denoising = False

shot_path = os.path.join(tempfile.gettempdir(), "blender-mode-socket-shot.png")
if os.path.exists(shot_path):
    os.remove(shot_path)

client = socket.create_connection((module.HOST, module.PORT), timeout=5)
client.settimeout(0.2)
buffer = b""


def send(request):
    client.sendall((json.dumps(request) + "\n").encode("utf-8"))


def pump_until(count, deadline_seconds=10):
    global buffer
    responses = []
    deadline = time.time() + deadline_seconds
    while len(responses) < count and time.time() < deadline:
        server._tick()
        try:
            chunk = client.recv(65536)
            if chunk:
                buffer += chunk
        except socket.timeout:
            pass
        while b"\n" in buffer:
            line, buffer = buffer.split(b"\n", 1)
            if line.strip():
                responses.append(json.loads(line.decode("utf-8")))
        time.sleep(0.01)
    return responses


send({"id": "ping-1", "method": "ping", "params": {}})
send({"id": "exec-1", "method": "exec", "params": {"code": "result = {'sum': 1 + 1, 'name': bpy.context.scene.name}"}})
send({"id": "scene-1", "method": "scene", "params": {"limit": 5}})
send({"id": "shot-1", "method": "screenshot", "params": {"width": 320, "height": 240, "path": shot_path}})

responses = pump_until(4, 120)
for response in responses:
    print("RESPONSE:", json.dumps(response, ensure_ascii=False), flush=True)

client.close()
server.stop()
print("SHOT EXISTS:", os.path.exists(shot_path), os.path.getsize(shot_path) if os.path.exists(shot_path) else 0, flush=True)
print("DONE:", len(responses) == 4, flush=True)

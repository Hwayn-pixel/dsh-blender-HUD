"""Headless test for the add-on screenshot method."""

import importlib.util
import json
import os
import sys
import tempfile

ADDON = r"C:\Users\admin\Desktop\blender-mode\blender-addon\blender_mode_bridge.py"

spec = importlib.util.spec_from_file_location("blender_mode_bridge", ADDON)
module = importlib.util.module_from_spec(spec)
sys.modules["blender_mode_bridge"] = module
spec.loader.exec_module(module)

import bpy

scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.device = "CPU"
scene.cycles.samples = 1
scene.cycles.use_denoising = False

path = os.path.join(tempfile.gettempdir(), "blender-mode-test.png")
if os.path.exists(path):
    os.remove(path)

server = module.BridgeServer()
result = server._screenshot({"width": 320, "height": 240, "path": path})
print("SCREENSHOT:", json.dumps(result, ensure_ascii=False), flush=True)
print("EXISTS:", os.path.exists(path), os.path.getsize(path) if os.path.exists(path) else 0, flush=True)

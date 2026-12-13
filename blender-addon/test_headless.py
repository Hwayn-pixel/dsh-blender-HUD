"""Headless smoke test for the Blender add-on, run with blender --background --python."""

import importlib.util
import json
import sys

ADDON = r"C:\Users\admin\Desktop\blender-mode\blender-addon\blender_mode_bridge.py"

spec = importlib.util.spec_from_file_location("blender_mode_bridge", ADDON)
module = importlib.util.module_from_spec(spec)
sys.modules["blender_mode_bridge"] = module
spec.loader.exec_module(module)

server = module.BridgeServer()

exec_result = server._exec({
    "code": "result = {'objects': len(bpy.data.objects), 'version': bpy.app.version_string}",
})
print("EXEC:", json.dumps(exec_result, ensure_ascii=False), flush=True)

scene_result = server._scene({"limit": 10})
print("SCENE:", json.dumps(scene_result, ensure_ascii=False), flush=True)

error_result = server._exec({"code": "raise ValueError('boom')"})
print("ERROR_EXEC:", json.dumps(error_result, ensure_ascii=False), flush=True)

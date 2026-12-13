# SPDX-License-Identifier: MIT
"""Blender Mode Bridge.

A loopback TCP bridge that lets a local DeepSeek Harness plugin execute Python
inside the running Blender application and read a compact scene summary.

Protocol: one JSON object per line.

  request  {"id": "...", "method": "exec" | "scene" | "ping", "params": {...}}
  response {"id": "...", "ok": true,  "result": {...}}
           {"id": "...", "ok": false, "error": "traceback"}

bpy work must run on Blender's main thread, so socket threads only parse and
enqueue requests; a bpy.app.timers callback executes them in order.
"""

bl_info = {
    "name": "Blender Mode Bridge",
    "author": "DeepSeek Harness",
    "version": (0, 1, 0),
    "blender": (4, 0, 0),
    "location": "3D Viewport > Sidebar > Blender Mode",
    "description": "Local bridge that lets DeepSeek Harness control Blender",
    "category": "System",
}

import bpy
import contextlib
import io
import json
import math
import os
import queue
import socket
import tempfile
import threading
import time
import traceback

HOST = "127.0.0.1"
PORT = 9876
TICK_SECONDS = 0.03


class BridgeServer:
    """Owns the listening socket and the main-thread request queue."""

    def __init__(self):
        self._socket = None
        self._accept_thread = None
        self._clients = []
        self._queue = queue.Queue()
        self._lock = threading.Lock()
        self._running = False
        self._timer_registered = False
        self.status = "未启动"
        self.last_error = ""

    # -- lifecycle ---------------------------------------------------------

    def start(self):
        if self._running:
            return
        try:
            server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            server.bind((HOST, PORT))
            server.listen(4)
            server.settimeout(0.5)
        except OSError as exc:
            self.status = "启动失败"
            self.last_error = str(exc)
            print(f"[Blender Mode] cannot bind {HOST}:{PORT}: {exc}")
            return

        self._socket = server
        self._running = True
        self.status = f"监听中 · {HOST}:{PORT}"
        self.last_error = ""
        self._accept_thread = threading.Thread(target=self._accept_loop, daemon=True)
        self._accept_thread.start()
        if not self._timer_registered:
            try:
                bpy.app.timers.register(self._tick, first_interval=TICK_SECONDS, persistent=True)
                self._timer_registered = True
            except Exception as exc:
                # Background mode has no event loop; the socket still works when a
                # caller pumps _tick() manually (used by the headless protocol test).
                self.last_error = f"timer unavailable: {exc}"
        print(f"[Blender Mode] bridge listening on {HOST}:{PORT}")

    def stop(self):
        self._running = False
        self.status = "已停止"
        if self._timer_registered:
            try:
                bpy.app.timers.unregister(self._tick)
            except Exception:
                pass
            self._timer_registered = False
        with self._lock:
            clients = list(self._clients)
            self._clients.clear()
        for client in clients:
            try:
                client.close()
            except Exception:
                pass
        if self._socket is not None:
            try:
                self._socket.close()
            except Exception:
                pass
            self._socket = None
        print("[Blender Mode] bridge stopped")

    # -- socket threads ----------------------------------------------------

    def _accept_loop(self):
        while self._running and self._socket is not None:
            try:
                client, _addr = self._socket.accept()
            except socket.timeout:
                continue
            except OSError:
                break
            client.settimeout(None)
            with self._lock:
                self._clients.append(client)
            threading.Thread(target=self._client_loop, args=(client,), daemon=True).start()

    def _client_loop(self, client):
        buffer = b""
        try:
            while self._running:
                chunk = client.recv(65536)
                if not chunk:
                    break
                buffer += chunk
                while b"\n" in buffer:
                    line, buffer = buffer.split(b"\n", 1)
                    if not line.strip():
                        continue
                    try:
                        request = json.loads(line.decode("utf-8"))
                    except Exception as exc:
                        self._send(client, {"id": None, "ok": False, "error": f"bad json: {exc}"})
                        continue
                    self._queue.put((client, request))
        except OSError:
            pass
        finally:
            try:
                client.close()
            except Exception:
                pass
            with self._lock:
                if client in self._clients:
                    self._clients.remove(client)

    # -- main thread -------------------------------------------------------

    def _tick(self):
        while True:
            try:
                client, request = self._queue.get_nowait()
            except queue.Empty:
                break
            self._handle(client, request)
        return TICK_SECONDS if self._running else None

    def _handle(self, client, request):
        request_id = request.get("id")
        method = request.get("method")
        params = request.get("params") or {}
        try:
            if method == "ping":
                result = {"pong": True, "blender": bpy.app.version_string}
            elif method == "exec":
                result = self._exec(params)
            elif method == "scene":
                result = self._scene(params)
            elif method == "screenshot":
                result = self._screenshot(params)
            else:
                raise ValueError(f"unknown method: {method}")
            self._send(client, {"id": request_id, "ok": True, "result": result})
        except Exception:
            self._send(client, {"id": request_id, "ok": False, "error": traceback.format_exc()})

    def _send(self, client, payload):
        try:
            client.sendall((json.dumps(payload, ensure_ascii=False) + "\n").encode("utf-8"))
        except OSError:
            pass

    # -- operations --------------------------------------------------------

    def _exec(self, params):
        code = params.get("code") or ""
        if not isinstance(code, str) or not code.strip():
            raise ValueError("code must be a non-empty string")

        scope = {"__name__": "__main__"}
        scope["bpy"] = bpy
        scope["math"] = math
        try:
            import mathutils  # noqa: PLC0415 - only available inside Blender
            scope["mathutils"] = mathutils
        except Exception:
            pass

        stdout = io.StringIO()
        stderr = io.StringIO()
        started = time.time()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            exec(compile(code, "<blender-mode>", "exec"), scope)
        duration_ms = int((time.time() - started) * 1000)

        value = scope.get("result")
        type_name = type(value).__name__
        if value is None:
            text = ""
        elif isinstance(value, str):
            text = value
        else:
            try:
                text = json.dumps(value, ensure_ascii=False, default=repr)
            except Exception:
                text = repr(value)

        return {
            "result": text,
            "resultType": type_name,
            "stdout": stdout.getvalue(),
            "stderr": stderr.getvalue(),
            "durationMs": duration_ms,
        }

    def _scene(self, params):
        limit = params.get("limit")
        if not isinstance(limit, int) or limit < 1:
            limit = 40
        limit = min(limit, 200)

        scene = bpy.context.scene
        if scene is None:
            raise RuntimeError("no active scene")

        view_layer = bpy.context.view_layer
        objects = []
        all_objects = list(scene.objects)
        for obj in all_objects[:limit]:
            try:
                selected = bool(obj.select_get())
            except Exception:
                selected = False
            objects.append({
                "name": obj.name,
                "type": obj.type,
                "parent": obj.parent.name if obj.parent is not None else "",
                "location": [round(float(value), 4) for value in obj.location],
                "rotation": [round(float(value), 4) for value in obj.rotation_euler],
                "scale": [round(float(value), 4) for value in obj.scale],
                "selected": selected,
                "hidden": bool(obj.hide_viewport),
            })

        active = view_layer.objects.active if view_layer is not None else None
        return {
            "scene": scene.name,
            "blenderVersion": bpy.app.version_string,
            "frame": int(scene.frame_current),
            "engine": str(scene.render.engine),
            "mode": str(bpy.context.mode),
            "activeObject": active.name if active is not None else "",
            "totalObjects": len(all_objects),
            "objects": objects,
        }

    def _screenshot(self, params):
        try:
            width = int(params.get("width") or 960)
        except (TypeError, ValueError):
            width = 960
        try:
            height = int(params.get("height") or 540)
        except (TypeError, ValueError):
            height = 540
        width = max(64, min(2048, width))
        height = max(64, min(2048, height))

        scene = bpy.context.scene
        if scene is None:
            raise RuntimeError("no active scene")
        if scene.camera is None:
            raise RuntimeError("scene has no active camera")

        requested = params.get("path")
        if isinstance(requested, str) and requested.strip():
            path = os.path.abspath(os.path.expanduser(requested.strip()))
            directory = os.path.dirname(path)
            if directory:
                os.makedirs(directory, exist_ok=True)
        else:
            path = os.path.join(
                tempfile.gettempdir(),
                "blender-mode-%d.png" % int(time.time() * 1000),
            )

        render = scene.render
        previous = {
            "resolution_x": render.resolution_x,
            "resolution_y": render.resolution_y,
            "resolution_percentage": render.resolution_percentage,
            "filepath": render.filepath,
            "file_format": render.image_settings.file_format,
            "color_mode": render.image_settings.color_mode,
        }
        try:
            render.resolution_x = width
            render.resolution_y = height
            render.resolution_percentage = 100
            render.filepath = path
            render.image_settings.file_format = "PNG"
            render.image_settings.color_mode = "RGBA"
            bpy.ops.render.render(write_still=True)
        finally:
            render.resolution_x = previous["resolution_x"]
            render.resolution_y = previous["resolution_y"]
            render.resolution_percentage = previous["resolution_percentage"]
            render.filepath = previous["filepath"]
            render.image_settings.file_format = previous["file_format"]
            render.image_settings.color_mode = previous["color_mode"]

        if not os.path.exists(path) and os.path.exists(path + ".png"):
            path = path + ".png"
        if not os.path.exists(path):
            raise RuntimeError("render finished without writing a file")

        return {
            "path": path,
            "width": width,
            "height": height,
            "bytes": os.path.getsize(path),
            "engine": str(scene.render.engine),
        }


_server = BridgeServer()


# -- UI ------------------------------------------------------------------


class BLENDERMODE_OT_start(bpy.types.Operator):
    bl_idname = "blendermode.start"
    bl_label = "启动桥接"
    bl_description = "Start the local Blender Mode bridge"

    def execute(self, context):
        _server.start()
        return {"FINISHED"}


class BLENDERMODE_OT_stop(bpy.types.Operator):
    bl_idname = "blendermode.stop"
    bl_label = "停止桥接"
    bl_description = "Stop the local Blender Mode bridge"

    def execute(self, context):
        _server.stop()
        return {"FINISHED"}


class BLENDERMODE_PT_panel(bpy.types.Panel):
    bl_label = "Blender Mode"
    bl_idname = "BLENDERMODE_PT_panel"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Blender Mode"

    def draw(self, context):
        layout = self.layout
        layout.label(text=f"状态：{_server.status}")
        if _server.last_error:
            layout.label(text=f"错误：{_server.last_error}", icon="ERROR")
        if _server._running:
            layout.operator("blendermode.stop", icon="PAUSE")
        else:
            layout.operator("blendermode.start", icon="PLAY")
        layout.separator()
        layout.label(text="DeepSeek Harness 通过 127.0.0.1:9876 连接")


_classes = (
    BLENDERMODE_OT_start,
    BLENDERMODE_OT_stop,
    BLENDERMODE_PT_panel,
)


def register():
    for cls in _classes:
        bpy.utils.register_class(cls)
    _server.start()


def unregister():
    _server.stop()
    for cls in reversed(_classes):
        try:
            bpy.utils.unregister_class(cls)
        except Exception:
            pass


if __name__ == "__main__":
    register()

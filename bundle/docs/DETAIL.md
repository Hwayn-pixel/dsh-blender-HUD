# Blender Mode

Control a running Blender from DeepSeek Harness through a local bridge.

## What it provides

- **`blender_exec`** — run Python inside the open Blender application. `bpy` is already imported.
  Assign a JSON-serializable value to `result` to return data. Returns `stdout`, `stderr`, and the
  result text.
- **`blender_scene`** — read a compact scene summary: objects, transforms, selection, active object,
  frame, render engine, and object mode.

## Requirements

1. Blender 4.x or newer running as a normal desktop application (not `--background`).
2. The **Blender Mode Bridge** add-on enabled in Blender. It listens on `127.0.0.1:9876` and executes
   requests on Blender's main thread.
3. The add-on and this plugin must agree on the port (both default to `9876`).

## Install the add-on

In Blender: **Edit > Preferences > Add-ons > Install from Disk…**, pick `blender_mode_bridge.py`, then
tick **Blender Mode Bridge** in the add-ons list. The bridge starts automatically; its state is shown in
**3D Viewport > Sidebar (N) > Blender Mode**.

## Limitations

- The bridge is loopback-only and has no authentication; do not expose port 9876.
- Scripts run with the full permissions of the Blender process.
- Long-running operations block Blender's UI until they finish.
- Screenshot and viewport streaming are not part of this build yet.

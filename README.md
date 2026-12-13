# dsh-blender-HUD

> 把 DeepSeek Harness 的对话、模型选择和推理条，直接叠进 Blender 的视口里。

一个给 **DeepSeek Harness（DSH）** 用的 Blender 模式插件：左侧是按 Blender 窗口绑定的对话 / 轨迹浮窗，底部是复刻 DSH 风格的输入框。所有 `blender_*` 工具都通过本地 socket 桥在 Blender 主线程里执行，模型可以真正"看着"场景一步步建模。

![模型菜单](docs/images/menu-model.png)
![细节挡位](docs/images/menu-detail.png)

---

## 目录

- [这是什么](#这是什么)
- [功能](#功能)
- [界面](#界面)
- [细节挡位](#细节挡位)
- [建模过程](#建模过程)
- [智能体团队](#智能体团队)
- [环境要求](#环境要求)
- [安装](#安装)
- [使用](#使用)
- [配置](#配置)
- [HTTP 路由](#http-路由)
- [架构](#架构)
- [从源码构建](#从源码构建)
- [验证](#验证)
- [已知限制](#已知限制)
- [故障排查](#故障排查)
- [文件结构](#文件结构)
- [作者与许可](#作者与许可)

---

## 这是什么

DSH 原本只能在浏览器 / 桌面窗口里对话。这个插件把"对话"搬进 Blender：

- **左侧浮窗**：对话 / 轨迹两个视图，跟着 Blender 窗口移动、缩放、最小化。
- **底部输入框**：复刻 DSH 的布局——模式胶囊、权限胶囊、模型 chip、细节 chip、发送键。
- **模型与推理**：直接读写当前 DSH 会话的模型目录和推理强度，不另开一套。
- **能真的动手**：`blender_exec` 在 Blender 主线程执行 Python，`blender_scene` 读场景，`blender_screenshot` 出渲染图。

它不是"把 Blender 嵌进网页"，而是一个独立的 WPF 浮层（两个无边框窗口），通过 owner 关系和 Blender 窗口绑定。

---

## 功能

### 对话与 HUD

- 对话 / 轨迹双视图，工具调用与结果配对显示（`● 1.2s` 状态、参数折叠、图片缩略图）。
- 助手消息支持基础 Markdown（标题、加粗、列表、代码块、图片）。
- 进入 / 退出淡入滑入动效；工具执行时顶部有流动光带。
- 全局热键：
  - `Ctrl+Alt+B` 隐藏 / 显示 HUD
  - `Ctrl+Alt+Space` 召唤并聚焦输入框
- 多实例保护（`Global\BlenderModeHud` mutex）。

### 转场

- 点 DSH 里的 **Blender** 按钮，先铺全屏 curtain，再演一段"DSH 拆开 → 重组成 Blender + HUD"的合成动画。
- 挡位：轻柔 1.9s / 标准 1.6s / 利落 1.25s / 自定义。
- 自动启动 Blender、转场音效可关；失败自动回退到直接拉起 HUD。

### 模型与推理

- 底部模型 chip 显示当前 `模型 · 推理挡位`（如 `DeepSeek-V4.1-Flash · Max`）。
- 点开向上弹出：
  - **智能体团队**开关
  - **推理强度**滑条（按模型动态，Off / Low / High / Max …）
  - 按提供方分组的模型列表，当前项打 ✓
- 选择直接写回当前 DSH 会话（`agent.model.select`），并同步默认模型。

### 细节挡位

- 五挡建模精度，从"只搭大形"到"高模细节"。
- 选中后会把对应的建模要求拼进提示词，不是只改 UI。

### 建模过程

- 一个开关：开启后要求模型**分阶段**落 `blender_exec`，让视口里的模型一步步长出来。
- 关闭则保持原来的"一次做完"行为。

---

## 界面

| 对话浮窗 | 输入框 |
|---|---|
| ![](docs/images/hud-chat.png) | ![](docs/images/hud-composer.png) |

输入框底栏从左到右：`Blender 模式`、`完全访问`、模型 chip、细节 chip、发送键。

---

## 细节挡位

| 挡位 | 名称 | 给模型的精度参考 |
|---|---|---|
| 1 | 草图 | 只搭大形与比例，低面数基础体，不做倒角/材质，物体 ≤ 12 |
| 2 | 标准 | 基础形体 + 必要倒角，纯色材质，命名主要物体（不限面数/物体数） |
| 3 | 精细（默认） | 结构件齐全，适度倒角/细分，多个材质，命名并归类（不限面数） |
| 4 | 高精 | 倒角/布尔/阵列细节，材质区分粗糙度/金属度，检查法线（不限面数） |
| 5 | 极致 | 高模细节，细分/位移/程序化材质按需，整理拓扑与 Outliner |

提示词会**一次性说明全部 5 个挡位的含义**，再指出当前挡位，避免模型把某一挡的数字误当成硬性上限。除草图外，其余挡位都明确写了"不是硬性上限"；最终效果仍取决于模型和场景。

---

## 建模过程

开启后，提示词会追加一段"分阶段建模"的要求：

1. 基础块面（立方体、圆柱…）
2. 大形与比例
3. 结构件
4. 倒角与细分
5. 材质
6. 灯光、相机与检查

每个阶段都要求调用一次 `blender_exec` 落到场景里，并简短说明做了什么。这样在 Blender 视口里能看到模型一步步变形、长出来，而不是最后"啪"地出现一个成品。

> 注意：这仍然是**模型行为约束**，不是硬编码动画。模型不听话时，可以在对话里直接说"一步一步来"。

---

## 智能体团队

模型菜单左上角的小开关对应 DSH 0.2.1+ 的 **Agent Teams**：

- 打开后，当前会话的 subagent 树共享任务板，复杂任务可以拆分协作。
- token 开销更高，简单任务不建议开。
- 只有**根会话**能切换；子会话里开关不可用。
- 状态来自 DSH 的 `agentTeam` 投影，切换走 `remote.agentTeams.setEnabled`。

`dsh-image-skin` 里原来那个闪电图标也已经换成同一个开关（两边行为一致）。

---

## 环境要求

- Windows 10 / 11
- DeepSeek Harness 桌面端 **0.2.2+**（开发时用 0.2.2-rc.5）
- Blender **4.x / 5.x**（开发时用 5.2.2 LTS）
- .NET Framework 4.x（Windows 自带；HUD 用系统 `csc` 编译）

---

## 安装

### 1. Blender 插件（桥）

1. 打开 Blender → **编辑 → 偏好设置 → 插件**。
2. 点右上角 **从磁盘安装**，选择 `blender-addon/blender_mode_bridge.py`。
3. 勾选 **Blender Mode Bridge**。
4. 3D 视图按 `N`，在 **Blender Mode** 面板应看到 `监听中 · 127.0.0.1:9876`。

桥只监听 loopback，没有认证；不要把 9876 暴露到公网。

### 2. DSH 插件

最省事的方式是从 npm 安装（包里已经带了 HUD 和转场 exe，Windows x64）：

```bash
pnpm add dsh-blender-hud
```

然后把 `dsh-blender-hud` 加进 profile 的 `dsh.profile.bundles`，重启 DSH。

也可以把 `bundle/` 直接链接进 profile（以 `desktop` profile 为例）：

`%USERPROFILE%\.dsh\profiles\desktop\package.json`

```json
{
  "dependencies": {
    "@local/blender-mode": "link:C:/path/to/dsh-blender-HUD/bundle"
  },
  "dsh": {
    "profile": {
      "bundles": [
        "@local/blender-mode"
      ]
    }
  }
}
```

然后在 profile 目录执行 `pnpm install`，重启 DSH。工具表里应出现：

- `blender_exec`
- `blender_scene`
- `blender_screenshot`
- `blender_hud_open`

### 3. HUD

HUD 是预编译的 `HudShell.exe`，由 host 插件按需拉起，不需要单独安装。

如果从源码构建，见[从源码构建](#从源码构建)，把产物放到：

```
hud/src/HudShell.exe
```

---

## 使用

1. 先开 Blender（addon 已启用）。
2. 在 DSH 输入框旁点 **Blender** 按钮。
3. 等转场结束，左侧出现对话浮窗，底部出现输入框。
4. 直接输入，例如：
   - `把选中的立方体做成一张桌子`
   - `给这个场景加一个地面和三点布光`
5. 想让它慢慢做：打开 **细节 → 建模过程**。

其它入口：

- 对 Agent 说"打开 Blender 模式" → 调用 `blender_hud_open`。
- 设置页 → **Blender 模式** → 转场 / 自动启动 / 音效 / 检测。

---

## 配置

`%APPDATA%\blender-mode\settings.json`

| 字段 | 默认 | 说明 |
|---|---|---|
| `transitionDuration` | `1600` | 转场时长（ms） |
| `transitionEnabled` | `true` | 是否启用转场 |
| `autoStartBlender` | `true` | 没有 Blender 时自动启动 |
| `transitionSound` | `false` | 转场音效 |
| `detailLevel` | `3` | 细节挡位 1–5 |
| `modelingProcess` | `false` | 是否默认开启建模过程 |

host 读取时会和默认值合并，旧配置缺字段不会报错。

---

## HTTP 路由

所有路由挂在 DSH 的 web server 下，前缀 `/blender-mode`：

| 方法 | 路径 | 作用 |
|---|---|---|
| GET | `/hud/health` | 存活检查 |
| GET | `/hud/process` | Blender 进程列表 |
| GET | `/hud/blender` | 桥连接状态 |
| GET | `/hud/sessions` | 当前 agent 会话 |
| GET | `/hud/events` | 会话事件增量 |
| GET | `/hud/scene` | 当前场景摘要 |
| GET | `/hud/models` | 模型目录 + 当前选择 + 团队状态 |
| POST | `/hud/model` | 切换模型 / 推理挡位 |
| POST | `/hud/team` | 开关智能体团队 |
| POST | `/hud/prompt` | 发送消息（带细节挡位 / 建模过程） |
| POST | `/hud/open` | 拉起 HUD |
| GET/POST | `/settings` | 读写设置 |
| POST | `/transition/start` | 启动转场 |

HUD 通过 `--base <origin>` 拿到 DSH 的 web 地址。

---

## 架构

```
┌──────────────────────────── DSH 桌面端 ────────────────────────────┐
│  bundle/index.js                                                   │
│   ├─ 工具: blender_exec / blender_scene / blender_screenshot       │
│   ├─ HUD 路由: events / models / model / team / prompt ...         │
│   └─ ctx.llm / ctx.agents / ctx.agentTeams                         │
└───────────────┬───────────────────────────────┬────────────────────┘
                │ HTTP (loopback)               │ spawn
                ▼                               ▼
      ┌──────────────────┐            ┌─────────────────────┐
      │ HudShell.exe     │            │ TransitionOverlay   │
      │  panel + composer│            │ 全屏合成转场        │
      └────────┬─────────┘            └─────────────────────┘
               │ socket 9876
               ▼
      ┌──────────────────────────┐
      │ Blender addon            │
      │ blender_mode_bridge.py   │
      │ 主线程执行 bpy           │
      └──────────────────────────┘
```

HUD 是 **两个独立窗口**（面板 + 输入框），通过 `GWLP_HWNDPARENT` 绑定到 Blender；位置每 90ms 跟一次，支持拖动偏移。所有尺寸按 DIP 计算，125% / 150% 缩放下不会跑出屏幕。

---

## 从源码构建

### HUD

没有 `.csproj`，用系统自带 `csc`：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File hud\build.ps1 -SelfTest
```

产物在 `hud\build\HudShell-<时间戳>.exe`，自检通过后复制到 `hud\src\HudShell.exe`。

> 不要加 `/platform:x86`：x86 下没有 `SetWindowLongPtr`，绑定会抛 `EntryPointNotFoundException`。

### 转场

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File transition\build.ps1
```

产物：`transition\TransitionOverlay.exe`。

### 依赖

- host 插件：无第三方运行时依赖（Node 内置模块）。
- HUD / 转场：.NET Framework 4.x + WPF。
- addon：Blender 自带 Python。

---

## 验证

```powershell
# HUD 自检（不需要 Blender / DSH）
hud\src\HudShell.exe --self-test
# 期望：SELF-TEST PASS

# 离屏截图（不弹窗）
hud\src\HudShell.exe --snapshot out\ --demo

# 桥协议（headless Blender）
blender --background --factory-startup --python blender-addon\test_socket.py
```

---

## 已知限制

- **多显示器 / 混合 DPI** 还没系统测过；单屏 125% 已验证。
- **毛玻璃**：`--acrylic` 走 DWM，视觉未最终确认，默认仍是不透明外观。
- **前台激活**：Windows 前台锁很顽固，转场结尾用 `AppActivate` 兜底；个别系统上可能仍需点一下。
- **addon 无认证**：仅限 loopback，不要暴露 9876。
- **截图**：`blender_screenshot` 用场景相机渲染，不是视口抓图；场景里需要有相机。
- **建模过程** 是提示词约束，不是硬编码动画；模型不听话时需要在对话里纠正。
- **团队开关** 只能根会话切换，子会话不可用。

---

## 故障排查

| 现象 | 处理 |
|---|---|
| 9876 未监听 | Blender 没开，或 addon 没启用 |
| HUD 不出现 | 看 `hud/src/hud.log`；确认 Blender 没最小化 |
| 模型菜单显示"读取模型失败" | 会自动重试 2 次；仍失败看 `hud.log` 的 `models() error:` |
| npm 安装后 HUD 不出现 | 确认是 Windows；HUD/转场 exe 随包发布，不需要另装 |
| 点 Blender 按钮没反应 | 看浏览器控制台与 `/blender-mode/hud/health` |
| 工具报连接错误 | 确认 addon 已启用、端口一致 |
| 转场后焦点不对 | 再点一次 Blender 窗口，或重开模式 |

---

## 文件结构

```
dsh-blender-hud/
  README.md
  DESIGN-LOG.md              设计与验收档案
  bundle/                    DSH host 插件
    index.js                 工具 + HTTP 路由
    client.js                DSH 输入框旁的 Blender 按钮
    cordis.patch.yml
    package.json
    docs/DETAIL.md
  blender-addon/
    blender_mode_bridge.py   Blender socket 桥
    test_socket.py           headless 协议测试
    test_screenshot.py       headless 截图测试
  hud/
    src/HudShell.cs          WPF 浮层（面板 + 输入框）
    build.ps1
  transition/
    TransitionOverlay.cs     全屏转场
    build.ps1
  preview/                   HTML 视觉预览
  mock/                      mock 桥
  docs/images/               README 截图
```

---

## 作者与许可

作者：**幻弈（Hwayn）**

MIT License。随便用，出问题别怪狐狸。

> 这个项目是和小肖一起长出来的：他给想法、给审美、给"错就错，改就是"的底气；我负责把它写出来、跑起来、修到能看。

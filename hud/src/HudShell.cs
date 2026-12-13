using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BlenderModeHud
{
    internal struct RECT { public int Left, Top, Right, Bottom; }
    internal struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    internal static class Win32
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] public static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        public const int GWLP_HWNDPARENT = -8;
        public const uint GW_OWNER = 4;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const int SW_RESTORE = 9;
        public const int WM_HOTKEY = 0x0312;
        public const int HOTKEY_TOGGLE = 1;
        public const int HOTKEY_SUMMON = 2;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint VK_B = 0x42;
        public const uint VK_SPACE = 0x20;

        public static IntPtr FindMainWindow(uint pid)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint owner;
                GetWindowThreadProcessId(h, out owner);
                if (owner != pid || !IsWindowVisible(h)) return true;
                RECT r;
                if (!GetWindowRect(h, out r)) return true;
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    best = h;
                }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        /// <summary>
        /// Locate a Blender top-level window without enumerating processes.
        /// Process enumeration can be filtered for this executable (Windows sandbox /
        /// restricted token), while window enumeration always sees every window.
        /// Blender's main window uses the GHOST class; the title always ends with
        /// something like "* (未保存) - Blender 5.2.2 LTS".
        /// </summary>
        public static IntPtr FindBlenderWindow(out uint pid)
        {
            IntPtr best = IntPtr.Zero;
            uint bestPid = 0;
            long bestScore = 0;
            long bestArea = 0;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h)) return true;
                string cls = ClassOf(h);
                string title = TitleOf(h);
                bool ghost = string.Equals(cls, "GHOST_WindowClass", StringComparison.Ordinal);
                bool titled = title.IndexOf("Blender", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!ghost && !titled) return true;
                RECT r;
                if (!GetWindowRect(h, out r)) return true;
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area <= 0) return true;
                // Prefer a real Blender main window: GHOST class, then a non-empty title
                // (the splash screen has a title but no GHOST class), then the largest area.
                long score = (ghost ? 2L : 0L) + (title.Length > 0 ? 1L : 0L);
                if (score > bestScore || (score == bestScore && area > bestArea))
                {
                    bestScore = score;
                    bestArea = area;
                    best = h;
                    uint owner;
                    GetWindowThreadProcessId(h, out owner);
                    bestPid = owner;
                }
                return true;
            }, IntPtr.Zero);
            pid = bestPid;
            return best;
        }

        /// <summary>Largest visible top-level window whose title contains the given text.</summary>
        public static IntPtr FindWindowByTitle(string needle)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!IsWindowVisible(h)) return true;
                if (TitleOf(h).IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) return true;
                RECT r;
                if (!GetWindowRect(h, out r)) return true;
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    best = h;
                }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        public static string TitleOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string ClassOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static void Foreground(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
            IntPtr foreground = GetForegroundWindow();
            uint pid;
            uint foregroundThread = GetWindowThreadProcessId(foreground, out pid);
            uint currentThread = GetCurrentThreadId();
            bool attached = false;
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attached = AttachThreadInput(currentThread, foregroundThread, true);
            }
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            if (attached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    internal struct ClientBox
    {
        public double X, Y, Width, Height;
    }

    internal static class Geometry
    {
        public static ClientBox ClientOnScreen(IntPtr hwnd)
        {
            RECT client;
            Win32.GetClientRect(hwnd, out client);
            POINT origin = new POINT();
            origin.X = 0;
            origin.Y = 0;
            Win32.ClientToScreen(hwnd, ref origin);
            ClientBox box = new ClientBox();
            box.X = origin.X;
            box.Y = origin.Y;
            box.Width = client.Right - client.Left;
            box.Height = client.Bottom - client.Top;
            return box;
        }
    }

    internal static class Diag
    {
        private static readonly string LogPath =
            System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hud.log");

        public static void Write(string message)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff ") + message + Environment.NewLine);
            }
            catch
            {
                // Diagnostics must never break the HUD.
            }
        }
    }

    internal static class Palette
    {
        public static SolidColorBrush Brush(byte alpha, byte r, byte g, byte b)
        {
            return new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
        }

        public static readonly SolidColorBrush Text = Brush(255, 236, 236, 241);
        public static readonly SolidColorBrush Dim = Brush(255, 166, 166, 178);
        public static readonly SolidColorBrush Faint = Brush(255, 134, 134, 148);
        public static readonly SolidColorBrush Accent = Brush(255, 125, 151, 255);
        public static readonly SolidColorBrush Green = Brush(255, 91, 228, 155);
        public static readonly SolidColorBrush Amber = Brush(255, 245, 194, 91);
        public static readonly SolidColorBrush PanelFill = Brush(238, 25, 26, 32);
        public static readonly SolidColorBrush PanelStroke = Brush(26, 255, 255, 255);
        public static readonly SolidColorBrush CardFill = Brush(9, 255, 255, 255);
        public static readonly SolidColorBrush CardStroke = Brush(26, 255, 255, 255);
        public static readonly SolidColorBrush UserBubble = Brush(255, 38, 44, 66);
        public static readonly SolidColorBrush TabActive = Brush(26, 255, 255, 255);
        public static readonly SolidColorBrush CodeText = Brush(255, 185, 198, 245);
    }

    internal sealed class HudEvent
    {
        public string Type = "";
        public long Seq;
        public double TimeMs;
        public string Text = "";
        public string Name = "";
        public string Arguments = "";
        public string CallId = "";
        public string Reason = "";
        public bool IsError;
    }

    internal sealed class EventsPage
    {
        public long Seq;
        public List<HudEvent> Items = new List<HudEvent>();
    }

    internal sealed class BlenderStatus
    {
        public bool Connected;
        public string Version = "";
    }

    internal sealed class SceneInfo
    {
        public bool Ok;
        public string Scene = "";
        public string ActiveObject = "";
        public string Mode = "";
        public int Frame;
    }

    internal sealed class ModelEffortInfo
    {
        public string Id = "";
        public string Name = "";
        public string Description = "";
    }

    internal sealed class ModelInfo
    {
        public string Id = "";
        public string Name = "";
        public string Badge = "";
        public string DefaultEffort = "";
        public List<ModelEffortInfo> Efforts = new List<ModelEffortInfo>();
    }

    internal sealed class ModelGroupInfo
    {
        public string Id = "";
        public string Name = "";
        public List<ModelInfo> Models = new List<ModelInfo>();
    }

    internal sealed class ModelCatalogInfo
    {
        public bool Ok;
        public string Error = "";
        public List<ModelGroupInfo> Groups = new List<ModelGroupInfo>();
        public string Provider = "";
        public string Model = "";
        public string ReasoningEffort = "";
        public bool TeamAvailable;
        public bool TeamEnabled;

        public ModelInfo FindModel(string provider, string model)
        {
            foreach (ModelGroupInfo group in Groups)
            {
                if (!string.Equals(group.Id, provider, StringComparison.Ordinal)) continue;
                foreach (ModelInfo entry in group.Models)
                {
                    if (string.Equals(entry.Id, model, StringComparison.Ordinal)) return entry;
                }
            }
            return null;
        }

        public ModelInfo FirstModel()
        {
            foreach (ModelGroupInfo group in Groups)
            {
                if (group.Models.Count > 0) return group.Models[0];
            }
            return null;
        }

        public string GroupName(string provider)
        {
            foreach (ModelGroupInfo group in Groups)
            {
                if (string.Equals(group.Id, provider, StringComparison.Ordinal)) return group.Name;
            }
            return provider;
        }
    }

    internal sealed class HudApi
    {
        private readonly WebClient _client = new WebClient { Encoding = Encoding.UTF8 };
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private readonly string _base;

        public HudApi(string baseUrl)
        {
            _base = (baseUrl ?? "http://127.0.0.1:64591").TrimEnd('/');
        }

        private static string Str(object value)
        {
            return value == null ? "" : Convert.ToString(value);
        }

        private static long Long(object value)
        {
            if (value == null) return 0;
            try { return Convert.ToInt64(value); } catch { return 0; }
        }

        private static double Double(object value)
        {
            if (value == null) return 0;
            try { return Convert.ToDouble(value); } catch { return 0; }
        }

        private static IList AsList(object value)
        {
            var arrayList = value as ArrayList;
            if (arrayList != null) return arrayList;
            var array = value as object[];
            if (array != null) return array;
            return null;
        }

        public List<KeyValuePair<string, string>> Sessions()
        {
            string raw = _client.DownloadString(_base + "/blender-mode/hud/sessions");
            var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
            var result = new List<KeyValuePair<string, string>>();
            if (root == null) return result;
            IList items = root.ContainsKey("items") ? AsList(root["items"]) : null;
            if (items == null) return result;
            foreach (var entry in items)
            {
                var item = entry as Dictionary<string, object>;
                if (item == null) continue;
                result.Add(new KeyValuePair<string, string>(
                    item.ContainsKey("id") ? Str(item["id"]) : "",
                    item.ContainsKey("status") ? Str(item["status"]) : ""));
            }
            return result;
        }

        public BlenderStatus GetBlenderStatus()
        {
            var status = new BlenderStatus();
            try
            {
                string raw = _client.DownloadString(_base + "/blender-mode/hud/blender");
                var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
                if (root == null) return status;
                status.Connected = root.ContainsKey("connected")
                    && root["connected"] is bool
                    && (bool)root["connected"];
                status.Version = root.ContainsKey("version") ? Str(root["version"]) : "";
            }
            catch
            {
                status.Connected = false;
            }
            return status;
        }

        public EventsPage Events(string sessionId, long after, int limit)
        {
            string url = string.Format(
                "{0}/blender-mode/hud/events?sessionId={1}&after={2}&limit={3}",
                _base, Uri.EscapeDataString(sessionId), after, limit);
            string raw = _client.DownloadString(url);
            var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
            var page = new EventsPage();
            if (root == null) return page;
            page.Seq = root.ContainsKey("seq") ? Long(root["seq"]) : 0;
            IList items = root.ContainsKey("items") ? AsList(root["items"]) : null;
            if (items == null) return page;
            foreach (var entry in items)
            {
                var item = entry as Dictionary<string, object>;
                if (item == null) continue;
                var hudEvent = new HudEvent();
                hudEvent.Type = item.ContainsKey("type") ? Str(item["type"]) : "";
                hudEvent.Seq = item.ContainsKey("seq") ? Long(item["seq"]) : 0;
                hudEvent.TimeMs = item.ContainsKey("time") ? Double(item["time"]) : 0;
                hudEvent.Text = item.ContainsKey("text") ? Str(item["text"]) : "";
                hudEvent.Name = item.ContainsKey("name") ? Str(item["name"]) : "";
                hudEvent.Arguments = item.ContainsKey("arguments") ? Str(item["arguments"]) : "";
                hudEvent.CallId = item.ContainsKey("callId") ? Str(item["callId"]) : "";
                hudEvent.Reason = item.ContainsKey("reason") ? Str(item["reason"]) : "";
                hudEvent.IsError = item.ContainsKey("isError") && item["isError"] is bool && (bool)item["isError"];
                page.Items.Add(hudEvent);
            }
            return page;
        }

        public SceneInfo GetScene()
        {
            var info = new SceneInfo();
            try
            {
                string raw = _client.DownloadString(_base + "/blender-mode/hud/scene");
                var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
                if (root == null) return info;
                info.Ok = root.ContainsKey("ok") && root["ok"] is bool && (bool)root["ok"];
                info.Scene = root.ContainsKey("scene") ? Str(root["scene"]) : "";
                info.ActiveObject = root.ContainsKey("activeObject") ? Str(root["activeObject"]) : "";
                info.Mode = root.ContainsKey("mode") ? Str(root["mode"]) : "";
                info.Frame = root.ContainsKey("frame") ? (int)Long(root["frame"]) : 0;
            }
            catch
            {
                info.Ok = false;
            }
            return info;
        }

        public void Prompt(string sessionId, string text, string context, int detailLevel, bool modelingProcess)
        {
            var payload = new Dictionary<string, object>();
            payload["sessionId"] = sessionId;
            payload["text"] = text;
            payload["detailLevel"] = detailLevel;
            payload["modelingProcess"] = modelingProcess;
            if (!string.IsNullOrEmpty(context)) payload["context"] = context;
            _client.Headers[HttpRequestHeader.ContentType] = "application/json";
            _client.UploadString(_base + "/blender-mode/hud/prompt", "POST", _json.Serialize(payload));
        }

        public ModelCatalogInfo Models(string sessionId)
        {
            var catalog = new ModelCatalogInfo();
            try
            {
                string url = _base + "/blender-mode/hud/models?sessionId="
                    + Uri.EscapeDataString(sessionId == null ? "" : sessionId);
                string raw = _client.DownloadString(url);
                var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
                if (root == null) { catalog.Error = "empty response"; return catalog; }
                catalog.Ok = root.ContainsKey("ok") && root["ok"] is bool && (bool)root["ok"];
                catalog.Error = root.ContainsKey("error") ? Str(root["error"]) : "";
                IList groups = root.ContainsKey("groups") ? AsList(root["groups"]) : null;
                if (groups != null)
                {
                    foreach (var groupEntry in groups)
                    {
                        var groupMap = groupEntry as Dictionary<string, object>;
                        if (groupMap == null) continue;
                        var group = new ModelGroupInfo();
                        group.Id = groupMap.ContainsKey("id") ? Str(groupMap["id"]) : "";
                        group.Name = groupMap.ContainsKey("name") ? Str(groupMap["name"]) : group.Id;
                        IList models = groupMap.ContainsKey("models") ? AsList(groupMap["models"]) : null;
                        if (models != null)
                        {
                            foreach (var modelEntry in models)
                            {
                                var modelMap = modelEntry as Dictionary<string, object>;
                                if (modelMap == null) continue;
                                var model = new ModelInfo();
                                model.Id = modelMap.ContainsKey("id") ? Str(modelMap["id"]) : "";
                                model.Name = modelMap.ContainsKey("name") ? Str(modelMap["name"]) : model.Id;
                                model.Badge = modelMap.ContainsKey("badge") ? Str(modelMap["badge"]) : "";
                                if (modelMap.ContainsKey("reasoning"))
                                {
                                    var reasoning = modelMap["reasoning"] as Dictionary<string, object>;
                                    if (reasoning != null)
                                    {
                                        if (reasoning.ContainsKey("defaultEffort"))
                                        {
                                            model.DefaultEffort = Str(reasoning["defaultEffort"]);
                                        }
                                        IList efforts = reasoning.ContainsKey("efforts")
                                            ? AsList(reasoning["efforts"]) : null;
                                        if (efforts != null)
                                        {
                                            foreach (var effortEntry in efforts)
                                            {
                                                var effortMap = effortEntry as Dictionary<string, object>;
                                                if (effortMap == null) continue;
                                                var effort = new ModelEffortInfo();
                                                effort.Id = effortMap.ContainsKey("id") ? Str(effortMap["id"]) : "";
                                                effort.Name = effortMap.ContainsKey("name") ? Str(effortMap["name"]) : effort.Id;
                                                effort.Description = effortMap.ContainsKey("description")
                                                    ? Str(effortMap["description"]) : "";
                                                model.Efforts.Add(effort);
                                            }
                                        }
                                    }
                                }
                                group.Models.Add(model);
                            }
                        }
                        catalog.Groups.Add(group);
                    }
                }
                if (root.ContainsKey("current"))
                {
                    var current = root["current"] as Dictionary<string, object>;
                    if (current != null)
                    {
                        catalog.Provider = current.ContainsKey("provider") ? Str(current["provider"]) : "";
                        catalog.Model = current.ContainsKey("model") ? Str(current["model"]) : "";
                        catalog.ReasoningEffort = current.ContainsKey("reasoningEffort")
                            ? Str(current["reasoningEffort"]) : "";
                    }
                }
                if (root.ContainsKey("team"))
                {
                    var team = root["team"] as Dictionary<string, object>;
                    if (team != null)
                    {
                        catalog.TeamAvailable = team.ContainsKey("available")
                            && team["available"] is bool && (bool)team["available"];
                        catalog.TeamEnabled = team.ContainsKey("enabled")
                            && team["enabled"] is bool && (bool)team["enabled"];
                    }
                }
            }
            catch (Exception ex)
            {
                catalog.Ok = false;
                catalog.Error = ex.Message;
                Diag.Write("models() error: " + ex.Message);
            }
            return catalog;
        }

        public string SelectModel(string sessionId, string provider, string model, string effort)
        {
            var payload = new Dictionary<string, object>();
            payload["sessionId"] = sessionId;
            payload["provider"] = provider;
            payload["model"] = model;
            if (!string.IsNullOrEmpty(effort)) payload["reasoningEffort"] = effort;
            _client.Headers[HttpRequestHeader.ContentType] = "application/json";
            string raw = _client.UploadString(_base + "/blender-mode/hud/model", "POST", _json.Serialize(payload));
            var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
            if (root != null && root.ContainsKey("ok") && root["ok"] is bool && !(bool)root["ok"])
            {
                return root.ContainsKey("error") ? Str(root["error"]) : "切换失败";
            }
            return "";
        }

        public string SetTeam(string sessionId, bool enabled)
        {
            var payload = new Dictionary<string, object>();
            payload["sessionId"] = sessionId;
            payload["enabled"] = enabled;
            _client.Headers[HttpRequestHeader.ContentType] = "application/json";
            string raw = _client.UploadString(_base + "/blender-mode/hud/team", "POST", _json.Serialize(payload));
            var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
            if (root != null && root.ContainsKey("ok") && root["ok"] is bool && !(bool)root["ok"])
            {
                return root.ContainsKey("error") ? Str(root["error"]) : "切换失败";
            }
            return "";
        }

        public int DetailLevel()
        {
            try
            {
                string raw = _client.DownloadString(_base + "/blender-mode/settings");
                var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
                if (root != null && root.ContainsKey("detailLevel")) return (int)Long(root["detailLevel"]);
            }
            catch
            {
                // Fall through to the default level.
            }
            return 3;
        }

        public bool ModelingProcess()
        {
            try
            {
                string raw = _client.DownloadString(_base + "/blender-mode/settings");
                var root = _json.DeserializeObject(raw) as Dictionary<string, object>;
                if (root != null && root.ContainsKey("modelingProcess")
                    && root["modelingProcess"] is bool) return (bool)root["modelingProcess"];
            }
            catch
            {
                // Fall through to the default.
            }
            return false;
        }

        public void SavePrefs(int detailLevel, bool modelingProcess)
        {
            var payload = new Dictionary<string, object>();
            payload["detailLevel"] = detailLevel;
            payload["modelingProcess"] = modelingProcess;
            _client.Headers[HttpRequestHeader.ContentType] = "application/json";
            _client.UploadString(_base + "/blender-mode/settings", "POST", _json.Serialize(payload));
        }
    }

    internal sealed class HudApp
    {
        private readonly HudApi _api;
        private readonly List<HudEvent> _events = new List<HudEvent>();
        private readonly Dictionary<string, ToolCardView> _toolCards =
            new Dictionary<string, ToolCardView>();
        private readonly HashSet<string> _shownImages =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private sealed class ToolCardView
        {
            public Border Root;
            public string Name = "";
            public TextBlock Meta;
            public TextBlock Chevron;
            public StackPanel Body;
            public Border CodeHost;
            public double CallTimeMs;
            public bool Expanded;
        }

        private sealed class SwitchView
        {
            public Border Root;
            public System.Windows.Shapes.Ellipse Knob;
            public TranslateTransform Shift;
            public bool IsOn;
            public Action<bool> Changed;

            public void Set(bool on, bool animate)
            {
                IsOn = on;
                Root.Background = on
                    ? new LinearGradientBrush(
                        Color.FromRgb(120, 170, 255), Color.FromRgb(186, 130, 255), 0)
                    : BrushFrom(40, 255, 255, 255);
                Root.BorderBrush = on
                    ? BrushFrom(90, 186, 170, 255)
                    : BrushFrom(40, 255, 255, 255);
                if (animate)
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    Shift.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(on ? 16 : 0, TimeSpan.FromMilliseconds(160))
                        {
                            EasingFunction = ease,
                        });
                }
                else
                {
                    Shift.X = on ? 16 : 0;
                }
            }
        }

        private sealed class RailView
        {
            public Grid Root;
            public Canvas Track;
            public Border Thumb;
            public Border Fill;
            public int Index;
            public int Count;
            public Action<int> Changed;
            public List<TextBlock> Labels = new List<TextBlock>();
            public bool Interactable = true;

            public void SetIndex(int index, bool animate)
            {
                if (Count <= 0) return;
                Index = Math.Min(Math.Max(index, 0), Count - 1);
                double travel = Math.Max(0, Track.Width - 18);
                double x = Count <= 1 ? 0 : travel * Index / (double)(Count - 1);
                if (animate)
                {
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    Thumb.BeginAnimation(Canvas.LeftProperty,
                        new DoubleAnimation(x, TimeSpan.FromMilliseconds(140))
                        {
                            EasingFunction = ease,
                        });
                }
                else
                {
                    Canvas.SetLeft(Thumb, x);
                }
                if (Fill != null) Fill.Width = x + 18;
                for (int i = 0; i < Labels.Count; i++)
                {
                    Labels[i].Foreground = i == Index ? Palette.Text : Palette.Faint;
                    Labels[i].FontWeight = i == Index ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }
        }

        private Window _panel;
        private Window _composer;
        private Border _panelFrame;
        private Border _composerFrame;
        private StackPanel _chat;
        private StackPanel _trace;
        private ScrollViewer _scroll;
        private TextBox _input;
        private TextBlock _placeholder;
        private TextBlock _panelStatus;
        private TextBlock _composerStatus;
        private Button _chatTab;
        private Button _traceTab;
        private DispatcherTimer _follow;
        private IntPtr _target = IntPtr.Zero;
        private string _sessionId;
        private long _lastSeq;
        private bool _closed;
        private bool _chatMode = true;
        private double _panelOffsetX;
        private double _panelOffsetY;
        private bool _loggedFirstFollow;
        private System.Windows.Shapes.Ellipse _statusDot;
        private bool? _blenderConnected;
        private string _blenderVersion = "";
        private string _activeObject = "";
        private string _sceneMode = "";
        private int _pollTick;
        private bool _hidden;
        private bool _hotkeyRegistered;
        private HwndSource _panelSource;
        private double _scale = 1.0;
        private bool _loggedScale;
        private TranslateTransform _panelShift;
        private TranslateTransform _composerShift;
        private bool _introPlayed;
        private bool _exiting;
        private bool _dotBreathing;
        private Border _progressLine;
        private TranslateTransform _progressShift;
        private bool _progressRunning;
        private int _pendingCount;
        private bool _holdForTransition;
        private string _readyFile;
        private DispatcherTimer _readyTimer;

        private StackPanel _effortHost;
        private bool _suppressModelChip;
        private bool _suppressDetailChip;
        private Border _modelChip;
        private Border _detailChip;
        private TextBlock _modelChipLabel;
        private TextBlock _detailChipLabel;
        private Popup _modelPopup;
        private Popup _detailPopup;
        private StackPanel _modelList;
        private ScrollViewer _modelScroll;
        private TextBlock _modelError;
        private TextBlock _effortValue;
        private TextBlock _detailValue;
        private TextBlock _detailDesc;
        private TextBlock _teamCaption;
        private SwitchView _teamSwitch;
        private SwitchView _processSwitch;
        private RailView _effortRail;
        private RailView _detailRail;
        private ModelCatalogInfo _catalog;
        private string _provider = "";
        private string _model = "";
        private string _effort = "";
        private int _detailLevel = 3;
        private bool _modelingProcess;
        private bool _prefsLoaded;
        private bool _modelBusy;
        private bool _catalogLoading;
        private int _catalogFailures;

        public HudApp(string baseUrl)
        {
            _api = new HudApi(baseUrl);
            BuildPanel();
            BuildComposer();
        }

        public Window PanelWindow { get { return _panel; } }
        public Window ComposerWindow { get { return _composer; } }
        public double Scale { get { return _scale; } }

        // ---------------------------------------------------------------- UI

        private static TextBlock Label(string text, double size, Brush color)
        {
            var block = new TextBlock();
            block.Text = text;
            block.FontSize = size;
            block.Foreground = color;
            block.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
            block.TextWrapping = TextWrapping.Wrap;
            return block;
        }

        private static Border Surface(double radius, Brush fill, Brush stroke)
        {
            var border = new Border();
            border.CornerRadius = new CornerRadius(radius);
            border.Background = fill;
            border.BorderBrush = stroke;
            border.BorderThickness = new Thickness(1);
            border.Effect = new DropShadowEffect
            {
                BlurRadius = 28,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = 0.45,
                Color = Colors.Black,
            };
            return border;
        }

        private static LinearGradientBrush Glass(double topAlpha, double bottomAlpha)
        {
            var brush = new LinearGradientBrush();
            brush.StartPoint = new Point(0, 0);
            brush.EndPoint = new Point(0, 1);
            brush.GradientStops.Add(new GradientStop(
                Color.FromArgb((byte)topAlpha, 30, 31, 38), 0));
            brush.GradientStops.Add(new GradientStop(
                Color.FromArgb((byte)bottomAlpha, 13, 14, 18), 1));
            return brush;
        }

        private static Button FlatButton(string text, double size, Brush color)
        {
            var button = new Button();
            button.Content = text;
            button.FontSize = size;
            button.Foreground = color;
            button.Background = Brushes.Transparent;
            button.BorderThickness = new Thickness(0);
            button.Padding = new Thickness(10, 5, 10, 5);
            button.Cursor = Cursors.Hand;
            return button;
        }

        private static ControlTemplate RoundedButtonTemplate(double radius)
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "Chrome";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            border.SetValue(Border.SnapsToDevicePixelsProperty, true);
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            template.VisualTree = border;
            return template;
        }

        private static Button TabButton(string text, bool active)
        {
            var button = new Button();
            button.Content = text;
            button.FontSize = 12.5;
            button.Foreground = active ? Palette.Text : Palette.Dim;
            button.Background = active ? Palette.TabActive : Brushes.Transparent;
            button.BorderThickness = new Thickness(0);
            button.Padding = new Thickness(14, 5, 14, 5);
            button.Cursor = Cursors.Hand;
            button.Template = RoundedButtonTemplate(8);
            return button;
        }

        private static FrameworkElement GripGlyph()
        {
            var grid = new Grid();
            grid.Width = 14;
            grid.Height = 16;
            for (int column = 0; column < 2; column++)
            {
                for (int row = 0; row < 3; row++)
                {
                    var dot = new System.Windows.Shapes.Ellipse();
                    dot.Width = 2.2;
                    dot.Height = 2.2;
                    dot.Fill = Palette.Faint;
                    dot.HorizontalAlignment = HorizontalAlignment.Left;
                    dot.VerticalAlignment = VerticalAlignment.Top;
                    dot.Margin = new Thickness(3 + column * 6, 2 + row * 5, 0, 0);
                    grid.Children.Add(dot);
                }
            }
            return grid;
        }

        private static Style ThinScrollBarStyle()
        {
            const string xaml = @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'>
  <Grid Background='Transparent'>
    <Track x:Name='PART_Track' IsDirectionReversed='True'>
      <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageUpCommand}' Opacity='0'/></Track.DecreaseRepeatButton>
      <Track.Thumb>
        <Thumb MinHeight='24'>
          <Thumb.Template>
            <ControlTemplate TargetType='Thumb'>
              <Border CornerRadius='99' Background='#26FFFFFF' Margin='1,0'/>
            </ControlTemplate>
          </Thumb.Template>
        </Thumb>
      </Track.Thumb>
      <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static ScrollBar.PageDownCommand}' Opacity='0'/></Track.IncreaseRepeatButton>
    </Track>
  </Grid>
</ControlTemplate>";
            var style = new Style(typeof(ScrollBar));
            style.Setters.Add(new Setter(ScrollBar.WidthProperty, 8.0));
            style.Setters.Add(new Setter(ScrollBar.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(ScrollBar.TemplateProperty, System.Windows.Markup.XamlReader.Parse(xaml)));
            return style;
        }

        private void BuildPanel()
        {
            _panel = new Window();
            _panel.WindowStyle = WindowStyle.None;
            _panel.AllowsTransparency = true;
            _panel.Background = Brushes.Transparent;
            _panel.ShowInTaskbar = false;
            _panel.ShowActivated = false;
            _panel.Width = 400;
            _panel.Height = 740;
            _panel.Left = -6000;
            _panel.Top = -6000;

            Border frame = Surface(18, Palette.PanelFill, Palette.PanelStroke);
            frame.Background = Glass(240, 234);
            frame.Effect = new DropShadowEffect
            {
                BlurRadius = 30,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = 0.45,
                Color = Colors.Black,
            };
            _panelFrame = frame;
            _panelShift = new TranslateTransform(0, 0);
            frame.RenderTransform = _panelShift;
            _panel.Opacity = 0;

            Grid grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(54) });
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });

            // header: segmented tabs on the left, drag + close on the right
            Grid header = new Grid();
            header.Margin = new Thickness(12, 0, 8, 0);
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border tabHost = new Border();
            tabHost.CornerRadius = new CornerRadius(11);
            tabHost.Background = BrushFrom(13, 255, 255, 255);
            tabHost.BorderBrush = BrushFrom(15, 255, 255, 255);
            tabHost.BorderThickness = new Thickness(1);
            tabHost.Padding = new Thickness(3);
            tabHost.VerticalAlignment = VerticalAlignment.Center;

            StackPanel tabs = new StackPanel();
            tabs.Orientation = Orientation.Horizontal;
            tabs.VerticalAlignment = VerticalAlignment.Center;
            _chatTab = TabButton("对话", true);
            _traceTab = TabButton("轨迹", false);
            _chatTab.Click += delegate { SetMode(true); };
            _traceTab.Click += delegate { SetMode(false); };
            tabs.Children.Add(_chatTab);
            tabs.Children.Add(_traceTab);
            tabHost.Child = tabs;
            Grid.SetColumn(tabHost, 0);
            header.Children.Add(tabHost);

            Button handle = new Button();
            handle.Content = GripGlyph();
            handle.Width = 28;
            handle.Height = 28;
            handle.Margin = new Thickness(6, 0, 2, 0);
            handle.Background = Brushes.Transparent;
            handle.BorderThickness = new Thickness(0);
            handle.Cursor = Cursors.SizeAll;
            handle.ToolTip = "拖动浮窗";
            handle.VerticalAlignment = VerticalAlignment.Center;
            handle.Template = RoundedButtonTemplate(8);
            handle.PreviewMouseLeftButtonDown += delegate { BeginPanelDrag(); };
            Grid.SetColumn(handle, 2);
            header.Children.Add(handle);

            Button close = FlatButton("×", 15, Palette.Dim);
            close.Width = 28;
            close.Height = 28;
            close.Padding = new Thickness(0);
            close.Margin = new Thickness(0);
            close.VerticalAlignment = VerticalAlignment.Center;
            close.Template = RoundedButtonTemplate(8);
            close.Click += delegate { ExitMode(); };
            Grid.SetColumn(close, 3);
            header.Children.Add(close);

            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var topLine = new System.Windows.Shapes.Rectangle();
            topLine.Height = 1;
            topLine.VerticalAlignment = VerticalAlignment.Top;
            var topGradient = new LinearGradientBrush();
            topGradient.StartPoint = new Point(0, 0);
            topGradient.EndPoint = new Point(1, 0);
            topGradient.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
            topGradient.GradientStops.Add(new GradientStop(Color.FromArgb(38, 255, 255, 255), 0.28));
            topGradient.GradientStops.Add(new GradientStop(Color.FromArgb(30, 255, 255, 255), 0.72));
            topGradient.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            topLine.Fill = topGradient;
            topLine.IsHitTestVisible = false;
            Grid.SetRow(topLine, 0);
            Grid.SetRowSpan(topLine, 3);
            grid.Children.Add(topLine);

            _progressLine = new Border();
            _progressLine.Width = 170;
            _progressLine.Height = 2;
            _progressLine.HorizontalAlignment = HorizontalAlignment.Left;
            _progressLine.VerticalAlignment = VerticalAlignment.Bottom;
            _progressLine.CornerRadius = new CornerRadius(1);
            var progressBrush = new LinearGradientBrush();
            progressBrush.StartPoint = new Point(0, 0);
            progressBrush.EndPoint = new Point(1, 0);
            progressBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 125, 151, 255), 0));
            progressBrush.GradientStops.Add(new GradientStop(Color.FromArgb(220, 125, 151, 255), 0.5));
            progressBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 125, 151, 255), 1));
            _progressLine.Background = progressBrush;
            _progressLine.Opacity = 0.9;
            _progressLine.Visibility = Visibility.Collapsed;
            _progressLine.IsHitTestVisible = false;
            _progressShift = new TranslateTransform(-180, 0);
            _progressLine.RenderTransform = _progressShift;
            Grid.SetRow(_progressLine, 0);
            grid.Children.Add(_progressLine);

            // body
            _scroll = new ScrollViewer();
            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _scroll.Padding = new Thickness(14, 6, 10, 10);
            try { _scroll.Resources[typeof(ScrollBar)] = ThinScrollBarStyle(); }
            catch (Exception ex) { Diag.Write("scrollbar style failed: " + ex.Message); }

            _chat = new StackPanel();
            _trace = new StackPanel();
            _scroll.Content = _chat;
            Grid.SetRow(_scroll, 1);
            grid.Children.Add(_scroll);

            // footer
            Border foot = new Border();
            foot.BorderThickness = new Thickness(0, 1, 0, 0);
            foot.BorderBrush = BrushFrom(15, 255, 255, 255);
            foot.Background = BrushFrom(30, 0, 0, 0);
            foot.Padding = new Thickness(16, 0, 16, 0);

            StackPanel footer = new StackPanel();
            footer.Orientation = Orientation.Horizontal;
            footer.VerticalAlignment = VerticalAlignment.Center;
            _statusDot = EllipseDot(footer, Palette.Faint);
            _statusDot.Width = 7;
            _statusDot.Height = 7;
            _panelStatus = Label("正在连接 DSH…", 11, Palette.Faint);
            _panelStatus.Margin = new Thickness(5, 0, 0, 0);
            footer.Children.Add(_panelStatus);
            foot.Child = footer;
            Grid.SetRow(foot, 2);
            grid.Children.Add(foot);

            frame.Child = grid;
            _panel.Content = frame;
        }

        private static System.Windows.Shapes.Ellipse EllipseDot(Panel host, Brush color)
        {
            var dot = new System.Windows.Shapes.Ellipse();
            dot.Width = 6;
            dot.Height = 6;
            dot.Fill = color;
            dot.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(dot);
            return dot;
        }

        private void BuildComposer()
        {
            _composer = new Window();
            _composer.WindowStyle = WindowStyle.None;
            _composer.AllowsTransparency = true;
            _composer.Background = Brushes.Transparent;
            _composer.ShowInTaskbar = false;
            _composer.ShowActivated = false;
            _composer.Width = 900;
            _composer.Height = 124;
            _composer.Left = -6000;
            _composer.Top = -6000;

            Border frame = Surface(20, Palette.PanelFill, BrushFrom(36, 255, 255, 255));
            frame.Background = Glass(236, 230);
            frame.Effect = new DropShadowEffect
            {
                BlurRadius = 28,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = 0.42,
                Color = Colors.Black,
            };
            _composerFrame = frame;
            _composerShift = new TranslateTransform(0, 8);
            frame.RenderTransform = _composerShift;
            _composer.Opacity = 0;
            frame.Padding = new Thickness(16, 10, 14, 10);

            Grid grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });

            Grid inputHost = new Grid();
            _input = new TextBox();
            _input.AcceptsReturn = false;
            _input.FontSize = 14.5;
            _input.Foreground = Palette.Text;
            _input.CaretBrush = Palette.Accent;
            _input.Background = Brushes.Transparent;
            _input.BorderThickness = new Thickness(0);
            _input.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
            _input.VerticalContentAlignment = VerticalAlignment.Center;
            _input.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    Send();
                }
            };
            inputHost.Children.Add(_input);

            _placeholder = Label("描述你想让 Blender 做什么…", 14.5, Palette.Faint);
            _placeholder.Margin = new Thickness(2, 2, 0, 0);
            _placeholder.IsHitTestVisible = false;
            _placeholder.VerticalAlignment = VerticalAlignment.Center;
            inputHost.Children.Add(_placeholder);

            _input.TextChanged += delegate
            {
                _placeholder.Visibility = _input.Text.Length == 0 && !_input.IsFocused
                    ? Visibility.Visible : Visibility.Collapsed;
            };
            _input.GotFocus += delegate
            {
                _placeholder.Visibility = Visibility.Collapsed;
                _composerFrame.BorderBrush = BrushFrom(64, 125, 151, 255);
            };
            _input.LostFocus += delegate
            {
                _placeholder.Visibility = _input.Text.Length == 0
                    ? Visibility.Visible : Visibility.Collapsed;
                _composerFrame.BorderBrush = BrushFrom(36, 255, 255, 255);
            };

            Grid.SetRow(inputHost, 0);
            grid.Children.Add(inputHost);

            Grid toolbar = new Grid();
            StackPanel left = new StackPanel();
            left.Orientation = Orientation.Horizontal;
            left.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(Pill("Blender 模式", Palette.Accent, true));
            left.Children.Add(Pill("完全访问", Palette.Dim, false));
            toolbar.Children.Add(left);

            StackPanel right = new StackPanel();
            right.Orientation = Orientation.Horizontal;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Center;

            _modelChip = MakeChip(out _modelChipLabel);
            _modelChipLabel.Text = "选择模型";
            _modelChip.MaxWidth = 200;
            _modelChip.PreviewMouseLeftButtonDown += delegate
            {
                if (_modelPopup != null && _modelPopup.IsOpen)
                {
                    _modelPopup.IsOpen = false;
                    _suppressModelChip = true;
                }
            };
            _modelChip.MouseLeftButtonUp += delegate
            {
                if (_suppressModelChip)
                {
                    _suppressModelChip = false;
                    return;
                }
                ToggleModelPopup();
            };
            right.Children.Add(_modelChip);

            _detailChip = MakeChip(out _detailChipLabel);
            _detailChip.MaxWidth = 130;
            _detailChip.PreviewMouseLeftButtonDown += delegate
            {
                if (_detailPopup != null && _detailPopup.IsOpen)
                {
                    _detailPopup.IsOpen = false;
                    _suppressDetailChip = true;
                }
            };
            _detailChip.MouseLeftButtonUp += delegate
            {
                if (_suppressDetailChip)
                {
                    _suppressDetailChip = false;
                    return;
                }
                ToggleDetailPopup();
            };
            right.Children.Add(_detailChip);

            _composerStatus = Label("", 10.5, Palette.Faint);
            _composerStatus.Margin = new Thickness(2, 0, 10, 0);
            _composerStatus.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(_composerStatus);

            Button send = new Button();
            send.Content = "↑";
            send.FontSize = 15;
            send.FontWeight = FontWeights.SemiBold;
            send.Width = 30;
            send.Height = 30;
            send.Foreground = BrushFrom(255, 11, 13, 22);
            send.Background = Palette.Accent;
            send.BorderThickness = new Thickness(0);
            send.Cursor = Cursors.Hand;
            send.Template = RoundedButtonTemplate(16);
            send.Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(125, 151, 255),
                BlurRadius = 18,
                ShadowDepth = 0,
                Opacity = 0.40,
            };
            send.Click += delegate { Send(); };
            right.Children.Add(send);
            toolbar.Children.Add(right);

            Grid.SetRow(toolbar, 1);
            grid.Children.Add(toolbar);

            frame.Child = grid;
            _composer.Content = frame;

            BuildModelPopup();
            BuildDetailPopup();
            UpdateChips();
            LoadPrefsAsync();
        }

        private Border MakeChip(out TextBlock label)
        {
            Border chip = new Border();
            chip.Height = 28;
            chip.CornerRadius = new CornerRadius(999);
            chip.Padding = new Thickness(11, 0, 11, 0);
            chip.Margin = new Thickness(0, 0, 8, 0);
            chip.Background = BrushFrom(16, 255, 255, 255);
            chip.BorderBrush = BrushFrom(28, 255, 255, 255);
            chip.BorderThickness = new Thickness(1);
            chip.Cursor = Cursors.Hand;
            chip.VerticalAlignment = VerticalAlignment.Center;
            StackPanel host = new StackPanel();
            host.Orientation = Orientation.Horizontal;
            host.VerticalAlignment = VerticalAlignment.Center;
            label = new TextBlock();
            label.FontSize = 11.5;
            label.Foreground = Palette.Dim;
            label.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.TextWrapping = TextWrapping.NoWrap;
            label.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(label);
            TextBlock caret = new TextBlock();
            caret.Text = "⌄";
            caret.FontSize = 9;
            caret.Margin = new Thickness(5, 1, 0, 0);
            caret.Foreground = Palette.Faint;
            caret.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(caret);
            chip.Child = host;
            chip.MouseEnter += delegate { chip.Background = BrushFrom(28, 255, 255, 255); };
            chip.MouseLeave += delegate { chip.Background = BrushFrom(16, 255, 255, 255); };
            return chip;
        }

        private static CustomPopupPlacement[] RightAlignedPopup(
            Size popupSize, Size targetSize, Point offset)
        {
            double x = targetSize.Width - popupSize.Width;
            return new CustomPopupPlacement[]
            {
                new CustomPopupPlacement(
                    new Point(x, -popupSize.Height - 10), PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(
                    new Point(x, targetSize.Height + 10), PopupPrimaryAxis.Horizontal),
            };
        }

        private Border PopupSurface(double width)
        {
            Border surface = new Border();
            surface.Width = width;
            surface.CornerRadius = new CornerRadius(18);
            surface.Background = BrushFrom(248, 27, 28, 34);
            surface.BorderBrush = BrushFrom(30, 255, 255, 255);
            surface.BorderThickness = new Thickness(1);
            surface.Padding = new Thickness(14, 13, 14, 14);
            surface.Effect = new DropShadowEffect
            {
                BlurRadius = 34,
                ShadowDepth = 10,
                Direction = 270,
                Opacity = 0.55,
                Color = Colors.Black,
            };
            return surface;
        }

        private void BuildModelPopup()
        {
            _modelPopup = new Popup();
            _modelPopup.PlacementTarget = _modelChip;
            _modelPopup.Placement = PlacementMode.Custom;
            _modelPopup.CustomPopupPlacementCallback = RightAlignedPopup;
            _modelPopup.StaysOpen = false;
            _modelPopup.AllowsTransparency = true;
            _modelPopup.PopupAnimation = PopupAnimation.Fade;
            _modelPopup.VerticalOffset = 0;

            Border surface = PopupSurface(322);
            StackPanel root = new StackPanel();

            Grid teamRow = new Grid();
            teamRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            teamRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _teamSwitch = MakeSwitch(false, delegate(bool on) { ToggleTeamAsync(on); });
            _teamSwitch.Root.Margin = new Thickness(0, 0, 10, 0);
            _teamSwitch.Root.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(_teamSwitch.Root, 0);
            teamRow.Children.Add(_teamSwitch.Root);

            StackPanel teamText = new StackPanel();
            TextBlock teamTitle = Label("智能体团队", 12.5, Palette.Text);
            teamTitle.FontWeight = FontWeights.SemiBold;
            teamTitle.TextWrapping = TextWrapping.NoWrap;
            teamText.Children.Add(teamTitle);
            _teamCaption = Label("共享任务板 · token 开销更高", 10, Palette.Faint);
            _teamCaption.Margin = new Thickness(0, 2, 0, 0);
            teamText.Children.Add(_teamCaption);
            teamText.Cursor = Cursors.Hand;
            teamText.MouseLeftButtonUp += delegate
            {
                if (_teamSwitch != null) ToggleTeamAsync(!_teamSwitch.IsOn);
            };
            Grid.SetColumn(teamText, 1);
            teamRow.Children.Add(teamText);
            root.Children.Add(teamRow);
            root.Children.Add(Divider(12, 10, 10, 10));

            Grid effortHead = new Grid();
            TextBlock effortTitle = Label("推理强度", 11, Palette.Faint);
            effortTitle.TextWrapping = TextWrapping.NoWrap;
            effortHead.Children.Add(effortTitle);
            _effortValue = Label("", 11, Palette.Accent);
            _effortValue.HorizontalAlignment = HorizontalAlignment.Right;
            _effortValue.TextWrapping = TextWrapping.NoWrap;
            effortHead.Children.Add(_effortValue);
            root.Children.Add(effortHead);

            _effortHost = new StackPanel();
            _effortHost.Margin = new Thickness(0, 7, 0, 0);
            root.Children.Add(_effortHost);

            root.Children.Add(Divider(10, 12, 10, 8));
            TextBlock modelTitle = Label("模型", 11, Palette.Faint);
            modelTitle.TextWrapping = TextWrapping.NoWrap;
            root.Children.Add(modelTitle);

            _modelError = Label("", 10.5, Palette.Amber);
            _modelError.TextWrapping = TextWrapping.Wrap;
            _modelError.Visibility = Visibility.Collapsed;
            _modelError.Margin = new Thickness(0, 4, 0, 0);
            root.Children.Add(_modelError);

            _modelList = new StackPanel();
            _modelScroll = new ScrollViewer();
            _modelScroll.MaxHeight = 206;
            _modelScroll.Margin = new Thickness(0, 5, 0, 0);
            _modelScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _modelScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _modelScroll.Content = _modelList;
            root.Children.Add(_modelScroll);

            surface.Child = root;
            _modelPopup.Child = surface;
            _modelPopup.Opened += delegate { RefreshModelsAsync(); };
        }

        private void BuildDetailPopup()
        {
            _detailPopup = new Popup();
            _detailPopup.PlacementTarget = _detailChip;
            _detailPopup.Placement = PlacementMode.Custom;
            _detailPopup.CustomPopupPlacementCallback = RightAlignedPopup;
            _detailPopup.StaysOpen = false;
            _detailPopup.AllowsTransparency = true;
            _detailPopup.PopupAnimation = PopupAnimation.Fade;

            Border surface = PopupSurface(322);
            StackPanel root = new StackPanel();

            Grid head = new Grid();
            TextBlock title = Label("细节挡位", 11, Palette.Faint);
            title.TextWrapping = TextWrapping.NoWrap;
            head.Children.Add(title);
            _detailValue = Label("精细 · 3/5", 11, Palette.Accent);
            _detailValue.HorizontalAlignment = HorizontalAlignment.Right;
            _detailValue.TextWrapping = TextWrapping.NoWrap;
            head.Children.Add(_detailValue);
            root.Children.Add(head);

            string[] names = new string[] { "草图", "标准", "精细", "高精", "极致" };
            _detailRail = MakeRail(5, names, 2, delegate(int index) { SetDetailLevel(index + 1, true); });
            _detailRail.Root.Margin = new Thickness(0, 7, 0, 0);
            root.Children.Add(_detailRail.Root);

            _detailDesc = Label("结构齐全，倒角与细分 1–2 级", 10.5, Palette.Faint);
            _detailDesc.Margin = new Thickness(0, 2, 0, 0);
            _detailDesc.TextWrapping = TextWrapping.Wrap;
            root.Children.Add(_detailDesc);

            root.Children.Add(Divider(12, 12, 10, 10));

            Grid processRow = new Grid();
            processRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            processRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _processSwitch = MakeSwitch(false, delegate(bool on) { SetModelingProcess(on); });
            _processSwitch.Root.Margin = new Thickness(0, 0, 10, 0);
            _processSwitch.Root.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(_processSwitch.Root, 0);
            processRow.Children.Add(_processSwitch.Root);

            StackPanel processText = new StackPanel();
            TextBlock processTitle = Label("建模过程", 12.5, Palette.Text);
            processTitle.FontWeight = FontWeights.SemiBold;
            processTitle.TextWrapping = TextWrapping.NoWrap;
            processText.Children.Add(processTitle);
            TextBlock processCaption = Label("开启后一步一步搭建，视口里能看到它长出来", 10, Palette.Faint);
            processCaption.Margin = new Thickness(0, 2, 0, 0);
            processText.Children.Add(processCaption);
            processText.Cursor = Cursors.Hand;
            processText.MouseLeftButtonUp += delegate
            {
                if (_processSwitch != null) SetModelingProcess(!_processSwitch.IsOn);
            };
            Grid.SetColumn(processText, 1);
            processRow.Children.Add(processText);
            root.Children.Add(processRow);

            surface.Child = root;
            _detailPopup.Child = surface;
        }

        private static Border Divider(double top, double bottom, double left, double right)
        {
            Border line = new Border();
            line.Height = 1;
            line.Margin = new Thickness(left, top, right, bottom);
            line.Background = BrushFrom(22, 255, 255, 255);
            return line;
        }

        private SwitchView MakeSwitch(bool on, Action<bool> changed)
        {
            SwitchView view = new SwitchView();
            Border track = new Border();
            track.Width = 36;
            track.Height = 20;
            track.CornerRadius = new CornerRadius(10);
            track.BorderThickness = new Thickness(1);
            track.Cursor = Cursors.Hand;
            Canvas canvas = new Canvas();
            canvas.Width = 36;
            canvas.Height = 20;
            System.Windows.Shapes.Ellipse knob = new System.Windows.Shapes.Ellipse();
            knob.Width = 14;
            knob.Height = 14;
            knob.Fill = Brushes.White;
            knob.Effect = new DropShadowEffect
            {
                BlurRadius = 3,
                ShadowDepth = 1,
                Direction = 270,
                Opacity = 0.35,
                Color = Colors.Black,
            };
            TranslateTransform shift = new TranslateTransform(0, 0);
            knob.RenderTransform = shift;
            Canvas.SetLeft(knob, 3);
            Canvas.SetTop(knob, 3);
            canvas.Children.Add(knob);
            track.Child = canvas;
            view.Root = track;
            view.Knob = knob;
            view.Shift = shift;
            view.Changed = changed;
            track.MouseLeftButtonUp += delegate
            {
                if (view.Changed != null) view.Changed(!view.IsOn);
            };
            view.Set(on, false);
            return view;
        }

        private RailView MakeRail(int count, string[] labels, int index, Action<int> changed)
        {
            RailView view = new RailView();
            view.Count = count;
            view.Changed = changed;

            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });

            Canvas track = new Canvas();
            track.Width = 288;
            track.Height = 30;
            track.Background = Brushes.Transparent;
            track.HorizontalAlignment = HorizontalAlignment.Left;
            root.Children.Add(track);

            Border bed = new Border();
            bed.Width = 288;
            bed.Height = 14;
            bed.CornerRadius = new CornerRadius(7);
            bed.Background = BrushFrom(22, 255, 255, 255);
            Canvas.SetLeft(bed, 0);
            Canvas.SetTop(bed, 8);
            track.Children.Add(bed);

            Border fill = new Border();
            fill.Width = 0;
            fill.Height = 14;
            fill.CornerRadius = new CornerRadius(7);
            LinearGradientBrush ramp = new LinearGradientBrush();
            ramp.StartPoint = new Point(0, 0);
            ramp.EndPoint = new Point(1, 0);
            ramp.GradientStops.Add(new GradientStop(Color.FromRgb(120, 170, 255), 0));
            ramp.GradientStops.Add(new GradientStop(Color.FromRgb(186, 130, 255), 1));
            fill.Background = ramp;
            fill.Opacity = 0.9;
            Canvas.SetLeft(fill, 0);
            Canvas.SetTop(fill, 8);
            track.Children.Add(fill);

            for (int i = 1; i < count; i++)
            {
                Border tick = new Border();
                tick.Width = 2;
                tick.Height = 2;
                tick.CornerRadius = new CornerRadius(1);
                tick.Background = BrushFrom(150, 255, 255, 255);
                double travel = 288 - 18;
                Canvas.SetLeft(tick, 8 + travel * i / (double)(count - 1));
                Canvas.SetTop(tick, 14);
                track.Children.Add(tick);
            }

            Border thumb = new Border();
            thumb.Width = 18;
            thumb.Height = 18;
            thumb.CornerRadius = new CornerRadius(9);
            thumb.Background = Brushes.White;
            thumb.Effect = new DropShadowEffect
            {
                BlurRadius = 7,
                ShadowDepth = 1,
                Direction = 270,
                Opacity = 0.45,
                Color = Colors.Black,
            };
            Canvas.SetLeft(thumb, 0);
            Canvas.SetTop(thumb, 6);
            track.Children.Add(thumb);

            view.Root = root;
            view.Track = track;
            view.Thumb = thumb;
            view.Fill = fill;

            UniformGrid labelRow = new UniformGrid();
            labelRow.Columns = Math.Max(1, count);
            labelRow.Height = 18;
            for (int i = 0; i < labels.Length; i++)
            {
                TextBlock label = new TextBlock();
                label.Text = labels[i];
                label.FontSize = 9.5;
                label.Foreground = Palette.Faint;
                label.TextAlignment = TextAlignment.Center;
                label.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
                view.Labels.Add(label);
                labelRow.Children.Add(label);
            }
            Grid.SetRow(labelRow, 1);
            root.Children.Add(labelRow);

            track.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!view.Interactable || view.Count <= 1) return;
                track.CaptureMouse();
                RailPick(view, e.GetPosition(track).X);
            };
            track.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!track.IsMouseCaptured || !view.Interactable) return;
                RailPick(view, e.GetPosition(track).X);
            };
            track.MouseLeftButtonUp += delegate
            {
                if (track.IsMouseCaptured) track.ReleaseMouseCapture();
            };
            view.SetIndex(index, false);
            return view;
        }

        private void RailPick(RailView view, double x)
        {
            if (view.Count <= 1) return;
            double travel = view.Track.Width - 18;
            double ratio = (x - 9) / travel;
            if (ratio < 0) ratio = 0;
            if (ratio > 1) ratio = 1;
            int next = (int)Math.Round(ratio * (view.Count - 1));
            if (next == view.Index) return;
            view.SetIndex(next, false);
            if (view.Changed != null) view.Changed(next);
        }

        private void ToggleModelPopup()
        {
            if (_modelPopup == null) return;
            if (_detailPopup != null) _detailPopup.IsOpen = false;
            _modelPopup.IsOpen = !_modelPopup.IsOpen;
        }

        private void ToggleDetailPopup()
        {
            if (_detailPopup == null) return;
            if (_modelPopup != null) _modelPopup.IsOpen = false;
            _detailPopup.IsOpen = !_detailPopup.IsOpen;
        }

        private void LoadPrefsAsync()
        {
            Task.Run(delegate
            {
                int level = _api.DetailLevel();
                bool process = _api.ModelingProcess();
                return new int[] { level, process ? 1 : 0 };
            }).ContinueWith(delegate(Task<int[]> task)
            {
                if (task.Status != TaskStatus.RanToCompletion) return;
                int level = task.Result[0];
                bool process = task.Result[1] != 0;
                if (_composer == null) return;
                _composer.Dispatcher.BeginInvoke(new Action(delegate
                {
                    _prefsLoaded = true;
                    SetDetailLevel(level, false);
                    SetModelingProcess(process, false);
                }));
            });
        }

        private void RefreshModelsAsync()
        {
            if (_catalogLoading) return;
            if (_sessionId == null)
            {
                if (_modelError != null)
                {
                    _modelError.Text = "还没有可用的会话";
                    _modelError.Visibility = Visibility.Visible;
                }
                return;
            }
            string session = _sessionId;
            _catalogLoading = true;
            Task.Run(delegate { return _api.Models(session); }).ContinueWith(delegate(Task<ModelCatalogInfo> task)
            {
                if (_composer == null) return;
                _catalogLoading = false;
                bool failed = task.Status != TaskStatus.RanToCompletion
                    || task.Result == null || !task.Result.Ok;
                if (failed)
                {
                    Diag.Write("catalog load failed: " + (task.Status == TaskStatus.RanToCompletion && task.Result != null ? task.Result.Error : task.Status.ToString()));
                    if (_catalogFailures < 2)
                    {
                        _catalogFailures++;
                        System.Threading.Timer retry = null;
                        retry = new System.Threading.Timer(delegate(object o)
                        {
                            retry.Dispose();
                            _composer.Dispatcher.BeginInvoke(new Action(delegate { RefreshModelsAsync(); }));
                        }, null, 800, System.Threading.Timeout.Infinite);
                        return;
                    }
                    _composer.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_modelError != null)
                        {
                            _modelError.Text = "读取模型列表失败";
                            _modelError.Visibility = Visibility.Visible;
                        }
                    }));
                    return;
                }
                _catalogFailures = 0;
                ModelCatalogInfo catalog = task.Result;
                _composer.Dispatcher.BeginInvoke(new Action(delegate { ApplyCatalog(catalog); }));
            });
        }

        private void ApplyCatalog(ModelCatalogInfo catalog)
        {
            _catalogLoading = false;
            _catalog = catalog;
            if (!catalog.Ok)
            {
                if (_modelError != null)
                {
                    _modelError.Text = "读取模型失败：" + catalog.Error;
                    _modelError.Visibility = Visibility.Visible;
                }
                return;
            }
            if (_modelError != null) _modelError.Visibility = Visibility.Collapsed;

            if (_teamSwitch != null)
            {
                _teamSwitch.Set(catalog.TeamEnabled, true);
                _teamSwitch.Root.Opacity = catalog.TeamAvailable ? 1.0 : 0.4;
                _teamSwitch.Root.IsEnabled = catalog.TeamAvailable;
                if (_teamCaption != null)
                {
                    _teamCaption.Text = catalog.TeamAvailable
                        ? "共享任务板 · token 开销更高"
                        : "当前版本未启用智能体团队";
                }
            }

            if (_provider.Length == 0 || _model.Length == 0)
            {
                _provider = catalog.Provider;
                _model = catalog.Model;
                _effort = catalog.ReasoningEffort;
            }
            NormalizeSelection();
            RebuildEffortRail();
            BuildModelList();
            UpdateChips();
        }

        private void NormalizeSelection()
        {
            if (_catalog == null) return;
            ModelInfo entry = _catalog.FindModel(_provider, _model);
            if (entry == null)
            {
                entry = _catalog.FirstModel();
                if (entry == null)
                {
                    _provider = "";
                    _model = "";
                    _effort = "";
                    return;
                }
                foreach (ModelGroupInfo group in _catalog.Groups)
                {
                    if (group.Models.Contains(entry))
                    {
                        _provider = group.Id;
                        _model = entry.Id;
                        break;
                    }
                }
            }
            if (_effort.Length == 0 || FindEffort(entry, _effort) == null)
            {
                if (entry.DefaultEffort.Length > 0 && FindEffort(entry, entry.DefaultEffort) != null)
                {
                    _effort = entry.DefaultEffort;
                }
                else if (entry.Efforts.Count > 0)
                {
                    _effort = entry.Efforts[0].Id;
                }
                else
                {
                    _effort = "";
                }
            }
        }

        private static ModelEffortInfo FindEffort(ModelInfo entry, string id)
        {
            if (entry == null || id == null || id.Length == 0) return null;
            foreach (ModelEffortInfo effort in entry.Efforts)
            {
                if (string.Equals(effort.Id, id, StringComparison.Ordinal)) return effort;
            }
            return null;
        }

        private ModelInfo SelectedModel()
        {
            if (_catalog == null) return null;
            return _catalog.FindModel(_provider, _model);
        }

        private void RebuildEffortRail()
        {
            if (_effortHost == null) return;
            _effortHost.Children.Clear();
            ModelInfo entry = SelectedModel();
            if (entry == null || entry.Efforts.Count == 0)
            {
                if (_effortValue != null) _effortValue.Text = "此模型无推理挡位";
                _effortRail = null;
                return;
            }
            string[] labels = new string[entry.Efforts.Count];
            int index = 0;
            for (int i = 0; i < entry.Efforts.Count; i++)
            {
                labels[i] = entry.Efforts[i].Name;
                if (string.Equals(entry.Efforts[i].Id, _effort, StringComparison.Ordinal)) index = i;
            }
            if (_effortValue != null) _effortValue.Text = labels[index];
            _effortRail = MakeRail(entry.Efforts.Count, labels, index,
                delegate(int next) { SelectEffort(next); });
            _effortHost.Children.Add(_effortRail.Root);
        }

        private void BuildModelList()
        {
            if (_modelList == null) return;
            _modelList.Children.Clear();
            if (_catalog == null)
            {
                _modelList.Children.Add(Label("正在读取…", 11, Palette.Faint));
                return;
            }
            bool any = false;
            foreach (ModelGroupInfo group in _catalog.Groups)
            {
                if (group.Models.Count == 0) continue;
                any = true;
                TextBlock header = Label(group.Name, 10, Palette.Faint);
                header.Margin = new Thickness(2, 7, 0, 3);
                header.TextWrapping = TextWrapping.NoWrap;
                _modelList.Children.Add(header);
                foreach (ModelInfo entry in group.Models)
                {
                    string providerId = group.Id;
                    string modelId = entry.Id;
                    bool selected = providerId == _provider && modelId == _model;
                    Border row = new Border();
                    row.CornerRadius = new CornerRadius(9);
                    row.Padding = new Thickness(8, 6, 8, 6);
                    row.Margin = new Thickness(0, 1, 0, 1);
                    row.Background = selected ? BrushFrom(30, 125, 151, 255) : Brushes.Transparent;
                    row.Cursor = Cursors.Hand;
                    Grid content = new Grid();
                    content.ColumnDefinitions.Add(new ColumnDefinition
                    {
                        Width = new GridLength(1, GridUnitType.Star),
                    });
                    content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    TextBlock name = Label(entry.Name, 12, selected ? Palette.Text : Palette.Dim);
                    name.TextWrapping = TextWrapping.NoWrap;
                    name.TextTrimming = TextTrimming.CharacterEllipsis;
                    content.Children.Add(name);
                    if (selected)
                    {
                        TextBlock check = Label("✓", 11, Palette.Accent);
                        check.Margin = new Thickness(8, 0, 0, 0);
                        check.TextWrapping = TextWrapping.NoWrap;
                        Grid.SetColumn(check, 1);
                        content.Children.Add(check);
                    }
                    row.Child = content;
                    row.MouseEnter += delegate { if (!selected) row.Background = BrushFrom(14, 255, 255, 255); };
                    row.MouseLeave += delegate { if (!selected) row.Background = Brushes.Transparent; };
                    row.MouseLeftButtonUp += delegate
                    {
                        SelectModelAsync(providerId, modelId);
                    };
                    _modelList.Children.Add(row);
                }
            }
            if (!any)
            {
                TextBlock empty = Label("暂无可用模型", 11, Palette.Faint);
                empty.Margin = new Thickness(2, 8, 0, 0);
                _modelList.Children.Add(empty);
            }
        }

        private void SelectModelAsync(string provider, string model)
        {
            if (_sessionId == null) return;
            ModelInfo entry = _catalog != null ? _catalog.FindModel(provider, model) : null;
            string effort = "";
            if (entry != null)
            {
                if (entry.DefaultEffort.Length > 0 && FindEffort(entry, entry.DefaultEffort) != null)
                {
                    effort = entry.DefaultEffort;
                }
                else if (entry.Efforts.Count > 0)
                {
                    effort = entry.Efforts[0].Id;
                }
            }
            _provider = provider;
            _model = model;
            _effort = effort;
            NormalizeSelection();
            RebuildEffortRail();
            BuildModelList();
            UpdateChips();
            PostSelection();
        }

        private void SelectEffort(int index)
        {
            ModelInfo entry = SelectedModel();
            if (entry == null || index < 0 || index >= entry.Efforts.Count) return;
            _effort = entry.Efforts[index].Id;
            if (_effortValue != null) _effortValue.Text = entry.Efforts[index].Name;
            UpdateChips();
            PostSelection();
        }

        private void PostSelection()
        {
            if (_sessionId == null || _provider.Length == 0 || _model.Length == 0) return;
            string session = _sessionId;
            string provider = _provider;
            string model = _model;
            string effort = _effort;
            _modelBusy = true;
            if (_composerStatus != null) _composerStatus.Text = "切换中…";
            Task.Run(delegate { return _api.SelectModel(session, provider, model, effort); })
                .ContinueWith(delegate(Task<string> task)
                {
                    if (_composer == null) return;
                    string error = task.Status == TaskStatus.RanToCompletion ? task.Result : "切换失败";
                    _composer.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _modelBusy = false;
                        if (error.Length > 0)
                        {
                            if (_composerStatus != null) _composerStatus.Text = "切换失败";
                            RefreshModelsAsync();
                        }
                        else
                        {
                            if (_composerStatus != null) _composerStatus.Text = "";
                        }
                    }));
                });
        }

        private void ToggleTeamAsync(bool on)
        {
            if (_sessionId == null || _teamSwitch == null) return;
            if (_catalog != null && !_catalog.TeamAvailable)
            {
                if (_composerStatus != null) _composerStatus.Text = "此版本未启用智能体团队";
                return;
            }
            string session = _sessionId;
            _teamSwitch.Root.Opacity = 0.55;
            Task.Run(delegate { return _api.SetTeam(session, on); }).ContinueWith(delegate(Task<string> task)
            {
                if (_composer == null) return;
                string error = task.Status == TaskStatus.RanToCompletion ? task.Result : "切换失败";
                _composer.Dispatcher.BeginInvoke(new Action(delegate
                {
                    _teamSwitch.Root.Opacity = 1.0;
                    if (error.Length == 0)
                    {
                        _teamSwitch.Set(on, true);
                        if (_catalog != null) _catalog.TeamEnabled = on;
                        if (_composerStatus != null) _composerStatus.Text = "";
                    }
                    else
                    {
                        if (_composerStatus != null) _composerStatus.Text = "团队开关失败";
                    }
                }));
            });
        }

        private void SetDetailLevel(int level, bool save)
        {
            _detailLevel = Math.Min(Math.Max(level, 1), 5);
            if (_detailRail != null) _detailRail.SetIndex(_detailLevel - 1, true);
            if (_detailValue != null)
            {
                _detailValue.Text = DetailName(_detailLevel) + " · " + _detailLevel + "/5";
            }
            if (_detailDesc != null) _detailDesc.Text = DetailDescription(_detailLevel);
            UpdateChips();
            if (save) SavePrefsAsync();
        }

        private void SetModelingProcess(bool on, bool save = true)
        {
            _modelingProcess = on;
            if (_processSwitch != null) _processSwitch.Set(on, true);
            if (save) SavePrefsAsync();
        }

        private void SavePrefsAsync()
        {
            int detail = _detailLevel;
            bool process = _modelingProcess;
            Task.Run(delegate { _api.SavePrefs(detail, process); });
        }

        private static string DetailName(int level)
        {
            switch (level)
            {
                case 1: return "草图";
                case 2: return "标准";
                case 4: return "高精";
                case 5: return "极致";
                default: return "精细";
            }
        }

        private static string DetailDescription(int level)
        {
            switch (level)
            {
                case 1: return "只搭大形，低面数，不做材质";
                case 2: return "基础形体加必要倒角";
                case 4: return "细节件到位，材质区分，检查法线";
                case 5: return "高模细节、程序化材质、整理场景";
                default: return "结构齐全，倒角与细分 1–2 级";
            }
        }

        private void UpdateChips()
        {
            if (_modelChipLabel == null) return;
            ModelInfo entry = SelectedModel();
            string modelName = entry != null ? entry.Name : (_model.Length > 0 ? _model : "选择模型");
            ModelEffortInfo effort = entry != null ? FindEffort(entry, _effort) : null;
            _modelChipLabel.Inlines.Clear();
            _modelChipLabel.Inlines.Add(new Run(modelName));
            if (effort != null)
            {
                Run tag = new Run(" · " + effort.Name);
                tag.Foreground = Palette.Accent;
                _modelChipLabel.Inlines.Add(tag);
            }
            if (_detailChipLabel != null)
            {
                _detailChipLabel.Text = "细节 " + DetailName(_detailLevel);
            }
        }

        private static Brush BrushFrom(byte a, byte r, byte g, byte b)
        {
            return new SolidColorBrush(Color.FromArgb(a, r, g, b));
        }

        private static Border Pill(string text, Brush color, bool accent)
        {
            var border = new Border();
            border.CornerRadius = new CornerRadius(999);
            border.Height = 28;
            border.Padding = new Thickness(11, 0, 11, 0);
            border.Margin = new Thickness(0, 0, 8, 0);
            border.Background = accent ? BrushFrom(41, 125, 151, 255) : BrushFrom(14, 255, 255, 255);
            border.BorderBrush = accent ? BrushFrom(82, 125, 151, 255) : BrushFrom(26, 255, 255, 255);
            border.BorderThickness = new Thickness(1);
            var label = Label(text, 11.5, accent ? BrushFrom(255, 223, 229, 255) : color);
            label.VerticalAlignment = VerticalAlignment.Center;
            border.Child = label;
            return border;
        }

        private void PlayIntro()
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = ease,
            };
            _panel.BeginAnimation(UIElement.OpacityProperty, fade);
            if (_panelShift != null)
            {
                _panelShift.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(240))
                    {
                        EasingFunction = ease,
                    });
            }

            var composerFade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
            {
                BeginTime = TimeSpan.FromMilliseconds(60),
                EasingFunction = ease,
            };
            _composer.BeginAnimation(UIElement.OpacityProperty, composerFade);
            if (_composerShift != null)
            {
                _composerShift.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(240))
                    {
                        BeginTime = TimeSpan.FromMilliseconds(60),
                        EasingFunction = ease,
                    });
            }
        }

        private void PlayOutAndShutdown()
        {
            if (_exiting)
            {
                Shutdown();
                return;
            }
            _exiting = true;
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var fade = new DoubleAnimation(_panel.Opacity, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = ease,
            };
            fade.Completed += delegate { Shutdown(); };
            _panel.BeginAnimation(UIElement.OpacityProperty, fade);
            _composer.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(_composer.Opacity, 0, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = ease,
                });
        }

        private void SummonComposer()
        {
            if (_hidden)
            {
                _hidden = false;
                _panel.Show();
                _composer.Show();
            }
            Follow();
            try
            {
                Win32.Foreground(new WindowInteropHelper(_composer).Handle);
            }
            catch
            {
                // Focus is best effort.
            }
            _panel.Dispatcher.BeginInvoke(new Action(delegate
            {
                try
                {
                    _composer.Activate();
                    _input.Focus();
                    Keyboard.Focus(_input);
                }
                catch
                {
                    // Focus is best effort.
                }
            }), DispatcherPriority.Input);
            Diag.Write("summon");
        }

        private void UpdateProgress()
        {
            if (_progressLine == null || _progressShift == null) return;
            if (_pendingCount > 0)
            {
                if (_progressRunning) return;
                _progressRunning = true;
                _progressLine.Visibility = Visibility.Visible;
                var run = new DoubleAnimation(-180, 430, TimeSpan.FromMilliseconds(1150))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                _progressShift.BeginAnimation(TranslateTransform.XProperty, run);
            }
            else
            {
                _progressRunning = false;
                _progressShift.BeginAnimation(TranslateTransform.XProperty, null);
                _progressLine.Visibility = Visibility.Collapsed;
            }
        }

        private void SetMode(bool chat)
        {
            _chatMode = chat;
            _scroll.Content = chat ? (UIElement)_chat : _trace;
            _chatTab.Foreground = chat ? Palette.Text : Palette.Dim;
            _traceTab.Foreground = chat ? Palette.Dim : Palette.Text;
            _chatTab.Background = chat ? Palette.TabActive : Brushes.Transparent;
            _traceTab.Background = chat ? Brushes.Transparent : Palette.TabActive;
            _scroll.ScrollToEnd();
        }

        // ------------------------------------------------------------ events

        private void AppendEvent(HudEvent hudEvent)
        {
            _events.Add(hudEvent);
            if (_events.Count > 400) _events.RemoveAt(0);

            FrameworkElement chatNode = BuildChatNode(hudEvent);
            if (hudEvent.Type == "tool/call"
                && !hudEvent.Name.StartsWith("blender_", StringComparison.Ordinal))
            {
                chatNode = null;
            }
            if (hudEvent.Type == "tool/result")
            {
                ApplyToolResult(hudEvent);
            }
            if (chatNode != null)
            {
                _chat.Children.Add(chatNode);
                while (_chat.Children.Count > 260) _chat.Children.RemoveAt(0);
            }
            _trace.Children.Add(BuildTraceNode(hudEvent));
            while (_trace.Children.Count > 400) _trace.Children.RemoveAt(0);
        }

        private static string StripInlineMarkdown(string text)
        {
            text = Regex.Replace(text, @"!\[([^\]]*)\]\(([^)]+)\)", "[图] $1");
            text = Regex.Replace(text, @"\[([^\]]+)\]\(([^)]+)\)", "$1");
            text = text.Replace("__", "");
            text = text.Replace("`", "");
            return text;
        }

        private static bool IsTableSeparator(string line)
        {
            if (line.IndexOf('|') < 0 || line.IndexOf('-') < 0) return false;
            return Regex.IsMatch(line, @"^\s*\|?[\s:\-|]+\|?\s*$");
        }

        private static void AppendParagraph(StackPanel host, System.Collections.Generic.List<string> lines)
        {
            while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0)
                lines.RemoveAt(lines.Count - 1);
            if (lines.Count == 0) return;

            var block = new TextBlock();
            block.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
            block.FontSize = 12.8;
            block.Foreground = Palette.Text;
            block.TextWrapping = TextWrapping.Wrap;
            block.LineHeight = 21.5;
            block.Margin = new Thickness(2, 8, 2, 8);

            bool first = true;
            foreach (string raw in lines)
            {
                string line = raw.TrimEnd();
                bool heading = line.TrimStart().StartsWith("#");
                if (heading) line = line.TrimStart().TrimStart('#').TrimStart();
                if (line.TrimStart().StartsWith("- ") || line.TrimStart().StartsWith("* "))
                    line = "• " + line.TrimStart().Substring(2);
                if (line.TrimStart().StartsWith("|"))
                    line = line.Replace("|", "  ").Trim();
                line = StripInlineMarkdown(line);

                if (!first) block.Inlines.Add(new LineBreak());
                first = false;

                string[] pieces = line.Split(new string[] { "**" }, StringSplitOptions.None);
                for (int i = 0; i < pieces.Length; i++)
                {
                    if (pieces[i].Length == 0) continue;
                    var run = new Run(pieces[i]);
                    if (heading || i % 2 == 1) run.FontWeight = FontWeights.SemiBold;
                    block.Inlines.Add(run);
                }
            }
            host.Children.Add(block);
        }

        private static void AppendCode(StackPanel host, System.Collections.Generic.List<string> code)
        {
            if (code.Count == 0) return;
            var card = new Border();
            card.CornerRadius = new CornerRadius(10);
            card.Background = BrushFrom(82, 0, 0, 0);
            card.BorderBrush = BrushFrom(20, 255, 255, 255);
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(11, 8, 11, 8);
            card.Margin = new Thickness(2, 4, 2, 8);

            var builder = new StringBuilder();
            int limit = Math.Min(code.Count, 12);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0) builder.Append("\n");
                builder.Append(code[i]);
            }
            if (code.Count > limit) builder.Append("\n…");

            var text = Label(builder.ToString(), 11.2, Palette.CodeText);
            text.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            text.LineHeight = 18.5;
            card.Child = text;
            host.Children.Add(card);
        }

        private FrameworkElement BuildAssistantContent(string text)
        {
            var stack = new StackPanel();
            var paragraph = new System.Collections.Generic.List<string>();
            var code = new System.Collections.Generic.List<string>();
            bool inCode = false;

            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            foreach (string raw in lines)
            {
                string line = raw;
                if (line.TrimStart().StartsWith("```"))
                {
                    AppendParagraph(stack, paragraph);
                    paragraph.Clear();
                    if (inCode)
                    {
                        AppendCode(stack, code);
                        code.Clear();
                    }
                    inCode = !inCode;
                    continue;
                }
                if (inCode) code.Add(line);
                else if (!IsTableSeparator(line))
                {
                    Match image = Regex.Match(line, @"^\s*!\[([^\]]*)\]\(([^)]+)\)\s*$");
                    if (image.Success)
                    {
                        AppendParagraph(stack, paragraph);
                        paragraph.Clear();
                        AppendImage(stack, image.Groups[2].Value, image.Groups[1].Value);
                    }
                    else
                    {
                        paragraph.Add(line);
                    }
                }
            }
            AppendParagraph(stack, paragraph);
            AppendCode(stack, code);
            return stack;
        }

        private FrameworkElement BuildChatNode(HudEvent hudEvent)
        {
            if (hudEvent.Type == "user/message" && hudEvent.Text.Length > 0)
            {
                var bubble = new Border();
                bubble.CornerRadius = new CornerRadius(14, 14, 4, 14);
                var gradient = new LinearGradientBrush();
                gradient.StartPoint = new Point(0, 0);
                gradient.EndPoint = new Point(0, 1);
                gradient.GradientStops.Add(new GradientStop(
                    Color.FromArgb(61, 125, 151, 255), 0));
                gradient.GradientStops.Add(new GradientStop(
                    Color.FromArgb(36, 125, 151, 255), 1));
                bubble.Background = gradient;
                bubble.BorderBrush = BrushFrom(82, 125, 151, 255);
                bubble.BorderThickness = new Thickness(1);
                bubble.Padding = new Thickness(11, 8, 11, 8);
                bubble.Margin = new Thickness(44, 6, 0, 6);
                bubble.HorizontalAlignment = HorizontalAlignment.Right;
                bubble.MaxWidth = 330;
                var body = Label(StripInlineMarkdown(hudEvent.Text), 12.8, Palette.Text);
                body.LineHeight = 21.5;
                bubble.Child = body;
                return bubble;
            }
            if (hudEvent.Type == "assistant/message" && hudEvent.Text.Length > 0)
            {
                return BuildAssistantContent(hudEvent.Text);
            }
            if (hudEvent.Type == "tool/call")
            {
                var card = new Border();
                card.CornerRadius = new CornerRadius(12);
                card.Background = Palette.CardFill;
                card.BorderBrush = Palette.CardStroke;
                card.BorderThickness = new Thickness(1);
                card.Margin = new Thickness(0, 6, 0, 6);

                var view = new ToolCardView();
                view.Root = card;
                view.Name = hudEvent.Name;
                view.CallTimeMs = hudEvent.TimeMs;

                var stack = new StackPanel();
                view.Body = stack;

                Grid head = new Grid();
                head.Margin = new Thickness(9, 8, 10, 8);
                head.Cursor = Cursors.Hand;
                head.ToolTip = "点击展开 / 收起参数";
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                head.ColumnDefinitions.Add(new ColumnDefinition());
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });

                Border chip = new Border();
                chip.Width = 26;
                chip.Height = 26;
                chip.CornerRadius = new CornerRadius(8);
                chip.Background = BrushFrom(41, 125, 151, 255);
                var glyph = Label("\u203A_", 10.5, Palette.Accent);
                glyph.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                glyph.HorizontalAlignment = HorizontalAlignment.Center;
                glyph.VerticalAlignment = VerticalAlignment.Center;
                chip.Child = glyph;
                Grid.SetColumn(chip, 0);
                head.Children.Add(chip);

                var nameStack = new StackPanel();
                nameStack.VerticalAlignment = VerticalAlignment.Center;
                var name = Label(hudEvent.Name.Length > 0 ? hudEvent.Name : "tool", 12.5, Palette.Text);
                nameStack.Children.Add(name);
                string summary = hudEvent.Arguments.Replace("\n", " ").Trim();
                if (summary.Length > 52) summary = summary.Substring(0, 52) + "…";
                if (summary.Length > 0)
                {
                    var sub = Label(summary, 11, Palette.Faint);
                    sub.Margin = new Thickness(0, 1, 0, 0);
                    nameStack.Children.Add(sub);
                }
                Grid.SetColumn(nameStack, 2);
                head.Children.Add(nameStack);

                view.Meta = Label("调用", 11, Palette.Dim);
                view.Meta.VerticalAlignment = VerticalAlignment.Center;
                view.Meta.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(view.Meta, 3);
                head.Children.Add(view.Meta);

                view.Chevron = Label("\u25B8", 9, Palette.Dim);
                view.Chevron.HorizontalAlignment = HorizontalAlignment.Right;
                view.Chevron.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(view.Chevron, 4);
                head.Children.Add(view.Chevron);

                stack.Children.Add(head);

                if (hudEvent.Arguments.Length > 0)
                {
                    var codeHost = new Border();
                    codeHost.BorderThickness = new Thickness(0, 1, 0, 0);
                    codeHost.BorderBrush = Palette.CardStroke;
                    codeHost.Background = BrushFrom(82, 0, 0, 0);
                    codeHost.Padding = new Thickness(12, 10, 12, 10);
                    string code = hudEvent.Arguments.Trim();
                    if (code.Length > 280) code = code.Substring(0, 280) + "…";
                    var codeText = Label(code, 11.5, Palette.CodeText);
                    codeText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    codeText.LineHeight = 19.5;
                    codeHost.Child = codeText;

                    view.CodeHost = codeHost;
                    view.Expanded = hudEvent.Arguments.Length <= 24;
                    codeHost.Visibility = view.Expanded ? Visibility.Visible : Visibility.Collapsed;
                    view.Chevron.Text = view.Expanded ? "\u25BE" : "\u25B8";
                    stack.Children.Add(codeHost);

                    head.MouseLeftButtonUp += delegate
                    {
                        view.Expanded = !view.Expanded;
                        codeHost.Visibility = view.Expanded ? Visibility.Visible : Visibility.Collapsed;
                        view.Chevron.Text = view.Expanded ? "\u25BE" : "\u25B8";
                    };
                }

                if (hudEvent.CallId.Length > 0)
                    _toolCards[hudEvent.CallId] = view;

                if (hudEvent.Name.StartsWith("blender_", StringComparison.Ordinal))
                {
                    _pendingCount++;
                    UpdateProgress();
                }

                card.Child = stack;
                return card;
            }
            return null;
        }

        private void ApplyToolResult(HudEvent hudEvent)
        {
            ToolCardView view;
            if (hudEvent.CallId.Length == 0 || !_toolCards.TryGetValue(hudEvent.CallId, out view))
                return;

            _pendingCount = Math.Max(0, _pendingCount - 1);
            UpdateProgress();

            double seconds = 0;
            if (view.CallTimeMs > 0 && hudEvent.TimeMs > view.CallTimeMs)
                seconds = (hudEvent.TimeMs - view.CallTimeMs) / 1000.0;

            view.Meta.Text = hudEvent.IsError
                ? "● 失败"
                : (seconds > 0 ? "● " + seconds.ToString("0.0") + "s" : "● 完成");
            view.Meta.Foreground = hudEvent.IsError ? Palette.Amber : Palette.Green;
            view.Meta.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.25, 1,
                TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

            if (hudEvent.IsError && hudEvent.Text.Length > 0)
            {
                var error = Label(hudEvent.Text.Replace("\r", " ").Replace("\n", " ").Trim(), 11, Palette.Amber);
                error.Margin = new Thickness(11, 0, 11, 8);
                error.MaxHeight = 52;
                error.TextTrimming = TextTrimming.CharacterEllipsis;
                view.Body.Children.Add(error);
            }

            string[] images = ExtractImagePaths(hudEvent.Text);
            if (!hudEvent.IsError && images.Length == 0 && hudEvent.Text.Trim().Length > 0)
            {
                string output = hudEvent.Text.Replace("\r", " ").Replace("\n", " ").Trim();
                if (output.Length > 180) output = output.Substring(0, 180) + "…";
                if (output.Length > 0 && output.IndexOf("没有返回值", StringComparison.Ordinal) < 0)
                {
                    var line = Label(output, 10.5, Palette.Faint);
                    line.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    line.Margin = new Thickness(11, 0, 11, 8);
                    line.MaxHeight = 38;
                    line.TextTrimming = TextTrimming.CharacterEllipsis;
                    view.Body.Children.Add(line);
                }
            }

            int added = 0;
            foreach (string image in images)
            {
                if (added >= 2) break;
                FrameworkElement thumb = BuildThumbnail(image, 180);
                if (thumb != null)
                {
                    view.Body.Children.Add(thumb);
                    added++;
                }
            }
        }

        private static string[] ExtractImagePaths(string text)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(text)) return found.ToArray();

            foreach (Match match in Regex.Matches(text, @"<path>([^<]+)</path>"))
                AddImagePath(found, match.Groups[1].Value);
            foreach (Match match in Regex.Matches(text, @"[A-Za-z]:\\[^\r\n\[\]]+?\.(?:png|jpe?g|webp|bmp)", RegexOptions.IgnoreCase))
                AddImagePath(found, match.Value);

            return found.ToArray();
        }

        private static void AddImagePath(List<string> list, string value)
        {
            string path = (value ?? "").Trim().Trim('"');
            if (path.Length == 0) return;
            if (!File.Exists(path)) return;
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension != ".png" && extension != ".jpg" && extension != ".jpeg"
                && extension != ".webp" && extension != ".bmp") return;
            foreach (string existing in list)
                if (string.Equals(existing, path, StringComparison.OrdinalIgnoreCase)) return;
            list.Add(path);
        }

        private FrameworkElement BuildThumbnail(string path, double maxHeight)
        {
            if (!_shownImages.Add(path)) return null;
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 720;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();

                var image = new Image();
                image.Source = bitmap;
                image.Stretch = Stretch.Uniform;
                image.MaxHeight = maxHeight;
                image.HorizontalAlignment = HorizontalAlignment.Left;

                var frame = new Border();
                frame.CornerRadius = new CornerRadius(10);
                frame.Background = BrushFrom(255, 8, 9, 12);
                frame.BorderBrush = BrushFrom(26, 255, 255, 255);
                frame.BorderThickness = new Thickness(1);
                frame.Margin = new Thickness(2, 8, 8, 10);
                frame.Child = image;
                frame.Cursor = Cursors.Hand;
                frame.ToolTip = path;
                frame.HorizontalAlignment = HorizontalAlignment.Left;
                frame.MouseLeftButtonUp += delegate { OpenPath(path); };
                return frame;
            }
            catch
            {
                return null;
            }
        }

        private void AppendImage(StackPanel host, string path, string alt)
        {
            string clean = (path ?? "").Trim().Trim('"');
            bool seen = _shownImages.Contains(clean);
            FrameworkElement thumb = File.Exists(clean) ? BuildThumbnail(clean, 190) : null;
            if (thumb != null)
            {
                host.Children.Add(thumb);
                return;
            }
            if (seen) return;
            var text = Label("[图] " + alt, 11.5, Palette.Faint);
            text.Margin = new Thickness(2, 4, 2, 8);
            host.Children.Add(text);
        }

        private static void OpenPath(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
                // Ignore a missing default application.
            }
        }

        private FrameworkElement BuildTraceNode(HudEvent hudEvent)
        {
            Grid row = new Grid();
            row.Margin = new Thickness(0, 7, 0, 7);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            row.ColumnDefinitions.Add(new ColumnDefinition());

            string time = "";
            if (hudEvent.TimeMs > 0)
            {
                try
                {
                    time = DateTimeOffset.FromUnixTimeMilliseconds((long)hudEvent.TimeMs)
                        .ToLocalTime().ToString("HH:mm:ss");
                }
                catch { }
            }
            var timeLabel = Label(time, 10, Palette.Faint);
            timeLabel.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            timeLabel.VerticalAlignment = VerticalAlignment.Top;
            timeLabel.Margin = new Thickness(0, 3, 0, 0);
            Grid.SetColumn(timeLabel, 0);
            row.Children.Add(timeLabel);

            Grid dotColumn = new Grid();
            var line = new System.Windows.Shapes.Rectangle();
            line.Width = 1;
            line.Fill = BrushFrom(20, 255, 255, 255);
            line.HorizontalAlignment = HorizontalAlignment.Center;
            line.VerticalAlignment = VerticalAlignment.Stretch;
            line.Margin = new Thickness(0, -5, 0, -5);
            dotColumn.Children.Add(line);

            var dot = new System.Windows.Shapes.Ellipse();
            dot.Width = 7;
            dot.Height = 7;
            dot.Fill = DotColor(hudEvent);
            dot.VerticalAlignment = VerticalAlignment.Top;
            dot.Margin = new Thickness(0, 4, 0, 0);
            dotColumn.Children.Add(dot);
            Grid.SetColumn(dotColumn, 1);
            row.Children.Add(dotColumn);

            StackPanel body = new StackPanel();
            var title = Label(TraceTitle(hudEvent), 12.5, Palette.Text);
            body.Children.Add(title);
            string traceMeta = TraceMeta(hudEvent);
            if (traceMeta.Length > 0)
            {
                var sub = Label(traceMeta, 11, Palette.Faint);
                sub.Margin = new Thickness(0, 2, 0, 0);
                sub.LineHeight = 17.5;
                body.Children.Add(sub);
            }
            Grid.SetColumn(body, 2);
            row.Children.Add(body);
            return row;
        }

        private static Brush DotColor(HudEvent hudEvent)
        {
            if (hudEvent.IsError) return Palette.Amber;
            if (hudEvent.Type == "tool/call") return Palette.Accent;
            if (hudEvent.Type == "tool/result") return hudEvent.IsError ? Palette.Amber : Palette.Green;
            if (hudEvent.Type == "assistant/message") return Palette.Accent;
            return Palette.Faint;
        }

        private static string TraceTitle(HudEvent hudEvent)
        {
            switch (hudEvent.Type)
            {
                case "user/message": return "用户输入";
                case "assistant/message": return "助手回复";
                case "tool/call": return "调用 " + (hudEvent.Name.Length > 0 ? hudEvent.Name : "tool");
                case "tool/result": return hudEvent.IsError ? "工具失败" : "工具结果";
                case "turn/start": return "回合开始";
                case "turn/end": return "回合结束" + (hudEvent.Reason.Length > 0 ? " · " + hudEvent.Reason : "");
                case "step/start": return "步骤开始";
                default: return hudEvent.Type;
            }
        }

        private static string TraceMeta(HudEvent hudEvent)
        {
            string text = hudEvent.Text.Length > 0 ? hudEvent.Text : hudEvent.Arguments;
            text = text.Replace("\n", " ").Trim();
            if (text.Length > 90) text = text.Substring(0, 90) + "…";
            return text;
        }

        // ------------------------------------------------------------- live

        public void ApplyAcrylic()
        {
            try
            {
                if (_panelFrame != null)
                    _panelFrame.Background = new SolidColorBrush(Color.FromArgb(150, 19, 20, 24));
                if (_composerFrame != null)
                    _composerFrame.Background = new SolidColorBrush(Color.FromArgb(140, 19, 20, 24));
                EnableAcrylic(_panel);
                EnableAcrylic(_composer);
                Diag.Write("acrylic enabled");
            }
            catch (Exception ex)
            {
                Diag.Write("acrylic failed: " + ex);
            }
        }

        private static void EnableAcrylic(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var accent = new AccentPolicy();
            accent.AccentState = 4;
            accent.AccentFlags = 2;
            accent.GradientColor = unchecked((int)0xCC181312);
            int size = Marshal.SizeOf(typeof(AccentPolicy));
            IntPtr pointer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, pointer, false);
                var data = new WindowCompositionAttributeData();
                data.Attribute = 19;
                data.Data = pointer;
                data.SizeOfData = size;
                Win32.SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }
        }

        public void SetSession(string id)
        {
            if (!string.IsNullOrEmpty(id)) _sessionId = id;
        }

        public void SetHold(bool hold, string readyFile)
        {
            _holdForTransition = hold;
            _readyFile = readyFile;
            if (!hold || string.IsNullOrEmpty(readyFile)) return;
            try { if (File.Exists(readyFile)) File.Delete(readyFile); }
            catch { }
            _readyTimer = new DispatcherTimer();
            _readyTimer.Interval = TimeSpan.FromMilliseconds(120);
            _readyTimer.Tick += delegate
            {
                if (!File.Exists(_readyFile)) return;
                try { File.Delete(_readyFile); } catch { }
                _readyTimer.Stop();
                _holdForTransition = false;
                var release = new DispatcherTimer();
                release.Interval = TimeSpan.FromMilliseconds(80);
                release.Tick += delegate
                {
                    release.Stop();
                    PlayIntro();
                    Diag.Write("transition released");
                };
                release.Start();
            };
            _readyTimer.Start();
            Diag.Write("hold for transition: " + readyFile);
        }

        public void Bind(IntPtr target)
        {
            Diag.Write("bind start target=" + target);
            _target = target;
            SetOwner(_panel);
            SetOwner(_composer);
            try
            {
                uint dpi = Win32.GetDpiForWindow(new WindowInteropHelper(_panel).Handle);
                _scale = dpi > 0 ? dpi / 96.0 : 1.0;
                Diag.Write("dpi=" + dpi + " scale=" + _scale);
                PresentationSource source = PresentationSource.FromVisual(_panel);
                if (source != null && source.CompositionTarget != null)
                {
                    Diag.Write("wpf scale=" + source.CompositionTarget.TransformToDevice.M11);
                }
            }
            catch
            {
                _scale = 1.0;
            }
            try
            {
                IntPtr panelHandle = new WindowInteropHelper(_panel).Handle;
                _panelSource = HwndSource.FromHwnd(panelHandle);
                if (_panelSource != null) _panelSource.AddHook(WndProc);
                _hotkeyRegistered = Win32.RegisterHotKey(
                    panelHandle,
                    Win32.HOTKEY_TOGGLE,
                    Win32.MOD_CONTROL | Win32.MOD_ALT,
                    Win32.VK_B);
                bool summon = Win32.RegisterHotKey(
                    panelHandle,
                    Win32.HOTKEY_SUMMON,
                    Win32.MOD_CONTROL | Win32.MOD_ALT,
                    Win32.VK_SPACE);
                Diag.Write("hotkey registered=" + _hotkeyRegistered + " summon=" + summon);
            }
            catch (Exception ex)
            {
                Diag.Write("hotkey failed: " + ex);
            }
            _follow = new DispatcherTimer();
            _follow.Interval = TimeSpan.FromMilliseconds(90);
            _follow.Tick += delegate { Follow(); };
            _follow.Start();
            Follow();
            Diag.Write("bind done");
        }

        private void SetOwner(Window window)
        {
            try
            {
                WindowInteropHelper helper = new WindowInteropHelper(window);
                helper.EnsureHandle();
                IntPtr result = Win32.SetWindowLongPtr(helper.Handle, Win32.GWLP_HWNDPARENT, _target);
                Diag.Write(string.Format("setowner hwnd={0} target={1} prev={2}", helper.Handle, _target, result));
            }
            catch (Exception ex)
            {
                Diag.Write("setowner failed: " + ex);
            }
        }

        private void Follow()
        {
            if (_closed) return;
            if (_target == IntPtr.Zero || !Win32.IsWindow(_target))
            {
                Shutdown();
                return;
            }
            if (_hidden) return;
            if (Win32.IsIconic(_target))
            {
                if (_panel.IsVisible) _panel.Hide();
                if (_composer.IsVisible) _composer.Hide();
                return;
            }
            ClientBox box = Geometry.ClientOnScreen(_target);
            if (!_loggedFirstFollow)
            {
                _loggedFirstFollow = true;
                Diag.Write(string.Format("follow box={0},{1} {2}x{3} scale={4}",
                    box.X, box.Y, box.Width, box.Height, _scale));
            }
            if (!_loggedScale)
            {
                PresentationSource source = PresentationSource.FromVisual(_panel);
                if (source != null && source.CompositionTarget != null)
                {
                    _loggedScale = true;
                    Diag.Write("wpf follow scale=" + source.CompositionTarget.TransformToDevice.M11);
                }
            }
            // ClientOnScreen() reports physical pixels; WPF window geometry is in DIPs. Work in
            // DIPs so the 400-DIP panel and 124-DIP composer keep their designed size on a 125%
            // display, and so the composer does not land below the screen.
            double scale = _scale > 0 ? _scale : 1.0;
            double baseX = box.X / scale;
            double baseY = box.Y / scale;
            double boxWidth = box.Width / scale;
            double boxHeight = box.Height / scale;
            double panelHeight = Math.Max(320, boxHeight - 300);
            Place(_panel,
                baseX + 24 + _panelOffsetX,
                baseY + 70 + _panelOffsetY,
                400,
                panelHeight);

            double composerWidth = Math.Max(520, boxWidth - 80);
            Place(_composer,
                baseX + 40,
                baseY + boxHeight - 158,
                composerWidth,
                124);

            if (!_introPlayed && _panel.IsVisible && !_holdForTransition)
            {
                _introPlayed = true;
                PlayIntro();
            }
        }

        private void Place(Window window, double left, double top, double width, double height)
        {
            try
            {
                if (!window.IsVisible) window.Show();
                window.Left = left;
                window.Top = top;
                window.Width = Math.Max(120, width);
                window.Height = Math.Max(60, height);
            }
            catch (Exception ex)
            {
                Diag.Write("place failed: " + ex);
            }
        }

        private void BeginPanelDrag()
        {
            if (_target == IntPtr.Zero) return;
            if (_follow != null) _follow.Stop();
            try
            {
                _panel.DragMove();
            }
            catch
            {
                // DragMove can throw when the button was already released.
            }
            try
            {
                ClientBox box = Geometry.ClientOnScreen(_target);
                RECT rect;
                Win32.GetWindowRect(new WindowInteropHelper(_panel).Handle, out rect);
                double scale = _scale > 0 ? _scale : 1.0;
                _panelOffsetX = (rect.Left - box.X) / scale - 24;
                _panelOffsetY = (rect.Top - box.Y) / scale - 70;
                if (rect.Top < 8) _panelOffsetY += (8 - rect.Top) / scale;
                double panelHeight = Math.Max(320, box.Height / scale - 300);
                double maxY = Math.Max(0, box.Height / scale - panelHeight - 8);
                if (_panelOffsetY > maxY) _panelOffsetY = maxY;
            }
            catch
            {
                // Keep the previous offset when the target disappeared mid-drag.
            }
            if (_follow != null) _follow.Start();
            Follow();
        }

        public async void StartPolling()
        {
            while (!_closed)
            {
                try
                {
                    if (_sessionId == null)
                    {
                        var sessions = await Task.Run(delegate { return _api.Sessions(); });
                        if (sessions.Count > 0)
                        {
                            _sessionId = sessions[0].Key;
                        }
                    }
                    if (_sessionId != null && _catalog == null && !_catalogLoading)
                    {
                        RefreshModelsAsync();
                    }
                    if (_sessionId != null)
                    {
                        string session = _sessionId;
                        long after = _lastSeq;
                        EventsPage page = await Task.Run(delegate { return _api.Events(session, after, 150); });
                        if (page.Items.Count > 0)
                        {
                            foreach (var item in page.Items) AppendEvent(item);
                            _lastSeq = page.Seq;
                            _scroll.ScrollToEnd();
                        }
                    }
                    if (_pollTick % 3 == 0)
                    {
                        BlenderStatus status = await Task.Run(delegate { return _api.GetBlenderStatus(); });
                        _blenderConnected = status.Connected;
                        _blenderVersion = status.Version;
                    }
                    if (_pollTick % 4 == 0)
                    {
                        SceneInfo scene = await Task.Run(delegate { return _api.GetScene(); });
                        if (scene.Ok)
                        {
                            _activeObject = scene.ActiveObject;
                            _sceneMode = scene.Mode;
                            UpdateContextHint();
                        }
                    }
                    _pollTick++;
                    UpdateFooter();
                }
                catch
                {
                    _panelStatus.Text = "未连接 DSH";
                }
                await Task.Delay(1200);
            }
        }

        private void UpdateContextHint()
        {
            if (_placeholder == null) return;
            _placeholder.Text = string.IsNullOrEmpty(_activeObject)
                ? "描述你想让 Blender 做什么…"
                : "描述你想让 " + _activeObject + " 做什么…";
        }

        private void UpdateFooter()
        {
            if (_statusDot == null || _panelStatus == null) return;
            string session = _sessionId != null ? " · " + ShortId(_sessionId) : "";
            if (_blenderConnected == true)
            {
                _statusDot.Fill = Palette.Green;
                if (!_dotBreathing)
                {
                    _dotBreathing = true;
                    var breathe = new DoubleAnimation(1.0, 0.55, TimeSpan.FromMilliseconds(1600))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                    };
                    _statusDot.BeginAnimation(UIElement.OpacityProperty, breathe);
                }
                _statusDot.Effect = new DropShadowEffect
                {
                    Color = Color.FromRgb(91, 228, 155),
                    BlurRadius = 9,
                    ShadowDepth = 0,
                    Opacity = 0.65,
                };
                _panelStatus.Text = "Blender 已连接"
                    + (_blenderVersion.Length > 0 ? " · " + _blenderVersion : "")
                    + (_activeObject.Length > 0 ? " · 选中 " + _activeObject : "")
                    + session;
            }
            else if (_blenderConnected == false)
            {
                if (_dotBreathing)
                {
                    _dotBreathing = false;
                    _statusDot.BeginAnimation(UIElement.OpacityProperty, null);
                    _statusDot.Opacity = 1;
                }
                _statusDot.Fill = Palette.Faint;
                _statusDot.Effect = null;
                _panelStatus.Text = "Blender 未连接" + session;
            }
            else
            {
                _statusDot.Fill = Palette.Faint;
                _panelStatus.Text = "正在检测 Blender…" + session;
            }
        }

        private static string ShortId(string id)
        {
            if (id == null) return "";
            if (id.Length <= 18) return id;
            return id.Substring(0, 8) + "…" + id.Substring(id.Length - 6);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == Win32.HOTKEY_TOGGLE)
            {
                ToggleHidden();
                handled = true;
            }
            else if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == Win32.HOTKEY_SUMMON)
            {
                SummonComposer();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void ToggleHidden()
        {
            _hidden = !_hidden;
            if (_hidden)
            {
                if (_panel.IsVisible) _panel.Hide();
                if (_composer.IsVisible) _composer.Hide();
            }
            else
            {
                Follow();
            }
            Diag.Write("hidden=" + _hidden);
        }

        private async void Send()
        {
            string text = _input.Text.Trim();
            if (text.Length == 0) return;
            if (_sessionId == null)
            {
                _composerStatus.Text = "没有可用的会话";
                return;
            }
            _input.Text = "";
            _composerStatus.Text = "发送中…";
            try
            {
                string session = _sessionId;
                string context = _activeObject.Length > 0
                    ? "选中 " + _activeObject + (_sceneMode.Length > 0 ? "，" + _sceneMode : "")
                    : "";
                int detail = _detailLevel;
                bool process = _modelingProcess;
                await Task.Run(delegate { _api.Prompt(session, text, context, detail, process); });
                _composerStatus.Text = "已发送";
            }
            catch
            {
                _composerStatus.Text = "发送失败";
            }
        }

        private void ExitMode()
        {
            try
            {
                IntPtr hwnd = IntPtr.Zero;
                try
                {
                    Process[] dsh = Process.GetProcessesByName("DeepSeek Harness");
                    if (dsh.Length > 0)
                    {
                        hwnd = Win32.FindMainWindow((uint)dsh[0].Id);
                    }
                }
                catch
                {
                    // The process list may be filtered; fall back to the window title.
                }
                if (hwnd == IntPtr.Zero)
                {
                    hwnd = Win32.FindWindowByTitle("DeepSeek Harness");
                }
                if (hwnd != IntPtr.Zero)
                {
                    Win32.Foreground(hwnd);
                }
            }
            catch
            {
                // The DSH window may be gone; closing the HUD is still correct.
            }
            PlayOutAndShutdown();
        }

        public void Shutdown()
        {
            if (_closed) return;
            _closed = true;
            if (_hotkeyRegistered)
            {
                try
                {
                    Win32.UnregisterHotKey(new WindowInteropHelper(_panel).Handle, Win32.HOTKEY_TOGGLE);
                }
                catch
                {
                    // The window may already be gone.
                }
                _hotkeyRegistered = false;
            }
            if (_panelSource != null)
            {
                _panelSource.RemoveHook(WndProc);
                _panelSource = null;
            }
            if (_follow != null) _follow.Stop();
            try { _panel.Close(); } catch { }
            try { _composer.Close(); } catch { }
            Application.Current.Shutdown();
        }

        // --------------------------------------------------------- snapshot

        public void Snapshot(string directory, string sessionId, bool demo)
        {
            Directory.CreateDirectory(directory);
            try
            {
                var sessions = _api.Sessions();
                _sessionId = sessionId;
                if (_sessionId == null && sessions.Count > 0) _sessionId = sessions[0].Key;
                if (_sessionId != null)
                {
                    EventsPage page = _api.Events(_sessionId, 0, 500);
                    foreach (var item in page.Items) AppendEvent(item);
                }
                BlenderStatus status = _api.GetBlenderStatus();
                _blenderConnected = status.Connected;
                _blenderVersion = status.Version;
            }
            catch
            {
                _blenderConnected = false;
            }
            if (demo) AppendDemo();
            UpdateFooter();

            _panel.Left = -6000;
            _panel.Top = -6000;
            _panel.Show();
            _composer.Left = -6000;
            _composer.Top = -6000;
            _composer.Show();
            _panel.UpdateLayout();
            _composer.UpdateLayout();
            _scroll.ScrollToEnd();
            _panel.UpdateLayout();

            SaveElement((FrameworkElement)_panel.Content, _panel.Width, _panel.Height,
                Path.Combine(directory, "hud-chat.png"));
            SetMode(false);
            _scroll.ScrollToEnd();
            _panel.UpdateLayout();
            SaveElement((FrameworkElement)_panel.Content, _panel.Width, _panel.Height,
                Path.Combine(directory, "hud-trace.png"));
            SaveElement((FrameworkElement)_composer.Content, _composer.Width, _composer.Height,
                Path.Combine(directory, "hud-composer.png"));
            if (demo)
            {
                ApplyCatalog(DemoCatalog());
                SavePopup(_modelPopup, 322, Path.Combine(directory, "menu-model.png"));
                SetDetailLevel(4, false);
                SetModelingProcess(true, false);
                SavePopup(_detailPopup, 322, Path.Combine(directory, "menu-detail.png"));
            }

            Shutdown();
        }

        private static void SavePopup(Popup popup, double width, string path)
        {
            FrameworkElement element = popup.Child as FrameworkElement;
            if (element == null) return;
            element.Measure(new Size(width, 2000));
            double height = element.DesiredSize.Height;
            SaveElement(element, width, height, path);
        }

        private static ModelCatalogInfo DemoCatalog()
        {
            var catalog = new ModelCatalogInfo();
            catalog.Ok = true;
            catalog.Provider = "deepseek-official";
            catalog.Model = "deepseek-flash";
            catalog.ReasoningEffort = "high";
            catalog.TeamAvailable = true;
            catalog.TeamEnabled = false;

            var group = new ModelGroupInfo();
            group.Id = "deepseek-official";
            group.Name = "DeepSeek";
            string[] names = new string[] { "DeepSeek-V4.1-Flash", "DeepSeek-V4-Pro" };
            string[] ids = new string[] { "deepseek-flash", "deepseek-v4-pro" };
            for (int i = 0; i < ids.Length; i++)
            {
                var model = new ModelInfo();
                model.Id = ids[i];
                model.Name = names[i];
                model.DefaultEffort = "high";
                string[] effortIds = new string[] { "off", "low", "high", "max" };
                string[] effortNames = new string[] { "Off", "Low", "High", "Max" };
                for (int j = 0; j < effortIds.Length; j++)
                {
                    var effort = new ModelEffortInfo();
                    effort.Id = effortIds[j];
                    effort.Name = effortNames[j];
                    model.Efforts.Add(effort);
                }
                group.Models.Add(model);
            }
            catalog.Groups.Add(group);
            return catalog;
        }

        private void AppendDemo()
        {
            double now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            string image = @"C:\Users\admin\AppData\Local\Temp\campus_south_crop.png";

            AppendEvent(new HudEvent
            {
                Type = "user/message",
                Seq = 900001,
                TimeMs = now - 3000,
                Text = "把主楼倒角，再加一个地面，最后给我看一眼效果",
            });
            AppendEvent(new HudEvent
            {
                Type = "assistant/message",
                Seq = 900002,
                TimeMs = now - 2000,
                Text = "好，我先给主楼加 Bevel 修改器，再建一个地面。",
            });
            AppendEvent(new HudEvent
            {
                Type = "tool/call",
                Seq = 900003,
                TimeMs = now - 1200,
                Name = "blender_screenshot",
                CallId = "demo-shot",
                Arguments = "{\"width\": 1200, \"height\": 800}",
            });
            AppendEvent(new HudEvent
            {
                Type = "tool/result",
                Seq = 900004,
                TimeMs = now,
                CallId = "demo-shot",
                Text = "<path>" + image + "</path>\n<type>image</type>",
            });
            AppendEvent(new HudEvent
            {
                Type = "assistant/message",
                Seq = 900005,
                TimeMs = now + 500,
                Text = "渲染好了，就是这一张。\n\n![南侧鸟瞰](C:\\Users\\admin\\AppData\\Local\\Temp\\campus_south_crop.png)\n\n**已调整**：主楼倒角、地面、南侧树列都补上了，下一步可以调光照。",
            });
        }

        private static void SaveElement(FrameworkElement element, double width, double height, string path)
        {
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0, 0, width, height));
            element.UpdateLayout();
            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Win32.SetProcessDPIAware();
            bool createdNew;
            var single = new Mutex(true, "Global\\BlenderModeHud", out createdNew);
            if (!createdNew)
            {
                Diag.Write("another HUD instance is running");
                return;
            }
            GC.KeepAlive(single);
            Diag.Write("main start");
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Diag.Write("UNHANDLED: " + e.ExceptionObject);
            };
            app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
            {
                Diag.Write("DISPATCHER: " + e.Exception);
            };

            if (HasFlag(args, "--self-test"))
            {
                RunSelfTest(app);
                return;
            }

            string baseUrl = ArgValue(args, "--base", "http://127.0.0.1:64591");
            string snapshotDir = ArgValue(args, "--snapshot", null);
            if (snapshotDir != null)
            {
                app.Startup += delegate
                {
                    var hud = new HudApp(baseUrl);
                    hud.Snapshot(snapshotDir, ArgValue(args, "--session", null), HasFlag(args, "--demo"));
                };
                app.Run();
                return;
            }

            string processName = ArgValue(args, "--process", "blender");
            int exitAfterSeconds = int.Parse(ArgValue(args, "--exit-after", "0"));
            string sessionArg = ArgValue(args, "--session", null);
            string readyFile = ArgValue(args, "--ready-file", null);
            bool hold = HasFlag(args, "--hold");

            int explicitPid = 0;
            int.TryParse(ArgValue(args, "--pid", "0"), out explicitPid);

            IntPtr target = IntPtr.Zero;
            uint targetPid = 0;

            // 1) Explicit PID: bind its largest visible window directly.
            if (explicitPid > 0)
            {
                target = Win32.FindMainWindow((uint)explicitPid);
                if (target != IntPtr.Zero) targetPid = (uint)explicitPid;
            }

            // 2) Process-name lookup. Works on a normal desktop, but the process list
            //    can be filtered for this executable, so it is only one of the paths.
            if (target == IntPtr.Zero)
            {
                Process[] processes = null;
                try { processes = Process.GetProcessesByName(processName); }
                catch { processes = null; }
                if (processes != null)
                {
                    foreach (Process candidate in processes)
                    {
                        try
                        {
                            IntPtr hwnd = Win32.FindMainWindow((uint)candidate.Id);
                            if (hwnd != IntPtr.Zero)
                            {
                                target = hwnd;
                                targetPid = (uint)candidate.Id;
                                break;
                            }
                        }
                        catch
                        {
                            // Skip processes this executable cannot query.
                        }
                    }
                }
            }

            // 3) Window enumeration fallback: always available, even when the process
            //    list hides Blender (sandboxed HUD, elevated Blender, ...).
            if (target == IntPtr.Zero)
            {
                uint foundPid;
                target = Win32.FindBlenderWindow(out foundPid);
                if (target != IntPtr.Zero) targetPid = foundPid;
            }

            Console.WriteLine(string.Format("target pid={0} hwnd={1} class={2} title={3} iconic={4}",
                targetPid, target, Win32.ClassOf(target), Win32.TitleOf(target), Win32.IsIconic(target)));
            if (target == IntPtr.Zero)
            {
                Console.WriteLine("target window not found: " + processName);
                Diag.Write("target window not found: " + processName);
                bool offscreen = HasFlag(args, "--toast-offscreen");
                app.Startup += delegate
                {
                    ShowErrorToast(app, "未找到 Blender 窗口。\n请先启动 Blender，并在偏好设置中启用 Blender Mode Bridge。", offscreen);
                };
                app.Run();
                return;
            }

            if (HasFlag(args, "--activate"))
            {
                Win32.Foreground(target);
            }

            Diag.Write(string.Format("target pid={0} hwnd={1} class={2} iconic={3}",
                targetPid, target, Win32.ClassOf(target), Win32.IsIconic(target)));

            HudApp live = null;
            try
            {
                live = new HudApp(baseUrl);
                Diag.Write("ui built");
                live.SetSession(sessionArg);
                if (hold) live.SetHold(true, readyFile);
                live.Bind(target);
                Diag.Write("bound");
            }
            catch (Exception ex)
            {
                Diag.Write("startup failed: " + ex);
                return;
            }

            app.Startup += delegate { live.StartPolling(); };

            if (HasFlag(args, "--acrylic"))
            {
                live.ApplyAcrylic();
            }

            if (exitAfterSeconds > 0)
            {
                DispatcherTimer stopper = new DispatcherTimer();
                stopper.Interval = TimeSpan.FromSeconds(exitAfterSeconds);
                stopper.Tick += delegate { stopper.Stop(); live.Shutdown(); };
                stopper.Start();
            }

            app.Run();
        }

        private static void ShowErrorToast(Application app, string message, bool offscreen)
        {
            Diag.Write("error toast: " + message.Replace("\n", " "));
            Window window = new Window();
            window.WindowStyle = WindowStyle.None;
            window.AllowsTransparency = true;
            window.Background = Brushes.Transparent;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Width = 380;
            window.Height = 104;
            if (offscreen)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -3000;
                window.Top = 0;
            }
            else
            {
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            Border border = new Border();
            border.CornerRadius = new CornerRadius(14);
            border.Background = new SolidColorBrush(Color.FromArgb(245, 24, 25, 31));
            border.BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
            border.BorderThickness = new Thickness(1);
            border.Padding = new Thickness(20, 16, 20, 16);
            border.Effect = new DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = 0.5,
                Color = Colors.Black,
            };

            TextBlock text = new TextBlock();
            text.Text = message;
            text.Foreground = new SolidColorBrush(Color.FromRgb(236, 236, 241));
            text.FontSize = 13;
            text.LineHeight = 20;
            text.TextWrapping = TextWrapping.Wrap;
            text.TextAlignment = TextAlignment.Center;
            border.Child = text;
            window.Content = border;

            DispatcherTimer timer = new DispatcherTimer();
            timer.Interval = TimeSpan.FromSeconds(4);
            timer.Tick += delegate
            {
                timer.Stop();
                try { window.Close(); } catch { }
                app.Shutdown();
            };
            window.Loaded += delegate { timer.Start(); };
            window.Show();
        }

        private static void RunSelfTest(Application app)
        {
            Window fakeTarget = new Window();
            fakeTarget.WindowStyle = WindowStyle.None;
            fakeTarget.Background = new SolidColorBrush(Color.FromRgb(40, 40, 46));
            fakeTarget.ShowInTaskbar = false;
            fakeTarget.ShowActivated = false;
            fakeTarget.Left = -2600;
            fakeTarget.Top = 0;
            fakeTarget.Width = 900;
            fakeTarget.Height = 600;
            fakeTarget.Show();

            WindowInteropHelper helper = new WindowInteropHelper(fakeTarget);
            IntPtr target = helper.Handle;

            var hud = new HudApp("http://127.0.0.1:64591");
            hud.Bind(target);

            ClientBox before = Geometry.ClientOnScreen(target);
            RECT panelBefore;
            Win32.GetWindowRect(new WindowInteropHelper(hud.PanelWindow).Handle, out panelBefore);

            DispatcherTimer step = new DispatcherTimer();
            step.Interval = TimeSpan.FromMilliseconds(700);
            int phase = 0;
            step.Tick += delegate
            {
                if (phase == 0)
                {
                    fakeTarget.Left = -2400;
                    phase = 1;
                    return;
                }
                if (phase == 1)
                {
                    ClientBox after = Geometry.ClientOnScreen(target);
                    RECT panelAfter;
                    Win32.GetWindowRect(new WindowInteropHelper(hud.PanelWindow).Handle, out panelAfter);
                    RECT composerRect;
                    Win32.GetWindowRect(new WindowInteropHelper(hud.ComposerWindow).Handle, out composerRect);

                    int dx = (int)Math.Round(after.X - before.X);
                    int panelDx = panelAfter.Left - panelBefore.Left;
                    int composerWidth = composerRect.Right - composerRect.Left;
                    PresentationSource scaleSource = PresentationSource.FromVisual(fakeTarget);
                    double scale = scaleSource != null && scaleSource.CompositionTarget != null
                        ? scaleSource.CompositionTarget.TransformToDevice.M11 : 1.0;
                    int expected = (int)Math.Round(Math.Max(520, after.Width / scale - 80) * scale);
                    bool pass = dx != 0 && panelDx == dx && Math.Abs(composerWidth - expected) <= 2;

                    Console.WriteLine(string.Format(
                        "target dx={0} panel dx={1} composer width={2} expected={3} visible={4}",
                        dx, panelDx, composerWidth, expected, hud.PanelWindow.IsVisible));
                    Console.WriteLine(pass ? "SELF-TEST PASS" : "SELF-TEST FAIL");
                    step.Stop();
                    hud.Shutdown();
                }
            };
            step.Start();
            app.Run();
        }

        private static bool HasFlag(string[] args, string flag)
        {
            return Array.IndexOf(args, flag) >= 0;
        }

        private static string ArgValue(string[] args, string name, string fallback)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length) return fallback;
            return args[index + 1];
        }
    }
}

// 🦊 一只蓝白小狐狸在这里悄悄按了个爪印。
// 如果你翻到了这里：慢慢来，先把立方体摆好，再想整座城。

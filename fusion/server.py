"""Windows-MCP system/semantic tools, with AgentMouse as the only mouse backend."""
import argparse
import asyncio
import json
import os
import subprocess
import sys
import functools
import re
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Literal

# The bundled interpreter isolates sys.path from user Python installations.
sys.path.insert(0, str(Path(__file__).resolve().parent))

from fastmcp import FastMCP
from fastmcp.tools import ToolResult
from mcp.types import ImageContent, TextContent
from client import AgentMouseClient
from engine import FusionSession
from policy import require_allowed_window


def json_errors(function):
    @functools.wraps(function)
    async def wrapped(*args, **kwargs):
        try:
            return await function(*args, **kwargs)
        except (ValueError, TimeoutError) as error:
            parts = str(error).split(":", 1)
            code = parts[0] if len(parts) == 2 and re.fullmatch(r"[a-z_]+", parts[0]) else "invalid_argument"
            return ToolResult(content=[TextContent(type="text", text=json.dumps({"code": code, "message": str(error)}))], is_error=True)
    return wrapped


def create_server(runtime, node, version):
    client = AgentMouseClient(node, runtime)

    async def check_target(window_id, accessibility=False):
        if window_id.startswith("browser:"):
            return
        windows=await client.call("list_windows")
        selected=next((window for window in windows if window["windowId"]==window_id),None)
        if selected is None:
            raise ValueError("window_missing: list target windows again")
        require_allowed_window(selected,accessibility)

    async def controls(window_id):
        await check_target(window_id,True)
        process = await asyncio.create_subprocess_exec(
            sys.executable, "-B", "-X", "utf8", str(runtime / "fusion/controls.py"), window_id,
            stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.DEVNULL,
            limit=4 * 1024 * 1024, creationflags=subprocess.CREATE_NO_WINDOW,
        )
        try:
            stdout, _ = await asyncio.wait_for(process.communicate(), 5)
            result = json.loads(stdout)
            if process.returncode:
                return {"elements": [], "error": result.get("error", "Control inspection failed")}
            return result
        except (TimeoutError, asyncio.CancelledError):
            process.kill()
            await process.wait()
            if asyncio.current_task().cancelling():
                raise
            return {"elements": [], "error": "Windows-MCP control provider timed out; use the real image or stop"}

    session = FusionSession(client, controls)

    @asynccontextmanager
    async def lifespan(app):
        try:
            yield
        finally:
            await client.close()

    mcp = FastMCP("agentmouse", version=version, lifespan=lifespan, instructions=(
        "Windows-MCP + AgentMouse fusion. Mouse input always uses the independent background engine. "
        "To start or enable AgentMouse, ALWAYS call the pointer_open(allow_input=true) tool directly — NEVER search disk or launch AgentMouse.exe manually. "
        "Use App/list or pointer_list_apps to discover running apps before launching. "
        "Snapshot(window_id) returns a real target image and target-scoped Windows-MCP control labels. "
        "Each mouse action requires that exact window_id and observation_id (pass keep_observation=True to chain actions on an unchanged window); reobserve to verify outcomes. "
        "Global snapshots are orientation only. Never silently use the foreground app. "
        "To save tokens (80-95%), prefer FindText (local Windows OCR, zero image tokens) to locate text/buttons or scroll-search lists in one call, "
        "and pass keep_observation=True to chain clicks/types without retaking screenshots; use format='jpeg', max_dimension=1024-1280, or region crops when a visual image is needed. "
        "Type, Shortcut, MultiSelect and MultiEdit operate strictly on the explicit background window_id using virtual modifiers and window/CDP messages without touching user focus or clipboard. "
        "System commands and clipboard remain real shared Windows operations. Pause after input/capture work."
    ))

    # Keep upstream system tools; do not start its physical-input hooks, overlay or ownership controller.
    from windows_mcp.tools import clipboard, display, filesystem, notification, process, registry, scrape

    class ReadOnlyDesktop:
        def __init__(self):
            self.desktop = None

        def __getattr__(self, name):
            if name not in {"get_displays", "_display_to_view", "scrape", "clipboard"}:
                raise ValueError("This operation is not available through the background adapter")
            if self.desktop is None:
                from windows_mcp.desktop.service import Desktop
                self.desktop = Desktop()
            return getattr(self.desktop, name)

    desktop = ReadOnlyDesktop()
    for module in [clipboard, display, filesystem, notification, process, registry, scrape]:
        module.register(mcp, get_desktop=lambda: desktop, get_analytics=lambda: None)

    def parse_region(region: list[int] | None):
        if region is None:
            return None
        if len(region) != 4 or any(type(v) is not int for v in region):
            raise ValueError("region must be [x, y, width, height] integers")
        return {"x": region[0], "y": region[1], "width": region[2], "height": region[3]}

    def image_result(result):
        shot = result.get("screenshot")
        if not shot or not shot.get("data"):
            return result
        image = dict(shot)
        data = image.pop("data")
        return [TextContent(type="text", text=json.dumps({**result, "screenshot": image}, ensure_ascii=True)), ImageContent(type="image", mimeType=image["mimeType"], data=data)]

    @mcp.tool(name="Snapshot", description="Real background HWND/browser image (default max_dimension=1280 to save tokens; supports jpeg, region=[x,y,w,h] crop, and ocr=True/include_image=False for zero image tokens) plus optional UIAutomation labels. Returns observationId.")
    @json_errors
    async def snapshot(window_id: str | None = None, use_ui_tree: bool = False, max_dimension: int = 1280, format: Literal["png", "jpeg"] = "png", region: list[int] | None = None, ocr: bool = False, query: str | None = None, include_image: bool = True):
        if window_id:
            await check_target(window_id)
        return image_result(await session.snapshot(window_id, use_ui_tree, max_dimension=max_dimension, image_format=format, region=parse_region(region), ocr=ocr, query=query, include_image=include_image))

    @mcp.tool(name="Screenshot", description="Real background image for window_id (default max_dimension=1280; supports format='jpeg' and region=[x,y,w,h] crop to cut vision tokens). Returns observationId and coordinateSpace.")
    @json_errors
    async def screenshot(window_id: str | None = None, max_dimension: int = 1280, format: Literal["png", "jpeg"] = "png", region: list[int] | None = None):
        if window_id:
            await check_target(window_id)
        return image_result(await session.snapshot(window_id, False, max_dimension=max_dimension, image_format=format, region=parse_region(region)))

    @mcp.tool(name="FindText", description="FAST LOW-TOKEN local Windows OCR on a background native window (zero image tokens!). Omit query to read all visible text with (x,y) coordinates; provide query to locate exact matches; also pass scroll_loc=[x,y] to automatically scroll a list (e.g. WeChat chats) until query appears in ONE call. Returns a valid observationId ready for Click.")
    @json_errors
    async def find_text(window_id: str, query: str = "", region: list[int] | None = None, scroll_loc: list[int] | None = None, direction: Literal["up", "down"] = "down", scroll_delta: int = 360, max_scrolls: int = 12, delay_ms: int = 220):
        if not window_id or window_id.startswith("browser:"):
            raise ValueError("FindText requires a native window_id")
        await check_target(window_id)
        delta = abs(scroll_delta) if direction == "up" else -abs(scroll_delta)
        return await session.find_text(window_id, query=query, region=parse_region(region), scroll_loc=scroll_loc, delta=delta, max_scrolls=max_scrolls, delay_ms=delay_ms)

    @mcp.tool(name="Click", description="Background click/double-click/triple-click/long-press/hover (clicks=0) on left/right/middle/x1/x2 with optional virtual modifiers and humanized timing. Requires exact window_id and observation_id.")
    @json_errors
    async def click(window_id: str, observation_id: str, loc: list[int] | None = None, label: int | None = None, button: Literal["left", "right", "middle", "x1", "x2"] = "left", clicks: Literal[0, 1, 2, 3] = 1, hold_ms: int = 0, modifiers: list[str] | None = None, humanize: bool = False, keep_observation: bool = False):
        if not 0 <= hold_ms <= 5000 or (clicks != 1 and hold_ms):
            raise ValueError("Invalid click count/hold duration")
        extra = {}
        if modifiers:
            extra["modifiers"] = modifiers
        if humanize:
            extra["humanize"] = True
        if keep_observation:
            extra["keepObservation"] = True
        if clicks == 0:
            return await session.action("move", window_id, observation_id, loc, label, **extra)
        return await session.action("click", window_id, observation_id, loc, label, button=button, clickCount=clicks, holdMs=hold_ms, **extra)

    @mcp.tool(name="Move", description="Background hover or intra-window drag (sliders/CAPTCHAs/selection) for native windows and browser tabs. Explicit from_loc required for drag; set humanize=True for natural velocity, jitter and overshoot.")
    @json_errors
    async def move(window_id: str, observation_id: str, loc: list[int] | None = None, label: int | None = None, drag: bool = False, from_loc: list[int] | None = None, button: Literal["left", "right", "middle"] = "left", duration: float = 0.4, path: list[list[int]] | None = None, modifiers: list[str] | None = None, humanize: bool = False, keep_observation: bool = False):
        extra = {}
        if modifiers:
            extra["modifiers"] = modifiers
        if humanize:
            extra["humanize"] = True
        if keep_observation:
            extra["keepObservation"] = True
        if not drag:
            if from_loc is not None:
                raise ValueError("from_loc requires drag=True")
            points = [{"x": session.resolve(window_id, observation_id, pt)["x"], "y": session.resolve(window_id, observation_id, pt)["y"]} for pt in (path or [])]
            if points:
                extra["path"] = points
            if duration and (points or humanize):
                extra["durationMs"] = round(duration * 1000)
            return await session.action("move", window_id, observation_id, loc, label, **extra)
        if from_loc is None or not 0.05 <= duration <= 10 or len(path or []) > 128:
            raise ValueError("Drag requires from_loc, 0.05-10 second duration and at most 128 path points")
        destination = session.resolve(window_id, observation_id, loc, label)
        points = []
        for point in path or []:
            resolved = session.resolve(window_id, observation_id, point)
            points.append({"x": resolved["x"], "y": resolved["y"]})
        return await session.action("drag", window_id, observation_id, from_loc, button=button, toX=destination["x"], toY=destination["y"], durationMs=round(duration * 1000), path=points, **extra)

    @mcp.tool(name="Scroll", description="Background vertical or horizontal wheel for any protected native window or browser tab at loc/label. Supports virtual modifiers (e.g. ctrl+wheel zoom) and humanized ticks.")
    @json_errors
    async def scroll(window_id: str, observation_id: str, loc: list[int] | None = None, label: int | None = None, direction: Literal["up", "down", "left", "right"] = "down", wheel_times: int = 1, modifiers: list[str] | None = None, humanize: bool = False, keep_observation: bool = False):
        if not 1 <= wheel_times <= 100:
            raise ValueError("wheel_times must be 1-100")
        extra = {}
        if modifiers:
            extra["modifiers"] = modifiers
        if humanize:
            extra["humanize"] = True
        if keep_observation:
            extra["keepObservation"] = True
        if direction in ("up", "down"):
            extra["delta"] = (120 if direction == "up" else -120) * wheel_times
        else:
            extra["deltaX"] = (120 if direction == "right" else -120) * wheel_times
        return await session.action("scroll", window_id, observation_id, loc, label, **extra)

    @mcp.tool(name="Type", description="Type Unicode text (including Chinese/emoji) directly into a background native window (e.g. WeChat/Qt/Win32) or browser tab without activating it or using the clipboard. Optionally clicks loc/label first when observation_id is supplied.")
    @json_errors
    async def type_text(window_id: str, text: str, observation_id: str | None = None, loc: list[int] | None = None, label: int | None = None, newline: Literal["shift+enter", "enter", "char"] = "shift+enter", interval_ms: int = 0, humanize: bool = False, clear: bool = False, press_enter: bool = False, keep_observation: bool = False):
        await check_target(window_id)
        if loc is not None or label is not None:
            if not observation_id:
                raise ValueError("observation_id is required when clicking loc/label before typing")
            await session.action("click", window_id, observation_id, loc, label, keepObservation=keep_observation)
        if clear:
            await client.call("key", windowId=window_id, keys=["ctrl+a", "Backspace"])
        result = await client.call("type", windowId=window_id, text=text, newline=newline, intervalMs=interval_ms, humanize=humanize)
        if press_enter:
            await client.call("key", windowId=window_id, key="Enter", humanize=humanize)
        return result

    @mcp.tool(name="Shortcut", description="Send a key or shortcut combo (e.g. Enter, ctrl+a, ctrl+Enter, Backspace, Tab) directly to an explicit background window_id using virtual modifiers without affecting the user's foreground window.")
    @json_errors
    async def shortcut(window_id: str, shortcut: str | None = None, keys: list[str] | None = None, repeat: int = 1, interval_ms: int = 0, humanize: bool = False):
        await check_target(window_id)
        if not shortcut and not keys:
            raise ValueError("Provide shortcut or keys")
        payload = {"windowId": window_id, "repeat": repeat, "intervalMs": interval_ms, "humanize": humanize}
        if keys:
            payload["keys"] = keys
        else:
            payload["key"] = shortcut
        return await client.call("key", **payload)

    @mcp.tool(name="MultiSelect", description="Select multiple items inside one background window using virtual Ctrl+Click without touching the user's physical Ctrl key or foreground window.")
    @json_errors
    async def multi_select(window_id: str, observation_id: str, locs: list[list[int]] | None = None, labels: list[int] | None = None, humanize: bool = False):
        items = list(locs or []) if locs is not None else list(labels or [])
        if not items or len(items) > 20 or (locs is not None and labels is not None):
            raise ValueError("Provide 1-20 locs or labels")
        results = []
        for idx, item in enumerate(items):
            keep = idx + 1 < len(items)
            extra = {"keepObservation": keep, "humanize": humanize}
            if idx > 0:
                extra["modifiers"] = ["ctrl"]
            if locs is not None:
                results.append(await session.action("click", window_id, observation_id, loc=item, **extra))
            else:
                results.append(await session.action("click", window_id, observation_id, label=item, **extra))
        return {"selected": len(results), "results": results}

    @mcp.tool(name="MultiEdit", description="Fill multiple fields inside one background window in sequence without activating it or touching the user's keyboard/clipboard. Each edit is {loc|label, text, clear?, press_enter?}.")
    @json_errors
    async def multi_edit(window_id: str, observation_id: str, edits: list[dict], humanize: bool = False):
        if not edits or len(edits) > 20:
            raise ValueError("Provide 1-20 edit entries")
        results = []
        for idx, entry in enumerate(edits):
            if not isinstance(entry, dict) or not isinstance(entry.get("text"), str):
                raise ValueError("Each edit entry requires text and loc or label")
            keep = idx + 1 < len(edits)
            await session.action("click", window_id, observation_id, loc=entry.get("loc"), label=entry.get("label"), keepObservation=keep, humanize=humanize)
            if entry.get("clear"):
                await client.call("key", windowId=window_id, keys=["ctrl+a", "Backspace"])
            res = await client.call("type", windowId=window_id, text=entry["text"], humanize=humanize)
            if entry.get("press_enter"):
                await client.call("key", windowId=window_id, key="Enter", humanize=humanize)
            results.append(res)
        return {"edited": len(results), "results": results}

    @mcp.tool(name="App", description="Discover running apps and native/browser windows. mode=list returns windows; mode=find requires query. For an existing hidden/minimized application, mode=show with its exact window_id discovers and invokes a verified registered tray activation entry under protection. The mechanism uses window/process relationships and observed notification registration, independent of application name. Missing or ambiguous restore capability returns an explicit error. Take a fresh Screenshot after show and verify window state.")
    @json_errors
    async def app(mode: Literal["list", "find", "show"] = "list", query: str | None = None, window_id: str | None = None):
        if mode == "show":
            if not window_id or window_id.startswith("browser:"):
                raise ValueError("An exact native window_id is required")
            await check_target(window_id)
            return await client.call("show_window",windowId=window_id)
        if mode == "find":
            if not query:
                raise ValueError("query is required")
            return await client.call("list_apps", query=query)
        return await client.call("list_windows")

    @mcp.tool(name="Wait")
    @json_errors
    async def wait(duration: float):
        if not 0 <= duration <= 30:
            raise ValueError("duration must be 0-30 seconds")
        await asyncio.sleep(duration)
        return {"waitedSeconds": duration}

    @mcp.tool(name="WaitFor", description="Read-only wait for named/enabled controls in one native window using Windows-MCP. Does not generate an input observation or activate windows. Browser pixels require a fresh Screenshot instead.")
    @json_errors
    async def wait_for(window_id: str, text: str, condition: Literal["element_exists", "element_enabled"] = "element_exists", timeout: float = 10):
        if window_id.startswith("browser:") or not 0 <= timeout <= 30:
            raise ValueError("WaitFor needs a native window_id and timeout 0-30 seconds")
        deadline = asyncio.get_running_loop().time() + timeout
        while True:
            result = await controls(window_id)
            if result.get("error") or result.get("providerSucceeded") is False:
                raise ValueError("accessibility_unavailable: provider failed; stopped without retrying it")
            for element in result.get("elements", []):
                if text.casefold() in element.get("name", "").casefold() and (condition != "element_enabled" or element.get("enabled") is True):
                    return {"matched": True, "element": element}
            if asyncio.get_running_loop().time() >= deadline:
                raise TimeoutError("Requested target control did not appear")
            await asyncio.sleep(0.25)

    @mcp.tool(name="ControlStatus", description="Check whether the AgentMouse controller is running and armed. If running=false, call pointer_open(allow_input=true) directly instead of searching disk.")
    @json_errors
    async def control_status():
        try:
            return {"engine": "Windows-MCP+AgentMouse", "running": True, "mouse": "background", "independentKeyboard": True, "status": await client.call("status")}
        except ValueError as err:
            if str(err).startswith("not_running:"):
                return {"engine": "Windows-MCP+AgentMouse", "running": False, "armed": False, "mouse": "background", "independentKeyboard": True, "nextStep": "Call pointer_open(allow_input=true) directly to start and enable AgentMouse. Do NOT search disk or launch AgentMouse.exe manually."}
            raise

    # Keep the existing lifecycle/discovery names so installed AgentMouse skills still work.
    @mcp.tool(name="pointer_open")
    @json_errors
    async def pointer_open(allow_input: bool = False):
        """Start paused, or enable input if the user explicitly authorized this task. No extra confirmation is needed for an already-authorized task."""
        return await client.call("open",allowInput=allow_input)

    @mcp.tool(name="pointer_status")
    @json_errors
    async def pointer_status():
        return await client.call("status")

    @mcp.tool(name="pointer_pause")
    @json_errors
    async def pointer_pause():
        return await session.pause()

    @mcp.tool(name="pointer_list_apps")
    @json_errors
    async def pointer_list_apps(query: str):
        return await client.call("list_apps", query=query)

    @mcp.tool(name="pointer_list_windows")
    @json_errors
    async def pointer_list_windows():
        return await client.call("list_windows")

    @mcp.tool(name="pointer_inspect_window")
    @json_errors
    async def pointer_inspect_window(windowId: str):
        return await controls(windowId)

    return mcp


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--node", required=True)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    os.environ["ANONYMIZED_TELEMETRY"] = "false"
    create_server(args.runtime, args.node, args.version).run(show_banner=False)

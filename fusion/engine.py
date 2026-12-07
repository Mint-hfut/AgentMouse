"""Target-scoped Windows-MCP labels over AgentMouse observations and input."""
import time
from policy import require_allowed_window


class FusionSession:
    def __init__(self, client, controls, now=time.monotonic):
        self.client, self.controls, self.now = client, controls, now
        self.observation = None
        self.busy = False

    async def snapshot(self, window_id=None, use_ui_tree=False, max_dimension=1280, image_format="png", region=None, region_space="window", ocr=False, query=None, include_image=True):
        if self.busy:
            raise ValueError("input_busy: wait for the active gesture or pause it")
        self.observation = None
        tree = {"elements": []}
        if window_id and not window_id.startswith("browser:") and use_ui_tree:
            tree = await self.controls(window_id)
            if tree.get("error") or tree.get("providerSucceeded") is False:
                tree={**tree,"elements":[]}
        observe_args = {"windowId": window_id, "capture": "window"} if window_id else {}
        if max_dimension != 1280:
            observe_args["maxDimension"] = max_dimension
        if image_format != "png":
            observe_args["format"] = image_format
        if region:
            observe_args["region"] = region
            if region_space != "window":
                observe_args["regionSpace"] = region_space
        if ocr:
            observe_args["ocr"] = True
        if query:
            observe_args["query"] = query
        if not include_image:
            observe_args["screenshot"] = False
        result = await self.client.call("observe", **observe_args)
        window = result.get("window") or {}
        if tree.get("pid"):
            bounds = window.get("bounds", {})
            actual = [bounds.get("x"), bounds.get("y"), bounds.get("x", 0) + bounds.get("width", 0), bounds.get("y", 0) + bounds.get("height", 0)]
            if tree["pid"] != window.get("pid") or list(tree.get("bounds", [])) != actual:
                tree = {"elements": [], "error": "window_changed: control identities/bounds differ from the captured window"}
        result["controls"] = tree
        self.observation = {"window_id": window_id, "token": result["observationId"], "at": self.now(), "result": result, "uses": 0}
        return result

    async def find_text(self, window_id, query="", region=None, region_space="window", scroll_loc=None, delta=-360, max_scrolls=12, delay_ms=220):
        if self.busy:
            raise ValueError("input_busy: wait for the active gesture or pause it")
        self.observation = None
        self.busy = True
        try:
            if scroll_loc is not None:
                if not query:
                    raise ValueError("query is required when scroll_loc is set")
                payload = {"windowId": window_id, "query": query, "x": scroll_loc[0], "y": scroll_loc[1], "delta": delta, "maxScrolls": max_scrolls, "delayMs": delay_ms}
                if region:
                    payload["region"] = region
                    if region_space != "window":
                        payload["regionSpace"] = region_space
                result = await self.client.call("scroll_find", **payload)
            else:
                payload = {"windowId": window_id}
                if query:
                    payload["query"] = query
                if region:
                    payload["region"] = region
                    if region_space != "window":
                        payload["regionSpace"] = region_space
                result = await self.client.call("read_text", **payload)
        finally:
            self.busy = False
        if result.get("observationId"):
            self.observation = {"window_id": window_id, "token": result["observationId"], "at": self.now(), "result": {"inputAllowed": True, "window": {}, "controls": {"elements": []}}, "uses": 0}
        return result

    def resolve(self, window_id, observation_id, loc=None, label=None):
        observation = self.observation
        if not observation or observation_id != observation["token"] or self.now() - observation["at"] > 1800:
            raise ValueError("stale_observation: take a fresh Snapshot/Screenshot")
        if not window_id or window_id != observation["window_id"]:
            raise ValueError("wrong_target: the action must address the same explicit window as its image")
        if observation["result"].get("inputAllowed") is False:
            raise ValueError("unverified_frame: target has no new frame after input; stop retries")
        require_allowed_window(observation["result"].get("window") or {})
        if (loc is None) == (label is None):
            raise ValueError("Provide exactly one of loc or label")
        if label is not None:
            elements = observation["result"]["controls"]["elements"]
            matches = [item for item in elements if item["label"] == label]
            if len(matches) != 1:
                raise ValueError("Unknown label in this window observation")
            center = matches[0]["center"]
            loc = [center["x"], center["y"]]
        if not isinstance(loc, (list, tuple)) or len(loc) != 2 or any(type(value) is not int for value in loc):
            raise ValueError("loc must contain two integer coordinates in the returned coordinateSpace")
        return {"windowId": window_id, "observationId": observation_id, "x": loc[0], "y": loc[1]}

    async def action(self, method, window_id, observation_id, loc=None, label=None, **options):
        if self.busy:
            raise ValueError("input_busy")
        arguments = self.resolve(window_id, observation_id, loc, label)
        keep = bool(options.get("keepObservation"))
        self.observation["uses"] += 1
        if not keep or self.observation["uses"] >= 1000:
            self.observation = None
        self.busy = True
        try:
            return await self.client.call(method, **arguments, **options)
        finally:
            self.busy = False

    async def pause(self):
        self.observation = None
        return await self.client.call("pause")

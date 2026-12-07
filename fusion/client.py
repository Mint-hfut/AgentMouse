"""One asynchronous, cancellable, self-healing connection to the AgentMouse worker."""
import asyncio
import json
import subprocess
import sys


class AgentMouseClient:
    def __init__(self, node, runtime):
        self.node, self.runtime = node, runtime
        self.process = None
        self.pending = {}
        self.sequence = 0
        self.start_lock = asyncio.Lock()
        self.reader = None

    async def _reset_worker(self):
        proc, reader = self.process, self.reader
        self.process = None
        self.reader = None
        if proc is not None and hasattr(proc, "kill"):
            try:
                if proc.returncode is None:
                    proc.kill()
                    await asyncio.wait_for(proc.wait(), 2)
            except Exception:
                pass
        if reader is not None and not reader.done():
            reader.cancel()
            try:
                await reader
            except BaseException:
                pass

    async def start(self):
        async with self.start_lock:
            dead = self.process is not None and (self.process.returncode is not None or (self.reader and self.reader.done()))
            if dead:
                # Reset real subprocesses so the very next call automatically spawns a healthy worker instead of bricking the session.
                if hasattr(self.process, "kill"):
                    await self._reset_worker()
                raise ValueError("worker_disconnected: previous worker exited and was reset; call again to reconnect (do not blindly retry uncertain input)")
            if self.process is None:
                self.process = await asyncio.create_subprocess_exec(
                    self.node, str(self.runtime / "fusion-worker.mjs"),
                    stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
                    limit=64 * 1024 * 1024, creationflags=subprocess.CREATE_NO_WINDOW,
                )
                self.reader = asyncio.create_task(self.read())

    async def read(self):
        proc = self.process
        try:
            while proc and proc.stdout:
                try:
                    line = await proc.stdout.readline()
                except ValueError as err:
                    # Oversized stdout chunk: log and keep reading instead of killing the worker connection.
                    sys.stderr.write(f"[agentmouse] stdout read error: {err}\n")
                    continue
                if not line:
                    break
                if not line.strip():
                    continue
                try:
                    result = json.loads(line)
                except json.JSONDecodeError as err:
                    sys.stderr.write(f"[agentmouse] ignored non-JSON worker line: {err}\n")
                    continue
                future = self.pending.pop(result.get("id"), None)
                if future and not future.done():
                    future.set_result(result)
        finally:
            for future in self.pending.values():
                if not future.done():
                    future.set_exception(RuntimeError("AgentMouse worker disconnected; action outcome may be unknown"))
            self.pending.clear()

    async def call(self, method, **arguments):
        await self.start()
        self.sequence += 1
        identity = self.sequence
        future = asyncio.get_running_loop().create_future()
        self.pending[identity] = future
        timeout = 45 if method in {"scroll_find", "drag"} else 30
        try:
            self.process.stdin.write((json.dumps({"id": identity, "method": method, **arguments}) + "\n").encode())
            await asyncio.wait_for(self.process.stdin.drain(), 5)
            response = await asyncio.wait_for(future, timeout)
            if not response.get("ok"):
                error = response.get("error", {})
                raise ValueError(f"{error.get('code')}: {error.get('message')}")
            return response["result"]
        except (BrokenPipeError, ConnectionError, RuntimeError) as error:
            if self.process is not None and hasattr(self.process, "kill"):
                await self._reset_worker()
            raise ValueError("worker_disconnected: worker reset after disconnect; call again to reconnect cleanly (do not retry uncertain input automatically)") from error
        except (asyncio.CancelledError, TimeoutError):
            if method in {"click", "drag", "scroll", "move", "hover", "type", "key", "scroll_find"}:
                try:
                    await asyncio.shield(self.call("pause"))
                except Exception:
                    pass
            raise
        finally:
            self.pending.pop(identity, None)
            if not future.done():
                future.cancel()

    async def close(self):
        if self.process:
            try:
                self.process.stdin.close()
            except Exception:
                pass
            try:
                await asyncio.wait_for(self.process.wait(), 8)
            except TimeoutError:
                self.process.kill()
                await self.process.wait()
            if self.reader:
                try:
                    await self.reader
                except BaseException:
                    pass
            self.process = None
            self.reader = None

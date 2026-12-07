"""Archipelago client for BioShock Remastered: bridges the AP server and the mod (named pipe Bs2Live)."""
from __future__ import annotations

import asyncio
import ctypes
import json
import os
from ctypes import wintypes
from pathlib import Path

import ModuleUpdate

ModuleUpdate.update()

from CommonClient import (ClientCommandProcessor, CommonContext, get_base_parser, gui_enabled, handle_url_arg,
                          logger, server_loop)
from NetUtils import ClientStatus
from Utils import async_start

from .Items import item_name_to_id
from .Locations import location_key_to_id

GAME = "BioShock"
PIPE = r"\\.\pipe\Bs2Live"

_K = ctypes.WinDLL("kernel32", use_last_error=True)
_INVALID = ctypes.c_void_p(-1).value
_K.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD,
                           wintypes.DWORD, wintypes.HANDLE]
_K.CreateFileW.restype = wintypes.HANDLE
_K.WriteFile.argtypes = [wintypes.HANDLE, wintypes.LPCVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD),
                         wintypes.LPVOID]
_K.WriteFile.restype = wintypes.BOOL
_K.ReadFile.argtypes = [wintypes.HANDLE, wintypes.LPVOID, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD),
                        wintypes.LPVOID]
_K.ReadFile.restype = wintypes.BOOL
_K.CloseHandle.argtypes = [wintypes.HANDLE]
_K.CloseHandle.restype = wintypes.BOOL


def pipe_call(payload: dict) -> dict:
    handle = _K.CreateFileW(PIPE, 0x80000000 | 0x40000000, 0, None, 3, 0, None)
    if not handle or handle == _INVALID:
        code = ctypes.get_last_error()
        return {"ok": False, "connected": False, "error": "game not running" if code == 2 else f"pipe {code}"}
    try:
        data = (json.dumps(payload, separators=(",", ":")) + "\n").encode("ascii")
        wrote = wintypes.DWORD()
        if not _K.WriteFile(handle, data, len(data), ctypes.byref(wrote), None):
            return {"ok": False, "connected": False, "error": "write failed"}
        buf = bytearray()
        one = ctypes.create_string_buffer(1)
        got = wintypes.DWORD()
        while len(buf) < 400000:
            if not _K.ReadFile(handle, one, 1, ctypes.byref(got), None) or got.value == 0:
                break
            if one.raw[:1] == b"\n":
                break
            if one.raw[:1] != b"\r":
                buf += one.raw[:1]
        if not buf:
            return {"ok": False, "connected": False, "error": "empty reply"}
        return json.loads(buf.decode("utf-8"))
    except (OSError, json.JSONDecodeError) as ex:
        return {"ok": False, "connected": False, "error": str(ex)}
    finally:
        _K.CloseHandle(handle)


ID_TO_NAME = {v: k for k, v in item_name_to_id.items()}


class BioShockCommandProcessor(ClientCommandProcessor):
    def _cmd_game(self) -> None:
        """Show the state of the bridge to BioShock."""
        report = pipe_call({"op": "poll"})
        if not report.get("ok"):
            self.output(report.get("error", "game not running"))
            return
        self.output(f"mod={report.get('mod')} scan={report.get('scan')} map={report.get('map') or '?'} "
                    f"tracked={report.get('tracked')} ticks={report.get('ticks')} "
                    f"pending={report.get('pending')} give_ok={report.get('give_ok')} "
                    f"give_fail={report.get('give_fail')}")

    def _cmd_goal(self) -> None:
        """Force the goal (if automatic detection of Fontaine failed)."""
        self.ctx.force_goal = True
        self.output("Goal forced.")


class BioShockContext(CommonContext):
    command_processor = BioShockCommandProcessor
    game = GAME
    items_handling = 0b111

    def __init__(self, server_address, password):
        super().__init__(server_address, password)
        self.granted = 0
        self.identity = None
        self.grant_table: dict[str, list] = {}
        self.scope_mask = 0xFF
        self.strip = True
        self.shop_prices: dict[str, int] = {}
        self.force_goal = False
        self.cfg_sent = False
        self.last_report: dict = {}

    def make_gui(self):
        from kvui import GameManager

        class Manager(GameManager):
            base_title = "BioShock Remastered Archipelago"

        return Manager

    async def server_auth(self, password_requested: bool = False):
        if password_requested and not self.password:
            await super().server_auth(password_requested)
        await self.get_username()
        await self.send_connect()

    def on_package(self, cmd: str, args: dict):
        if cmd == "Connected":
            identity = (self.server_seed_name, self.team, self.slot)
            if identity != self.identity:
                self.identity = identity
                self.granted = 0
                self.finished_game = False
                self.load_progress()
            slot = args.get("slot_data") or {}
            self.grant_table = {str(k): v for k, v in (slot.get("grant") or {}).items()}
            self.scope_mask = int(slot.get("scope_mask", 0xFF))
            self.strip = bool(slot.get("strip_vanilla", True))
            self.shop_prices = {str(k): int(v) for k, v in (slot.get("shop_prices") or {}).items()}
            self.cfg_sent = False
            logger.info("Connected, slot %s", self.slot)

    def progress_path(self) -> Path:
        raw = self.server_seed_name or "seed"
        clean = "".join(ch if ch.isalnum() or ch in "-_" else "_" for ch in raw)[:40]
        folder = Path(os.environ.get("LOCALAPPDATA", ".")) / "bs1ap"
        folder.mkdir(parents=True, exist_ok=True)
        return folder / f"{clean}-{self.slot}.json"

    def load_progress(self) -> None:
        path = self.progress_path()
        if path.exists():
            try:
                self.granted = int(json.loads(path.read_text(encoding="utf-8")).get("granted", 0))
            except (OSError, json.JSONDecodeError, ValueError):
                pass

    def save_progress(self) -> None:
        if self.slot is None:
            return
        path = self.progress_path()
        tmp = path.with_suffix(".tmp")
        tmp.write_text(json.dumps({"granted": self.granted, "seed": self.server_seed_name, "slot": self.slot}),
                       encoding="utf-8")
        os.replace(tmp, path)

    async def flush_grants(self) -> None:
        if self.slot is None:
            return
        while self.granted < len(self.items_received):
            item = self.items_received[self.granted]
            kind, cls, amount = (self.grant_table.get(str(item.item)) or ["none", "", 0])
            name = ID_TO_NAME.get(item.item, str(item.item))
            if "|" in cls:
                chain = cls.split("|")
                nth = sum(1 for other in self.items_received[:self.granted] if other.item == item.item)
                cls = chain[min(nth, len(chain) - 1)]
            if kind == "trap":
                kind = cls
            report = self.last_report
            if kind != "none" and not (report.get("player") and report.get("map")):
                break
            result = await asyncio.to_thread(
                pipe_call, {"op": "grant", "kind": kind, "name": cls, "amount": int(amount)})
            if result.get("ok"):
                logger.info("Received %s", name)
            elif result.get("error") == "class":
                logger.warning("%s: class '%s' not found in game (ignored)", name, cls)
            else:
                break
            self.granted += 1
        self.save_progress()


async def game_watcher(ctx: BioShockContext):
    while not ctx.exit_event.is_set():
        try:
            await asyncio.wait_for(ctx.watcher_event.wait(), 1.0)
        except asyncio.TimeoutError:
            pass
        ctx.watcher_event.clear()
        if ctx.exit_event.is_set() or ctx.slot is None:
            continue
        report = await asyncio.to_thread(pipe_call, {"op": "poll"})
        ctx.last_report = report
        if not report.get("ok") or int(report.get("proto") or 0) < 5:
            continue
        if not ctx.cfg_sent:
            res = await asyncio.to_thread(
                pipe_call, {"op": "cfg", "scope": ctx.scope_mask, "strip": 1 if ctx.strip else 0})
            ctx.cfg_sent = bool(res.get("ok"))
            for key, price in ctx.shop_prices.items():
                if not ctx.cfg_sent:
                    break
                map_name, _, path = key.partition("|")
                await asyncio.to_thread(pipe_call, {"op": "price", "map": map_name, "path": path, "cost": price})
        for check in report.get("checks") or []:
            loc_id = location_key_to_id.get((check.get("map", ""), check.get("path", "")))
            if loc_id is not None and loc_id in ctx.missing_locations:
                await ctx.check_locations({loc_id})
                logger.info("Check %s %s", check.get("map"), check.get("path"))
            await asyncio.to_thread(pipe_call, {"op": "ack", "map": check.get("map", ""), "path": check.get("path", "")})
        await ctx.flush_grants()
        if (report.get("victory") or ctx.force_goal) and not ctx.finished_game:
            ctx.finished_game = True
            await ctx.send_msgs([{"cmd": "StatusUpdate", "status": ClientStatus.CLIENT_GOAL}])
            logger.info("Goal reached: Fontaine defeated")


def launch(*launch_args: str):
    async def main():
        args = parser.parse_args(launch_args)
        args = handle_url_arg(args, parser)
        ctx = BioShockContext(args.connect, args.password)
        ctx.auth = args.name
        ctx.server_task = asyncio.create_task(server_loop(ctx), name="server loop")
        watcher = asyncio.create_task(game_watcher(ctx), name="bioshock")
        if gui_enabled:
            ctx.run_gui()
        ctx.run_cli()
        await ctx.exit_event.wait()
        ctx.server_address = None
        await watcher
        await ctx.shutdown()

    parser = get_base_parser(description="Client Archipelago BioShock Remastered.")
    parser.add_argument("--name", default=None, help="Nom du slot.")
    parser.add_argument("url", nargs="?", help="archipelago://user:pass@host:port")
    import colorama
    colorama.just_fix_windows_console()
    asyncio.run(main())
    colorama.deinit()

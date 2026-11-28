"""Authoring front-end state. All timeline mutations and samples run in the external core."""
from __future__ import annotations
import hashlib
from datetime import datetime, timezone
import json
import tempfile
import uuid
from pathlib import Path
from .core_bridge import AnimationCoreClient, CoreBridgeError


class CoreAuthoringSession:
    def __init__(self, client: AnimationCoreClient, project: Path):
        self.client = client
        self.temp = tempfile.TemporaryDirectory(prefix="bile-core-authoring-")
        self.root = Path(self.temp.name)
        self.portable_input = project.name.lower().endswith(".wc4anim.zip")
        self.current = self.root / "initial.wc4anim.json"
        try:
            if self.portable_input:
                project = client.unpack_project(project, self.root / "assets")
            client.save_as(project, self.current)
            advertised = client.probe().get("editCapabilities", [])
            self.edit_capabilities = frozenset(x for x in advertised if isinstance(x, str)) if isinstance(advertised, list) else frozenset()
        except Exception:
            self.temp.cleanup()
            raise
        self.saved = self.current
        self.undo_stack: list[Path] = []
        self.redo_stack: list[Path] = []
        self.recovery_dir = None
        self.recovery_count = 0
        self.recovery_status = "Recovery off"

    @property
    def project(self) -> dict:
        return json.loads(self.current.read_text(encoding="utf-8"))

    def edit(self, operations: list[dict]) -> None:
        ident = uuid.uuid4().hex
        batch = self.root / (ident + ".json")
        output = self.root / (ident + ".wc4anim.json")
        batch.write_text(json.dumps({"schema": "WC4SpriteAuthoringBatch/v1", "operations": operations},
                                    ensure_ascii=False, allow_nan=False), encoding="utf-8")
        try:
            self.client.edit(self.current, batch, output)
        finally:
            batch.unlink(missing_ok=True)
        discarded = self.undo_stack[:-49] if len(self.undo_stack) >= 50 else []
        discarded += self.redo_stack
        self.undo_stack.append(self.current)
        self.undo_stack = self.undo_stack[-50:]
        self.redo_stack.clear()
        self.current = output
        for path in discarded:
            if path != self.current and path not in self.undo_stack:
                path.unlink(missing_ok=True)

    def undo(self) -> None:
        if self.undo_stack:
            self.redo_stack.append(self.current)
            self.current = self.undo_stack.pop()

    def redo(self) -> None:
        if self.redo_stack:
            self.undo_stack.append(self.current)
            self.current = self.redo_stack.pop()

    def enable_recovery(self, directory: Path):
        directory = directory.resolve(strict=True)
        if not directory.is_dir() or directory == self.root or self.root in directory.parents:
            raise CoreBridgeError("Choose an existing persistent recovery directory.")
        self.recovery_dir = directory
        self.recovery_count = 0
        return self.checkpoint()

    def disable_recovery(self):
        self.recovery_dir = None
        self.recovery_status = "Recovery off · existing archives preserved"

    def checkpoint(self):
        """Write a new validated portable archive, never mark the project saved."""
        if self.recovery_dir is None:
            return self.recovery_status
        if self.recovery_count >= 20:
            self.recovery_status = "Recovery paused after 20 archives; re-enable to continue"
            return self.recovery_status
        name = datetime.now(timezone.utc).strftime("recovery-%Y%m%d-%H%M%S-") + uuid.uuid4().hex + ".wc4anim.zip"
        target = self.recovery_dir / name
        try:
            self.client.pack_project(self.current, target)
        except Exception as exc:
            self.recovery_status = "Recovery failed: " + str(exc)
            return self.recovery_status
        self.recovery_count += 1
        self.recovery_status = f"Recovery {self.recovery_count}/20 · {target.name}"
        return self.recovery_status

    def sample(self, action: str, frame: int) -> dict:
        return self.client.sample(self.current, action, frame)

    @property
    def dirty(self) -> bool:
        return self.saved != self.current

    def save_as(self, output: Path) -> str:
        if self.portable_input:
            raise CoreBridgeError("Save as a portable archive; this session's atlas is temporary.")
        result = self.client.save_as(self.current, output)
        self.saved = self.current
        return result

    def save_portable(self, output: Path) -> str:
        result = self.client.pack_project(self.current, output)
        self.saved = self.current
        return result

    def plan(self) -> dict:
        output = self.root / (uuid.uuid4().hex + ".plan.json")
        self.client.execute("sprite-plan", self.current, output)
        try:
            result = json.loads(output.read_text(encoding="utf-8"))
            if result.get("schema") != "WC4SpriteTimelineResearch/v1":
                raise CoreBridgeError("Invalid preview plan.")
            return result
        finally:
            output.unlink()

    def close(self) -> None:
        self.temp.cleanup()


def verified_atlas_bytes(sample: dict) -> bytes:
    data = Path(sample["atlasPng"]).read_bytes()
    if hashlib.sha256(data).hexdigest() != sample["atlasPngSha256"]:
        raise CoreBridgeError("Atlas changed after sampling.")
    return data

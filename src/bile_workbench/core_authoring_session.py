"""Authoring front-end state. All timeline mutations and samples run in the external core."""
from __future__ import annotations
import hashlib
import io
from contextlib import contextmanager
from PIL import Image
from datetime import datetime, timezone
import json
import tempfile
import uuid
from pathlib import Path
from .core_bridge import AnimationCoreClient, CoreBridgeError


@contextmanager
def prepared_sprite_pngs(images, parent):
    """Normalize static RGB/palette/grayscale PNG input to RGBA8 in owned scratch."""
    if not 1 <= len(images) <= 256:
        raise CoreBridgeError("Choose 1–256 static PNG sprites.")
    with tempfile.TemporaryDirectory(prefix="sprite-input-", dir=parent) as temp:
        paths = []
        names = set()
        total = 0
        for path in images:
            path = Path(path)
            if path.suffix.lower() != ".png" or path.stem in names:
                raise CoreBridgeError("Only uniquely named PNG sprites are accepted.")
            names.add(path.stem)
            with path.open("rb") as stream:
                data = stream.read(128 * 1024 * 1024 + 1)
            if len(data) > 128 * 1024 * 1024:
                raise CoreBridgeError("PNG exceeds the input byte budget.")
            with Image.open(io.BytesIO(data)) as image:
                if image.format != "PNG" or getattr(image, "is_animated", False) or getattr(image, "n_frames", 1) != 1:
                    raise CoreBridgeError("Only static PNG images are accepted.")
                if image.mode not in ("1", "L", "LA", "P", "RGB", "RGBA"):
                    raise CoreBridgeError("Unsupported source pixel depth.")
                if data[24] not in (1, 2, 4, 8):
                    raise CoreBridgeError("Only source PNGs up to 8 bits per channel are supported.")
                w, h = image.size
                total += w * h
                if not (1 <= w <= 4096 and 1 <= h <= 4096 and total <= 32_000_000):
                    raise CoreBridgeError("Sprite pixel budget exceeded.")
                # Keep already-qualified static RGBA8 bytes so the strict core still validates them.
                target = Path(temp) / (path.stem + ".png")
                if data[24:29] == bytes((8, 6, 0, 0, 0)):
                    target.write_bytes(data)
                else:
                    rgba = image.convert("RGBA")
                    # Authoring input normalizes colour samples; source metadata is not copied.
                    rgba.info.clear()
                    rgba.save(target, format="PNG")
                paths.append(target)
        yield paths


class CoreAuthoringSession:
    def __init__(self, client: AnimationCoreClient, project: Path | None, new_inputs=None):
        self.client = client
        self.temp = tempfile.TemporaryDirectory(prefix="bile-core-authoring-")
        self.portable_input = project is None or project.name.lower().endswith(".wc4anim.zip")
        self.atlas_revisions = 0
        try:
            # Windows can return a short-name alias for TEMP; use the same
            # canonical base as the resolved export and atlas paths.
            self.root = Path(self.temp.name).resolve(strict=True)
            self.current = self.root / "initial.wc4anim.json"
            if project is None:
                with prepared_sprite_pngs(list(new_inputs or []), self.root) as inputs:
                    project = client.edit_atlas(None, inputs, self.root / "assets")
            elif self.portable_input:
                project = client.unpack_project(project, self.root / "assets")
            client.save_as(project, self.current)
            info = client.probe()
            self.atlas_enabled = "sprite-atlas" in info["commands"]
            self.preflight_enabled = "sprite-preflight" in info["commands"]
            self.bundle_verify_enabled = "sprite-verify-bundle" in info["commands"]
            advertised = info.get("editCapabilities", [])
            self.edit_capabilities = frozenset(x for x in advertised if isinstance(x, str)) if isinstance(advertised, list) else frozenset()
        except Exception:
            self.temp.cleanup()
            raise
        self.saved = None if new_inputs is not None else self.current
        self.undo_stack: list[Path] = []
        self.redo_stack: list[Path] = []
        self._preview_cache = None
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
        self._accept_snapshot(output)

    def edit_atlas(self, images: list[Path], replace=False):
        if not self.atlas_enabled:
            raise CoreBridgeError("Atlas editing requires a newer core.")
        if self.atlas_revisions >= 8:
            raise CoreBridgeError("Atlas revision limit reached. Save portable and reopen to continue.")
        with prepared_sprite_pngs(images, self.root) as inputs:
            output = self.client.edit_atlas(self.current, inputs, self.root / ("atlas-" + uuid.uuid4().hex), replace)
        self.atlas_revisions += 1
        self._accept_snapshot(output)

    def _accept_snapshot(self, output: Path):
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

    @property
    def needs_portable_save(self):
        return self.portable_input or any(self.root in Path(self.project[k]).resolve().parents for k in ("AtlasXml", "AtlasPng"))

    def save_as(self, output: Path) -> str:
        if self.needs_portable_save:
            raise CoreBridgeError("Save as a portable archive; this session's atlas is temporary.")
        result = self.client.save_as(self.current, output)
        self.saved = self.current
        return result

    def save_portable(self, output: Path) -> str:
        result = self.client.pack_project(self.current, output)
        self.saved = self.current
        return result

    def preflight(self):
        return self.client.preflight(self.current)

    def export(self, command, output: Path, donor: Path | None = None):
        if command not in ("sprite-plan", "sprite-bin", "sprite-zip"):
            raise CoreBridgeError("Unsupported export.")
        if output.exists() or output.is_symlink():
            raise CoreBridgeError("Choose a new output file, not a symbolic link.")
        output = output.resolve()
        if self.root == output or self.root in output.parents:
            raise CoreBridgeError("Choose a persistent export directory.")
        self.preflight()
        result = self.client.execute(command, self.current, output, donor)
        if not output.is_file():
            raise CoreBridgeError("Core did not produce the requested output.")
        with output.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        if not result.startswith("SHA-256: " + digest + ";"):
            raise CoreBridgeError("Export hash readback mismatch.")
        if command == "sprite-zip" and self.bundle_verify_enabled:
            self.client.verify_bundle(output)
        return result

    def preview_frames(self, action: str):
        # A snapshot change (including undo/redo) invalidates the cached core plan.
        key = (self.current, action)
        if self._preview_cache is None or self._preview_cache[0] != key:
            plan = self.plan()
            frames = next(a["frames"] for a in plan["actions"] if a["name"] == action)
            self._preview_cache = (key, frames)
        return self._preview_cache[1]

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

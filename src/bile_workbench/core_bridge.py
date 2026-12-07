"""Versioned BILE Studio CLI client."""
from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
from pathlib import Path

SCHEMA = "WC4AnimationStudioCli/v1"
PROJECT_SCHEMA = "WC4SpriteTimelineAuthoring/v1"
DONOR_SHA256 = "4335d1f179b1274d23595dd0027cf995f279b88f52d0391c790228032ba8e3b2"
PROFILE_SHA256 = "26904d18d9ca3a9c32e40626665ee3d25a5de9cad2bce806c4e7800adbeec7c9"
COMMANDS = frozenset(("sprite-validate", "sprite-plan", "sprite-bin", "sprite-zip"))


class CoreBridgeError(RuntimeError):
    pass


def configured_core_executable() -> str:
    """Use an explicitly configured executable without searching PATH or the project."""
    return os.environ.get("BILE_CORE_CLI", "")


class AnimationCoreClient:
    def __init__(self, executable: Path):
        self.executable = executable.resolve(strict=True)
        if not self.executable.is_file() or self.executable.name.lower() not in (
            "wc4.animationstudio.cli.exe", "wc4.animationstudio.cli", "wc4.animationstudio.cli.dll"
        ):
            raise CoreBridgeError("Select the trusted BILE Studio CLI executable or managed assembly.")

    def _run(self, *args: str) -> str:
        command = [str(self.executable), *args]
        if self.executable.suffix.lower() == ".dll":
            runtime = shutil.which("dotnet")
            if runtime is None:
                raise CoreBridgeError("Install the .NET 8 runtime and make dotnet available on PATH.")
            command.insert(0, runtime)
        try:
            completed = subprocess.run(
                command, cwd=self.executable.parent,
                stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8",
                errors="replace", timeout=120, shell=False,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
        except (OSError, subprocess.TimeoutExpired) as exc:
            raise CoreBridgeError(str(exc)) from exc
        if completed.returncode != 0:
            raise CoreBridgeError((completed.stderr or completed.stdout or "Core failed").strip())
        return completed.stdout.strip()

    def probe(self) -> dict:
        try:
            info = json.loads(self._run("sprite-api"))
            if (not isinstance(info, dict) or info.get("schema") != SCHEMA
                or info.get("projectSchema") != PROJECT_SCHEMA
                or info.get("nativeCompatibility") != "Unknown"
                or info.get("donorSha256") != DONOR_SHA256
                or not COMMANDS.issubset(info.get("commands", []))):
                raise CoreBridgeError("Unsupported or unqualified core protocol.")
            return info
        except (ValueError, TypeError) as exc:
            raise CoreBridgeError("Invalid core protocol response.") from exc

    def create(self, atlas_xml: Path, atlas_png: Path, output: Path) -> str:
        self._require("sprite-new")
        return self._run("sprite-new", str(atlas_xml.resolve(strict=True)), str(atlas_png.resolve(strict=True)), self._new_project_target(output))

    def edit(self, project: Path, batch: Path, output: Path) -> str:
        self._require("sprite-edit")
        return self._run("sprite-edit", str(project.resolve(strict=True)), str(batch.resolve(strict=True)), self._new_project_target(output))

    def extract_profile(self, donor: Path, output: Path) -> str:
        self._require("sprite-profile")
        if output.exists() or output.is_symlink() or output.suffix.lower() != ".json":
            raise CoreBridgeError("Select a new profile JSON target.")
        return self._run("sprite-profile", str(donor.resolve(strict=True)), str(output.resolve()))

    def sample(self, project: Path, action: str, frame: int) -> dict:
        self._require("sprite-sample")
        data = json.loads(self._run("sprite-sample", str(project.resolve(strict=True)), action, str(frame)))
        if data.get("schema") != "WC4SpriteFrameSample/v1" or data.get("action") != action or data.get("frame") != frame:
            raise CoreBridgeError("Unexpected frame sample.")
        return data

    def save_as(self, project: Path, output: Path) -> str:
        self._require("sprite-save")
        return self._run("sprite-save", str(project.resolve(strict=True)), self._new_project_target(output))

    def import_bile(self, source: Path, atlas_xml: Path, atlas_png: Path, output: Path, clips: list[str]) -> str:
        self._require("sprite-import")
        if not clips or len(clips) > 256:
            raise CoreBridgeError("Select 1–256 named clips.")
        return self._run("sprite-import", str(source.resolve(strict=True)), str(atlas_xml.resolve(strict=True)),
                         str(atlas_png.resolve(strict=True)), self._new_project_target(output), *clips)

    def pack_project(self, project: Path, output: Path) -> str:
        self._require("sprite-pack-project")
        if output.exists() or output.is_symlink() or not output.name.lower().endswith(".wc4anim.zip"):
            raise CoreBridgeError("Choose a new .wc4anim.zip archive.")
        return self._run("sprite-pack-project", str(project.resolve(strict=True)), str(output.resolve()))

    def unpack_project(self, archive: Path, directory: Path) -> Path:
        self._require("sprite-unpack-project")
        if directory.exists() or directory.is_symlink():
            raise CoreBridgeError("Choose a new project directory.")
        target = directory.resolve()
        result = Path(self._run("sprite-unpack-project", str(archive.resolve(strict=True)), str(target)))
        if result.resolve() != target / "project.wc4anim.json" or not result.is_file():
            raise CoreBridgeError("Unexpected extracted project path.")
        return result

    def edit_atlas(self, project: Path | None, images: list[Path], directory: Path, replace=False) -> Path:
        self._require("sprite-atlas")
        if not 1 <= len(images) <= 256 or directory.exists() or directory.is_symlink():
            raise CoreBridgeError("Choose 1–256 PNGs and a new atlas directory.")
        if project is None and replace:
            raise CoreBridgeError("New projects cannot replace sprites.")
        target = directory.resolve()
        source = "--new" if project is None else str(project.resolve(strict=True))
        result = Path(self._run("sprite-atlas", source, "replace" if replace else "add",
                                str(target), *(str(image.resolve(strict=True)) for image in images)))
        if result.resolve() != target / "project.wc4anim.json" or not result.is_file():
            raise CoreBridgeError("Unexpected atlas project path.")
        return result

    def _require(self, command: str) -> None:
        if command not in self.probe()["commands"]:
            raise CoreBridgeError("Installed core lacks " + command + "; use a newer compatible local SDK.")

    @staticmethod
    def _new_project_target(output: Path) -> str:
        if output.exists() or output.is_symlink() or not output.name.lower().endswith(".wc4anim.json"):
            raise CoreBridgeError("Choose a new .wc4anim.json target.")
        return str(output.resolve())

    def verify_bundle(self, path: Path) -> dict:
        self._require("sprite-verify-bundle")
        data = json.loads(self._run("sprite-verify-bundle", str(path.resolve(strict=True))))
        if (data.get("schema") != "WC4SpriteBundleIntegrity/v1" or data.get("integrity") != "Passed"
                or data.get("nativeCompatibility") != "Unknown" or data.get("verifiedFiles") != 4):
            raise CoreBridgeError("Unexpected resource bundle integrity report.")
        return data

    def preflight(self, project: Path) -> dict:
        self._require("sprite-preflight")
        data = json.loads(self._run("sprite-preflight", str(project.resolve(strict=True))))
        if (data.get("schema") != "WC4SpritePreflight/v1" or data.get("authoringValidation") != "Passed"
                or data.get("nativeCompatibility") != "Unknown"):
            raise CoreBridgeError("Unexpected preflight report.")
        return data

    def execute(self, command: str, project: Path, output: Path | None = None,
                donor: Path | None = None) -> str:
        if command not in COMMANDS:
            raise CoreBridgeError("Unsupported command.")
        info = self.probe()
        project = project.resolve(strict=True)
        if not project.is_file() or not project.name.lower().endswith(".wc4anim.json"):
            raise CoreBridgeError("Select an Animation Studio authoring project.")
        if command == "sprite-validate":
            return self._run(command, str(project))
        suffix = {"sprite-plan": ".json", "sprite-bin": ".bin", "sprite-zip": ".zip"}[command]
        if output is None or output.exists() or output.is_symlink() or output.suffix.lower() != suffix:
            raise CoreBridgeError("Select a new output file of the requested type.")
        if command == "sprite-plan":
            return self._run(command, str(project), str(output.resolve()))
        if donor is None:
            raise CoreBridgeError("Exact external research donor required.")
        donor = donor.resolve(strict=True)
        digest = hashlib.sha256(donor.read_bytes()).hexdigest()
        allowed = {DONOR_SHA256}
        if info.get("donorProfileSha256") == PROFILE_SHA256:
            allowed.add(PROFILE_SHA256)
        if digest not in allowed:
            raise CoreBridgeError("Donor/profile is not qualified.")
        return self._run(command, str(project), str(donor), str(output.resolve()))

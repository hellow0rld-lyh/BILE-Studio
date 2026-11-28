"""Opt-in, versioned Animation Studio CLI consumer. No WC4 source dependency."""
from __future__ import annotations

import hashlib
import json
import subprocess
from pathlib import Path

SCHEMA = "WC4AnimationStudioCli/v1"
PROJECT_SCHEMA = "WC4SpriteTimelineAuthoring/v1"
DONOR_SHA256 = "4335d1f179b1274d23595dd0027cf995f279b88f52d0391c790228032ba8e3b2"
COMMANDS = frozenset(("sprite-validate", "sprite-plan", "sprite-bin", "sprite-zip"))


class CoreBridgeError(RuntimeError):
    pass


class AnimationCoreClient:
    def __init__(self, executable: Path):
        self.executable = executable.resolve(strict=True)
        if not self.executable.is_file() or self.executable.name.lower() != "wc4.animationstudio.cli.exe":
            raise CoreBridgeError("Select the trusted Animation Studio CLI executable, not a project or script.")

    def _run(self, *args: str) -> str:
        try:
            completed = subprocess.run(
                [str(self.executable), *args], cwd=self.executable.parent,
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

    def execute(self, command: str, project: Path, output: Path | None = None,
                donor: Path | None = None) -> str:
        if command not in COMMANDS:
            raise CoreBridgeError("Unsupported command.")
        self.probe()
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
        if hashlib.sha256(donor.read_bytes()).hexdigest() != DONOR_SHA256:
            raise CoreBridgeError("Donor is not the qualified research donor.")
        return self._run(command, str(project), str(donor), str(output.resolve()))

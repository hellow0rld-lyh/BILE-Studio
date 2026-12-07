# SPDX-License-Identifier: GPL-3.0-only

"""Check tracked source, reachable history, license texts and .NET project boundaries."""

import hashlib
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]
MIT_BASE = "4b5210459f6b5b13ee8fff54d13867292dc4a7b0"
MIT_RELEASE = "7d3bf2166f0474372e28efb1d961f36d66cd0b70"
GPL_SHA256 = "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"
EXCLUDED_DIRS = {
    "bin", "obj", "dist", "build", "sample_assets", "cross_game_assets",
    "gog3", "apktool_out", "local-evidence", "_local_assets", "reports",
}
EXCLUDED_EXTENSIONS = {
    ".apk", ".aab", ".dex", ".so", ".dll", ".exe", ".keystore", ".jks",
    ".pfx", ".p12", ".pem", ".key", ".cer", ".crt", ".der", ".bin", ".bile",
    ".atlas", ".skel", ".sav", ".png", ".dds", ".webp", ".jpg", ".jpeg",
    ".zip", ".7z", ".tar", ".gz",
}
SECRET = re.compile(
    rb"-----BEGIN (?:ENCRYPTED |RSA |EC |OPENSSH |DSA )?PRIVATE KEY-----"
    rb"|(?:gh[pousr]_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{70,})"
    rb"|(?:AKIA|ASIA)[A-Z0-9]{16}",
)
PRIVATE_CODE = re.compile(
    r"\b(?:OriginalAnimationAssetLoader|WC4_ORIGINAL_ASSETS_ROOT|WC4\.Runtime\.Data)\b"
    r"|[A-Za-z]:[\\/](?:Users|Windows)[\\/]",
    re.IGNORECASE,
)


def git(*arguments, data=None):
    return subprocess.run(
        ["git", *arguments], cwd=ROOT, input=data, capture_output=True, check=True
    ).stdout


def tracked_files():
    for entry in git("ls-files", "-z", "--stage").split(b"\0"):
        if entry:
            metadata, path = entry.split(b"\t", 1)
            mode, oid, stage = metadata.decode().split()
            if stage != "0":
                raise ValueError(f"Unmerged index entry: {path.decode()}")
            yield mode, oid, path.decode()


def history_files():
    for commit in git("rev-list", "--all").decode().splitlines():
        for entry in git("ls-tree", "-rz", commit).split(b"\0"):
            if entry:
                metadata, path = entry.split(b"\t", 1)
                mode, _, oid = metadata.decode().split()
                yield mode, oid, path.decode()


def inspect_blobs(objects):
    data = "".join(f"{oid}\n" for oid in objects).encode()
    output = git("cat-file", "--batch", data=data)
    position = 0
    for oid, paths in objects.items():
        end = output.index(b"\n", position)
        found, kind, length = output[position:end].decode().split()
        if found != oid or kind != "blob":
            raise ValueError(f"Unexpected Git object for {paths[0]}")
        length = int(length)
        start = end + 1
        content = output[start:start + length]
        position = start + length + 1
        if length > 2 * 1024 * 1024 or b"\0" in content:
            raise ValueError(f"Unexpected binary or oversized blob: {paths[0]}")
        try:
            text = content.decode("utf-8-sig")
        except UnicodeDecodeError as exc:
            raise ValueError(f"Expected UTF-8 source or documentation: {paths[0]}") from exc
        if SECRET.search(content):
            raise ValueError(f"Possible credential in {paths[0]}")
        for path in paths:
            if path.startswith("dotnet/") and path.endswith((".cs", ".xaml", ".csproj", ".props")):
                if PRIVATE_CODE.search(text):
                    raise ValueError(f"Private loader or host path in {path}")
                if path.endswith((".cs", ".xaml")) and "SPDX-License-Identifier: GPL-3.0-only" not in text:
                    raise ValueError(f"Missing GPL-3.0-only source notice in {path}")


def check_project_boundary(paths):
    dotnet = ROOT / "dotnet"
    for path in paths:
        if not path.startswith("dotnet/") or not path.endswith((".csproj", ".props", ".targets")):
            continue
        project = ROOT / path
        for element in ET.parse(project).iter():
            if element.tag not in {"ProjectReference", "Compile", "Import", "EmbeddedResource"}:
                continue
            value = element.get("Include") or element.get("Project")
            if value is None:
                continue
            reference = (project.parent / value.replace("\\", "/")).resolve()
            if not reference.is_relative_to(dotnet) or reference.relative_to(ROOT).as_posix() not in paths:
                raise ValueError(f"Reference must point to tracked .NET source: {path}: {value}")


def main():
    git("merge-base", "--is-ancestor", MIT_BASE, "HEAD")
    git("merge-base", "--is-ancestor", MIT_RELEASE, MIT_BASE)
    original_mit = git("show", f"{MIT_BASE}:LICENSE").replace(b"\r\n", b"\n")
    current_mit = (ROOT / "LICENSES" / "MIT.txt").read_bytes().replace(b"\r\n", b"\n")
    if current_mit != original_mit:
        raise ValueError("Legacy MIT copyright and license must match the imported commit")
    gpl = (ROOT / "LICENSE").read_bytes().replace(b"\r\n", b"\n")
    if hashlib.sha256(gpl).hexdigest() != GPL_SHA256:
        raise ValueError("Expected verbatim GNU GPL version 3 text")

    tracked = list(tracked_files())
    objects = {}
    for mode, oid, name in set(tracked).union(history_files()):
        path = PurePosixPath(name.lower())
        if (mode not in {"100644", "100755"} or set(path.parts) & EXCLUDED_DIRS
                or path.suffix in EXCLUDED_EXTENSIONS):
            raise ValueError(f"Excluded Git path or mode: {name}")
        objects.setdefault(oid, []).append(name)
    inspect_blobs(objects)
    check_project_boundary({path for _, _, path in tracked})
    print(f"License, source boundary and history checks passed ({len(tracked)} paths, {len(objects)} blobs).")


if __name__ == "__main__":
    try:
        main()
    except (OSError, subprocess.CalledProcessError, ValueError, ET.ParseError) as error:
        sys.exit(str(error))

from __future__ import annotations

import hashlib
import sys
import tempfile
import zipfile
from pathlib import Path

from sailwind_mod_sync.library.extract import normalize_plugin_archive


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def packaged_runtime_files(package: Path) -> tuple[dict[str, str], list[str]]:
    files: dict[str, str] = {}
    unsupported: list[str] = []
    with zipfile.ZipFile(package) as archive:
        for info in archive.infolist():
            name = info.filename.replace("\\", "/")
            if info.is_dir() or not name.lower().startswith("bepinex/"):
                continue
            prefix = "bepinex/plugins/"
            if not name.lower().startswith(prefix):
                unsupported.append(name)
                continue
            files[name[len(prefix):]] = digest(archive.read(info))
    return files, unsupported


def main() -> int:
    if len(sys.argv) != 2:
        raise SystemExit("usage: check_package.py PACKAGE")
    package = Path(sys.argv[1]).resolve()
    expected, unsupported = packaged_runtime_files(package)
    if unsupported:
        print(f"FAIL: package has {len(unsupported)} runtime file(s) outside BepInEx/plugins")
        return 1
    if not expected:
        raise SystemExit("FAIL: package has no BepInEx runtime files")

    with tempfile.TemporaryDirectory(prefix="modprofiler-modsync-", dir=package.parent) as temporary:
        imported = Path(temporary) / "imported"
        normalize_plugin_archive(package, imported)
        missing = [
            relative
            for relative, expected_hash in expected.items()
            if not (imported / relative).is_file()
            or digest((imported / relative).read_bytes()) != expected_hash
        ]
        if missing:
            print(f"FAIL: Mod Sync dropped or relocated {len(missing)} packaged runtime file(s)")
            return 1

    print(f"PASS: Mod Sync preserved all {len(expected)} packaged runtime file(s) at their required paths")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

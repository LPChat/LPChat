"""Builds the plugin from this source and packs it: a folder with the plugin and the licences, and the same as a ZIP.

    python packaging/build.py [FOLDER]     FOLDER: where to put them. Default: dist

Needs Python, Node.js, the .NET SDK that global.json names (LPCHAT_SDK: its folder, if it isn't the one that is
installed), and Dalamud as XIVLauncher puts it on this PC. Everything else comes from nuget.org, and has to be what
packages.lock.json says.

The plugin only starts if it is signed, and it knows the key by the public half in packaging/release-key.pem. Whoever
builds it needs a key of their own. Delete that file, then:

    node packaging/sign.mjs new-key FILE     makes one. FILE: outside of this folder

LPCHAT_RELEASE_KEY has to name that FILE while this runs. Without it the package isn't signed.
"""

import os
import re
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

R = Path(__file__).resolve().parent.parent
VERSION = re.search(r"<Version>([\d.]+)\.0</Version>", (R / "Directory.Build.props").read_text(encoding="utf-8"))[1]
SDK = os.environ.get("LPCHAT_SDK")


def run(*cmd):
    subprocess.run([str(c) for c in cmd], cwd=R, env=os.environ | ({"DOTNET_ROOT": SDK} if SDK else {}), check=True)


def main(target):
    dotnet = Path(SDK) / "dotnet.exe" if SDK else "dotnet"
    for project in ("src/LPChat.Core", "src/LPChat"):  # the first one brings what builds the second
        run(dotnet, "restore", project, "--locked-mode", "-v", "q")
    run(dotnet, "build", "src/LPChat", "-c", "Release", "-v", "q", "--no-restore")

    out = target / f"LPChat-{VERSION}"
    shutil.rmtree(out, ignore_errors=True)
    skip = shutil.ignore_patterns("*.pdb", "runtimes", "latest.zip", "LPChat")
    shutil.copytree(R / "src/LPChat/bin/Release", out / "plugin", ignore=skip)
    shutil.copy(R / "README.md", out / "README.md")
    for place in (out, out / "plugin"):  # through a plugin list people get only the folder "plugin"
        shutil.copytree(R / "packaging/licences", place / "licences")
        shutil.copy(R / "LICENSE", place / "LICENSE")
    if signed := bool(os.environ.get("LPCHAT_RELEASE_KEY")):
        run("node", "packaging/sign.mjs", "sign", out)
    else:
        print("Not signed, so the plugin in it won't start. What is at the top of packaging/build.py says how to.")
    packed = target / f"{out.name}.zip"
    with zipfile.ZipFile(packed, "w", zipfile.ZIP_DEFLATED) as z:
        for name in sorted(f.relative_to(target).as_posix() for f in out.rglob("*") if f.is_file()):
            # no times and no rights in it: release.mjs takes no other ZIP
            z.writestr(zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0)), (target / name).read_bytes(), zipfile.ZIP_DEFLATED)
    if signed:
        run("node", "packaging/release.mjs", "check", packed)
    print(out)


if __name__ == "__main__":
    main(Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else R / "dist")

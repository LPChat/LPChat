"""Builds native/NAudio.Core.dll from NAudio's own source, the commit that native/SOURCES.txt names, without the files
that stand there behind "Without": LPChat uses none of them. The source is fetched anew. The same source and .NET SDK
give the same file, byte for byte, in any folder.

    python native/build_naudio.py          builds it, puts it in place, and writes the checksums into SOURCES.txt
    python native/build_naudio.py --check  builds it and only says whether it is the one that is here

Needs git and the .NET SDK in tools/dotnet10, or in LPCHAT_SDK. Works in tools/naudio (git-ignored).
"""

import hashlib
import os
import re
import shutil
import stat
import subprocess
import sys
from pathlib import Path

R = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(R / "packaging"))
import origins
from fetch import fetched

WORK = R / "tools/naudio"
SOURCES, DLL = R / "native/SOURCES.txt", R / "native/NAudio.Core.dll"
SDK = Path(os.environ.get("LPCHAT_SDK", R / "tools/dotnet10"))
# .NET Standard 2.0 for the compiler, because the .NET SDK doesn't bring it along. Nothing of it gets into the DLL.
STANDARD = (
    ("netstandard.library", "2.0.3", "3eb87644f79bcffb3c0331dbdac3c7837265f2cdf58a7bfd93e431776f77c9ba"),
    ("microsoft.netcore.platforms", "1.1.0", "15e338d24b5c39b4099389cc612841eb51ff13c07bb4829f97d39b27420e7023"),
)


def run(*cmd, cwd=R):
    print(">", *cmd, flush=True)
    r = subprocess.run(
        [str(c) for c in cmd],
        cwd=cwd,
        env={**os.environ, "DOTNET_ROOT": str(SDK), "DOTNET_NOLOGO": "1"},
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        errors="replace",
    )
    if r.returncode:
        raise SystemExit(r.stdout[-6000:])
    return r.stdout.strip()


def remove(folder):
    def anyway(f, path, _):  # git makes its files read-only
        os.chmod(path, stat.S_IWRITE)
        f(path)

    if folder.exists():
        shutil.rmtree(folder, onexc=anyway)


def main():
    text = SOURCES.read_text(encoding="utf-8")
    [(ours, [(name, version, _, address, held)])] = [
        (body, parts) for title, body, parts in origins.native() if title == DLL.name
    ]
    without, commit = origins.left_out(ours), held.removeprefix("commit:")
    origins.sdk(SDK)
    remove(WORK)
    src, feed, out = WORK / "source", WORK / "packages", WORK / "out"

    # Exactly this commit. Its number is made from everything in it, so git itself checks each byte.
    src.mkdir(parents=True)
    run("git", "init", "-q", cwd=src)
    run("git", "-c", "core.autocrlf=false", "fetch", "-q", "--depth", "1", address, commit, cwd=src)
    run("git", "-c", "core.autocrlf=false", "-c", "advice.detachedHead=false", "checkout", "-q", commit, cwd=src)
    if run("git", "rev-parse", "HEAD", cwd=src) != commit:
        raise SystemExit(f"{name}: this isn't commit {commit}")
    project = src / name / f"{name}.csproj"
    if f"<Version>{version}</Version>" not in project.read_text(encoding="utf-8-sig"):
        raise SystemExit(f"{name} doesn't call itself {version}, as SOURCES.txt does")
    for file in without:
        (src / file).unlink()

    feed.mkdir()
    for package, number, checksum in STANDARD:
        file = f"{package}.{number}.nupkg"
        (feed / file).write_bytes(
            fetched(f"https://api.nuget.org/v3-flatcontainer/{package}/{number}/{file}", "sha256", checksum)
        )
    options = {
        # NAudio's project as it is, without what the projects of LPChat have in common, and with nothing from NuGet but
        # the two files above.
        "ImportDirectoryBuildProps": "false",
        "ImportDirectoryBuildTargets": "false",
        "RestoreSources": feed,
        "RestorePackagesPath": WORK / "unpacked",
        "NuGetAudit": "false",
        "GeneratePackageOnBuild": "false",
        "GenerateDocumentationFile": "false",
        # NAudio.Wasapi.dll and NAudio.WinMM.dll ask for a NAudio.Core with NAudio's public key in its name. This puts
        # it there without a signature, which .NET doesn't ask for.
        "PublicSign": "true",
        # The file says that it isn't the one from NuGet.
        "InformationalVersion": f"{version} (changed for LPChat)",
        "IncludeSourceRevisionInInformationalVersion": "false",
        # The name of a file for the debugger would be in the DLL, with its folder.
        "DebugType": "none",
        # No compiler stays behind that holds files in this folder open.
        "UseSharedCompilation": "false",
    }
    run(
        SDK / "dotnet.exe",
        "build",
        project,
        "-c",
        "Release",
        "-o",
        out,
        "-nodeReuse:false",
        *(f"-p:{k}={v}" for k, v in options.items()),
    )
    dll, compiler = (out / DLL.name).read_bytes(), ".NET SDK " + run(SDK / "dotnet.exe", "--version")
    user = f"{WORK.parts[1]}\\{WORK.parts[2]}".lower().encode()  # Users\NAME
    if any(
        user in data.lower() for data in (dll, dll.replace(b"\0", b""))
    ):  # there is also text with two bytes for each letter
        raise SystemExit("a folder of this PC is in the program")
    if still := origins.has_left_out(dll, without):
        raise SystemExit(f"{still} is still in the program")
    result = hashlib.sha256(dll).hexdigest()

    if "--check" in sys.argv:
        said = re.search(r"^Compiler: (.+)\nResult: sha256:(\w+)$", ours, re.M)
        same = result == said[2] == hashlib.sha256(DLL.read_bytes()).hexdigest()
        print(
            "The same file, byte for byte."
            if same
            else f"ANOTHER file came out: {result}, not {said[2]}."
            + ("" if compiler == said[1] else f" But this is {compiler}, and that one was made by {said[1]}.")
        )
        return 0 if same else 1
    DLL.write_bytes(dll)
    SOURCES.write_text(
        text.replace(
            ours,
            re.sub(
                r"^Compiler: .*\nResult: .*\nSources: .*$",
                f"Compiler: {compiler}\nResult: sha256:{result}\nSources: sha256:{origins.sources(ours)}",
                ours,
                flags=re.M,
            ),
        ),
        encoding="utf-8",
        newline="\n",
    )
    print("built", DLL, len(dll), result, "with", compiler)
    return 0


if __name__ == "__main__":
    sys.exit(main())

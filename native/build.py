"""Builds native/win-x64/datachannel.dll from the official sources that native/SOURCES.txt names, with our own patch,
which is named there too. Everything is fetched anew and held to its commit or checksum. The same sources and compiler
give the same file, byte for byte, in any folder.

    python native/build.py          builds it, puts it in place, and writes the checksums into SOURCES.txt
    python native/build.py --check  builds it and only says whether it is the one that is here

Needs git and Visual Studio 2022 with the C++ tools. Works in tools/ldc (git-ignored).
"""

import hashlib
import os
import re
import shutil
import stat
import subprocess
import sys
import tarfile
import urllib.request
from pathlib import Path

import origins

R = Path(__file__).resolve().parent.parent

WORK = R / "tools/ldc"
SOURCES, DLL = R / "native/SOURCES.txt", R / "native/win-x64/datachannel.dll"


def run(cmd, cwd):
    print(">", cmd if isinstance(cmd, str) else " ".join(map(str, cmd)), flush=True)
    r = subprocess.run(cmd, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
    if r.returncode:
        raise SystemExit(r.stdout[-6000:])
    return r.stdout.strip()


def shell(line):
    bat = WORK / "step.cmd"
    bat.write_text("@echo off\r\n" + line.replace(" && ", " || exit /b 1\r\n") + "\r\n", encoding="utf-8")
    return run(["cmd", "/c", str(bat)], WORK)


def remove(folder):
    def anyway(f, path, _):  # git makes its files read-only
        os.chmod(path, stat.S_IWRITE)
        f(path)

    if folder.exists():
        shutil.rmtree(folder, onexc=anyway)


def source(name, address, commit):
    """Fetches exactly this commit. Its number is made from everything in it, so git itself checks each byte."""
    folder = WORK / name
    folder.mkdir()
    run(["git", "init", "-q"], folder)
    run(["git", "-c", "core.autocrlf=false", "fetch", "-q", "--depth", "1", address, commit], folder)
    run(["git", "-c", "core.autocrlf=false", "-c", "advice.detachedHead=false", "checkout", "-q", commit], folder)
    if run(["git", "rev-parse", "HEAD"], folder) != commit:
        raise SystemExit(f"{name}: this isn't commit {commit}")
    return folder


def change(folder, patch):
    """Applies a patch. The files have to be exactly the ones that it names, before and after: git names a file by a
    checksum of what is in it.
    """
    told = re.findall(
        r"^diff --git a/(\S+) .*\n(?:index (\w{40})\.\.(\w{40}) )?", patch.read_text(encoding="utf-8"), re.M
    )

    def there():
        return [run(["git", "hash-object", "--no-filters", name], folder) for name, _, _ in told]

    if not told or there() != [before for _, before, _ in told]:
        raise SystemExit(f"{patch.name} wasn't made for this version of {folder.name}")
    run(["git", "-c", "core.autocrlf=false", "apply", patch], folder)
    if there() != [after for _, _, after in told]:
        raise SystemExit(f"{patch.name} makes something else than it says")


def described():
    """What SOURCES.txt says about this file, and the patch of our own that it names."""
    text = SOURCES.read_text(encoding="utf-8")
    ours = re.search(r"^== datachannel\.dll\n(.*?)(?=^== |\Z)", text, re.S | re.M)[1]
    return ours, R / re.search(r"^- changed by (\S+) sha256:\w+$", ours, re.M)[1]


def built(ours, patch):
    """The program with that patch, the compiler, and the folders of libdatachannel and Mbed TLS."""
    parts = {name: (address, held) for name, address, held in re.findall(r"^- (\S+) \S+ \S+ (\S+) (\S+)$", ours, re.M)}
    vswhere = r"C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe"
    vs = Path(run([vswhere, "-latest", "-property", "installationPath"], R))
    cmake = vs / "Common7/IDE/CommonExtensions/Microsoft/CMake"
    remove(WORK)
    WORK.mkdir(parents=True)

    src = source("libdatachannel", *(x.removeprefix("commit:") for x in parts["libdatachannel"]))
    for name in ("libjuice", "usrsctp", "plog"):
        commit = parts[name][1].removeprefix("commit:")
        if run(["git", "rev-parse", f"HEAD:deps/{name}"], src) != commit:
            raise SystemExit(f"libdatachannel wants another {name} than SOURCES.txt says")
        (src / "deps" / name).rmdir()
        shutil.move(source(name, parts[name][0], commit), src / "deps" / name)

    address, held = parts["mbedtls"]
    tar = WORK / Path(address).name
    urllib.request.urlretrieve(address, tar)
    if hashlib.sha256(tar.read_bytes()).hexdigest() != held.removeprefix("sha256:"):
        raise SystemExit("Mbed TLS isn't what SOURCES.txt says")
    with tarfile.open(tar) as t:
        t.extractall(WORK, filter="data")
    tls = WORK / tar.name.removesuffix(".tar.bz2")

    for name, version in re.findall(r"^- (\S+) ([^\s+]+)\S* \S+ \S+ \S+$", ours, re.M):
        folder = {"libdatachannel": src, "mbedtls": tls}.get(name, src / "deps" / name)
        if not any(
            re.search(rf"(?<![\d.]){re.escape(version)}(?![\d.])", f.read_text(encoding="utf-8"))
            for f in (folder / "CMakeLists.txt", folder / "configure.ac")
            if f.exists()
        ):
            raise SystemExit(f"{name} doesn't call itself {version}, as SOURCES.txt does")
    change(src, patch)

    # libdatachannel needs DTLS-SRTP compiled in even without media. TLS 1.3 is never used (DTLS 1.2 only) and would
    # bring in crypto state shared between threads, which this build has no locks for.
    config = tls / "include/mbedtls/mbedtls_config.h"
    settings = config.read_text(encoding="utf-8")
    settings = settings.replace("//#define MBEDTLS_SSL_DTLS_SRTP\n", "#define MBEDTLS_SSL_DTLS_SRTP\n").replace(
        "\n#define MBEDTLS_SSL_PROTO_TLS1_3\n", "\n//#define MBEDTLS_SSL_PROTO_TLS1_3\n"
    )
    assert "\n#define MBEDTLS_SSL_DTLS_SRTP\n" in settings and "\n#define MBEDTLS_SSL_PROTO_TLS1_3\n" not in settings
    config.write_text(settings, encoding="utf-8", newline="\n")

    # The compiler writes the names of source files into the program. The last line keeps the folders of this PC out.
    env = (
        f'call "{vs}\\VC\\Auxiliary\\Build\\vcvars64.bat" >nul && set "PATH={cmake}\\CMake\\bin;{cmake}\\Ninja;%PATH%"'
        f' && set "CL=/experimental:deterministic /pathmap:{WORK}=src" && set "LINK=/Brepro" && '
    )
    # static runtime: nothing to install
    common = "-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_POLICY_DEFAULT_CMP0091=NEW -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded"
    out = WORK / "out"
    shell(
        env
        + f'cmake -S "{tls}" -B "{out / "tls"}" {common} -DENABLE_PROGRAMS=OFF -DENABLE_TESTING=OFF -DMSVC_STATIC_RUNTIME=ON -DCMAKE_INSTALL_PREFIX="{out / "prefix"}" && cmake --build "{out / "tls"}" --target install'
    )
    shell(
        env
        + f'cmake -S "{src}" -B "{out / "ldc"}" {common} -DCMAKE_PREFIX_PATH="{out / "prefix"}" -DUSE_MBEDTLS=ON -DNO_WEBSOCKET=ON -DNO_MEDIA=ON -DNO_EXAMPLES=ON -DNO_TESTS=ON'
        f' && cmake --build "{out / "ldc"}" --target datachannel'
    )
    dll = next((out / "ldc").rglob("datachannel.dll")).read_bytes()
    user = f"{WORK.parts[1]}\\{WORK.parts[2]}".lower().encode()  # Users\\NAME
    if any(
        user in text.lower() for text in (dll, dll.replace(b"\0", b""))
    ):  # there is also text with two bytes for each letter
        raise SystemExit("a folder of this PC is in the program")
    compiler = re.search(
        r"CXX compiler identification is MSVC ([\d.]+)",
        (out / "ldc/CMakeFiles/CMakeConfigureLog.yaml").read_text(encoding="utf-8", errors="replace"),
    )
    compiler = (
        compiler[1]
        if compiler
        else re.search(
            r'CMAKE_CXX_COMPILER_VERSION "([\d.]+)"',
            next((out / "ldc/CMakeFiles").rglob("CMakeCXXCompiler.cmake")).read_text(encoding="utf-8"),
        )[1]
    )
    return dll, compiler, src, tls


def main():
    text = SOURCES.read_text(encoding="utf-8")
    ours, own = described()
    dll, compiler, src, tls = built(ours, own)
    result = hashlib.sha256(dll).hexdigest()
    if "--check" in sys.argv:
        origins.changes(ours, dll)
        said = re.search(r"^Compiler: (\S+)\nResult: sha256:(\w+)$", ours, re.M)
        same = result == said[2] == hashlib.sha256(DLL.read_bytes()).hexdigest()
        print(
            "The same file, byte for byte."
            if same
            else f"ANOTHER file came out: {result}, not {said[2]}."
            + ("" if compiler == said[1] else f" But this is compiler {compiler}, and that one was made by {said[1]}.")
        )
        return 0 if same else 1
    now = re.sub(r"^(- changed by \S+ sha256:)\w+$", rf"\g<1>{origins.sha256(own.read_bytes())}", ours, flags=re.M)
    origins.changes(now, dll)
    DLL.parent.mkdir(parents=True, exist_ok=True)
    DLL.write_bytes(dll)
    for name, f in (
        ("libdatachannel", src / "LICENSE"),
        ("libjuice", src / "deps/libjuice/LICENSE"),
        ("usrsctp", src / "deps/usrsctp/LICENSE.md"),
        ("plog", src / "deps/plog/LICENSE"),
        ("mbedtls", tls / "LICENSE"),
    ):
        shutil.copy(f, R / f"packaging/licences/{name}.txt")
    SOURCES.write_text(
        text.replace(
            ours,
            re.sub(
                r"^Compiler: .*\nResult: .*\nSources: .*$",
                f"Compiler: {compiler}\nResult: sha256:{result}\nSources: sha256:{origins.sources(now)}",
                now,
                flags=re.M,
            ),
        ),
        encoding="utf-8",
        newline="\n",
    )
    print("built", DLL, len(dll), result, "with compiler", compiler)
    return 0


if __name__ == "__main__":
    sys.exit(main())

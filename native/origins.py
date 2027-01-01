"""Where the program files come from that the plugin is built from: what native/SOURCES.txt says about them, whether our
own changes are in them, and which .NET SDK builds everything. Used by build.py and build_naudio.py here, and by
packaging.
"""

import hashlib
import re
from pathlib import Path

R = Path(__file__).resolve().parent.parent
# The .NET SDK that global.json names. It makes our DLLs, so whoever changes it is in every release. This is made from
# all its files, see tree(). They are, byte for byte, those in Microsoft's
# dotnet-sdk-10.0.405-win-x64.zip.
SDK_SUM = "98603426196c06f45cf09b9885316dc71f826c3dc1e813ada757c58b3c679607"


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def tree(folder):
    """One checksum for a whole folder: every file in it by name and by what is in it."""
    h = hashlib.sha256()
    for name in sorted(f.relative_to(folder).as_posix() for f in folder.rglob("*") if f.is_file()):
        h.update(f"{sha256((folder / name).read_bytes())}  {name}\n".encode())
    return h.hexdigest()


def sdk(folder):
    """Stops if the .NET SDK isn't the one it should be. It has to be asked before anything in there is started."""
    if (found := tree(folder)) != SDK_SUM:
        raise SystemExit(
            f"The .NET SDK in {folder} isn't the one that native/origins.py describes. Delete the folder and unpack Microsoft's ZIP again.\n"
            f"If you are moving to a new version: compare the ZIP with the checksum on Microsoft's page, unpack it, and write {found} into SDK_SUM."
        )


def native(file="native/SOURCES.txt"):
    """[(what it is in, the text about it, [(name, version, licence, address, held to)])] from that file."""
    text = (R / file).read_text(encoding="utf-8")
    return [
        (title, body, re.findall(r"^- (\S+) (\S+) (\S+) (\S+) (\S+)$", body, re.M))
        for title, body in re.findall(r"^== ([^\n]+)\n(.*?)(?=^== |\Z)", text, re.S | re.M)
    ]


def sources(body):
    """One checksum for the lines in native/SOURCES.txt that say what a program file is built from."""
    return sha256("\n".join(re.findall(r"^(?:- |Without: ).*$", body, re.M)).encode())


def left_out(body):
    """The files of a library's source that native/SOURCES.txt says are left out of what is built here."""
    return re.search(r"^Without: (.+)$", body, re.M)[1].split()


def has_left_out(data, files):
    """The name of one of these files if its class is in the program, or None. Each file has the name of its class,
    though not always in the same capitals. A program of .NET holds the names of its classes as they are, with a zero
    behind each, and nothing else has classes.
    """
    names = data.lower() if b"BSJB" in data else b""  # with these letters .NET's list of names begins
    return next((Path(f).stem for f in files if Path(f).stem.lower().encode() + b"\0" in names), None)


def changes(body, program):
    """{library: its pedigree} for what we changed ourselves in a program file, from the lines "changed by" about it in
    native/SOURCES.txt. Each names a patch, called after the library. Stops if there is none, if one was changed after
    the file was built, or if one isn't in the file: each puts a text into the program, and by that it can be seen.
    """
    found, again = {}, "Build it again: python native/build.py"
    for path, held in re.findall(r"^- changed by (\S+) sha256:(\w+)$", body, re.M):
        patch = (R / path).read_bytes()
        if sha256(patch) != held:
            raise SystemExit(
                f"{path} isn't the one that the program was built with, so something else is inside. {again}"
            )
        texts = re.findall(rb'^\+.*?"([^"]+)"', patch, re.M)
        if not texts or any(t not in program for t in texts):
            raise SystemExit(f"what {path} changes isn't in the program. {again}")
        found[Path(path).stem] = {
            "patches": [{"type": "unofficial", "diff": {"text": {"content": patch.decode("utf-8")}, "url": path}}]
        }
    if not found:
        raise SystemExit(f"native/SOURCES.txt names no change of our own, and the program can't do without. {again}")
    return found

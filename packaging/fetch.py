"""Files from the internet that building or checking needs. Each is held to a checksum that is written in this
repository, and looked at again every time it is used. They are kept in a folder outside the repository: LPCHAT_TOOLS,
or lpchat-tools in this user's local application data.
"""

import hashlib
import os
import urllib.request
from pathlib import Path

PLACE = Path(os.environ.get("LPCHAT_TOOLS") or Path(os.environ["LOCALAPPDATA"]) / "lpchat-tools")


def fetched(address, algorithm, checksum):
    """What is in that file. Stops if it isn't what the checksum was made from."""
    file = PLACE / f"{checksum[:32]}-{address.rsplit('/', 1)[-1]}"
    if not file.exists():
        with urllib.request.urlopen(
            urllib.request.Request(address, headers={"User-Agent": "LPChat build"}), timeout=120
        ) as f:
            data = f.read()
        PLACE.mkdir(parents=True, exist_ok=True)
        half = file.with_name(f"{file.name}.{os.getpid()}")
        half.write_bytes(data)
        half.replace(file)  # never half a file under that name
    data = file.read_bytes()
    if hashlib.new(algorithm, data).hexdigest() != checksum:
        file.unlink()
        raise SystemExit(
            f"{address} isn't the file it should be, its checksum is another one. It was deleted. Don't go on before you know why."
        )
    return data

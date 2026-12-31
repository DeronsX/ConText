"""Extract only the matching amd64 NSIS files missing from the Windows SDK."""
import hashlib
import io
from pathlib import Path
import sys
import tarfile


def payload(data):
    if hashlib.sha256(data).hexdigest() != "103a3284c1a5356efa0aba90fdfc391c3cde8e7df8726377cef0f98471584047":
        raise ValueError("Unexpected NSIS 3.11 payload")
    # A Debian package is an ar container with fixed 60-byte member headers.
    pos = 8
    while pos + 60 <= len(data):
        name = data[pos:pos+16].rstrip(b" /")
        size = int(data[pos+48:pos+58])
        pos += 60
        if name == b"data.tar.xz":
            return io.BytesIO(data[pos:pos+size])
        pos += size + size % 2
    raise ValueError("Missing payload")


def install(source, dest):
    with tarfile.open(fileobj=payload(source.read_bytes()), mode="r:xz") as files:
        for entry in files:
            name = entry.name.removeprefix("./")
            if not entry.isfile() or not name.startswith("usr/share/nsis/"):
                continue
            path = Path(name.removeprefix("usr/share/nsis/"))
            if (path.parent == Path("Stubs") and path.name.endswith("-amd64-unicode")) or (
                    path.parent == Path("Plugins/amd64-unicode") and path.suffix == ".dll"):
                target = dest / path
                target.parent.mkdir(exist_ok=True, parents=True)
                target.write_bytes(files.extractfile(entry).read())
    for name in ("Stubs/zlib-amd64-unicode", "Stubs/lzma_solid-amd64-unicode", "Plugins/amd64-unicode/System.dll"):
        if not (dest/name).is_file():
            raise ValueError("Missing " + name)


if __name__ == "__main__":
    install(Path(sys.argv[1]), Path(sys.argv[2]))

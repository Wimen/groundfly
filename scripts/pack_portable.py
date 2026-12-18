"""Make a Windows ZIP after cross-publishing on a non-Windows .NET host.

Run python3 -m scripts.pack_portable from a clean checkout. See installer/README.md.
This checks the unsigned build without launching it. Windows acceptance is separate.
"""
import hashlib
import json
from pathlib import Path
import re
import struct
import subprocess
import tempfile
from xml.etree import ElementTree
import zipfile

from scripts.fetch_windows_build import unpack


def release_version(root):
    project = root / "src/Groundfly.Windows"
    version = ElementTree.parse(project / "Groundfly.Windows.csproj").findtext("./PropertyGroup/Version")
    identity = ElementTree.parse(project / "app.manifest").find("{urn:schemas-microsoft-com:asm.v1}assemblyIdentity")
    title = (root / "docs/START.txt").read_text(encoding="utf-8").splitlines()[0]
    if (not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version or "") or identity is None
            or identity.get("name") != "Groundfly" or identity.get("version") != version + ".0"
            or title != f"Groundfly {version}    Windows x64"):
        raise ValueError("Desktop version, application manifest and START.txt must agree")
    return version


def check_executable(binary, version, revision):
    # The .NET single-file host carries several native version resources.
    # Match the app's full informational version, not just the runtime's.
    if not re.fullmatch(r"[0-9a-f]{40}", revision):
        raise ValueError("Expected a full Git revision")
    pe = int.from_bytes(binary[0x3C:0x40], "little")
    if (binary[:2] != b"MZ" or pe < 64 or binary[pe:pe + 6] != b"PE\0\0\x64\x86"
            or f"ProductVersion\0{version}+{revision}\0".encode("utf-16-le") not in binary):
        raise ValueError("Expected the Groundfly Windows x64 executable at the current revision")
    signature = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
    marker = binary.find(signature)
    offset = int.from_bytes(binary[marker-8:marker], "little")
    if marker < 8 or not marker + len(signature) < offset <= len(binary) - 12:
        raise ValueError("Missing single-file bundle")
    major, minor, count = struct.unpack_from("<iii", binary, offset)
    if ((major, minor) != (6, 0) or count < 1
            or any(name not in binary[offset:] for name in
                   (b"Groundfly.dll", b"Groundfly.Core.dll", b"PresentationFramework.dll"))
            or b"Groundfly.Windows.Tests" in binary[offset:]):
        raise ValueError("Unexpected Windows desktop bundle contents")


def runtime_notices(project):
    deps = project / "bin/Release/net10.0-windows/win-x64/Groundfly.deps.json"
    libraries = json.loads(deps.read_bytes())["libraries"]
    runtime, = [name.split("/")[-1] for name in libraries
                if name.startswith("runtimepack.Microsoft.NETCore.App.Runtime.win-x64/")]
    folders = json.loads((project / "obj/project.assets.json").read_bytes())["packageFolders"]
    for folder in folders:
        source = Path(folder) / "microsoft.netcore.app.runtime.win-x64" / runtime / "THIRD-PARTY-NOTICES.TXT"
        if source.is_file():
            return source.read_text(encoding="utf-8-sig")
    raise FileNotFoundError("Missing runtime license notices")


def package(root, revision):
    version = release_version(root)
    output = root / "artifacts"
    app = output / "app"
    archive = output / f"Groundfly-{version}-win-x64.zip"
    if archive.exists() or sorted(f.name for f in app.iterdir()) != ["Groundfly.exe"]:
        raise FileExistsError("Use a fresh publish folder containing just Groundfly.exe")
    binary = (app / "Groundfly.exe").read_bytes()
    check_executable(binary, version, revision)
    digest = hashlib.sha256(binary).hexdigest()
    notices = (root / "docs/THIRD-PARTY-NOTICES.txt").read_text(encoding="utf-8-sig")
    notices += "\n" + runtime_notices(root / "src/Groundfly.Windows") + "\n"
    payloads = {
        "Groundfly.exe": binary,
        "NOTICES.txt": notices.replace("\n", "\r\n").encode(),
        "SHA256SUMS.txt": f"{digest}  Groundfly.exe\r\n".encode("ascii"),
        "START.txt": (root / "docs/START.txt").read_bytes(),
    }
    with tempfile.TemporaryDirectory(dir=output) as scratch:
        file = Path(scratch) / archive.name
        with zipfile.ZipFile(file, "x") as writer:
            for name, payload in payloads.items():
                # ZipInfo fixes the timestamp so repeated packaging is stable.
                writer.writestr(zipfile.ZipInfo(name), payload, compress_type=zipfile.ZIP_DEFLATED)
        unpack(file, Path(scratch) / "check", "Groundfly.exe", ["START.txt", "NOTICES.txt"])
        for name, data in payloads.items():
            if (Path(scratch) / "check" / name).read_bytes() != data:
                raise ValueError(f"ZIP round-trip failed for {name}")
            if name != "Groundfly.exe":
                with (app / name).open("xb") as dest:
                    dest.write(data)
        file.rename(archive)
    with archive.open("rb") as stream:
        print(archive.name, "SHA-256", hashlib.file_digest(stream, "sha256").hexdigest())
    return archive


if __name__ == "__main__":
    if subprocess.check_output(["git", "status", "--porcelain"]):
        raise SystemExit("Package only committed sources from a clean checkout")
    sha = subprocess.check_output(["git", "rev-parse", "--verify", "HEAD"], text=True).strip()
    package(Path.cwd(), sha)

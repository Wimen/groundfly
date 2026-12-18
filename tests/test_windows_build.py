"""Exercise the archive checks offline with small non-executable fixtures."""
from contextlib import redirect_stdout
import hashlib
import io
import json
from pathlib import Path
import shutil
import struct
import tempfile
import unittest
import zipfile

from scripts.fetch_windows_build import unpack
from scripts.pack_portable import package, release_version


class Package(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.dest = Path(directory.name) / "payload"

    def verify(self, *, payload=b"fixture", extra=None):
        name = "Groundfly-Setup.exe"
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w") as archive:
            archive.writestr(name, payload)
            digest = hashlib.sha256(b"fixture").hexdigest()
            archive.writestr("SHA256SUMS.txt", f"{digest}  {name}\r\n")
            if extra:
                archive.writestr(extra, b"unexpected")
        unpack(data, self.dest, name, [])

    def test_roundtrip(self):
        self.verify()
        self.assertEqual((self.dest / "Groundfly-Setup.exe").read_bytes(), b"fixture")

    def test_never_mix_with_an_existing_build(self):
        self.dest.mkdir()
        with self.assertRaises(FileExistsError):
            self.verify()
        self.assertEqual(list(self.dest.iterdir()), [])

    def test_corrupt_binary_does_not_extract(self):
        with self.assertRaises(ValueError):
            self.verify(payload=b"mismatch")
        self.assertFalse(self.dest.exists())

    def test_only_expected_paths(self):
        for name in ("unexpected.txt", "nested/app.exe", "../other.txt"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.verify(extra=name)
        self.assertEqual(list(self.dest.parent.iterdir()), [])


class ReleasePackage(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        project = self.root / "src/Groundfly.Windows"
        root = Path(__file__).resolve().parents[1]
        for name in ("src/Groundfly.Windows/app.manifest", "src/Groundfly.Windows/Groundfly.Windows.csproj",
                     "docs/START.txt", "docs/THIRD-PARTY-NOTICES.txt"):
            (self.root / name).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(root / name, self.root / name)
        self.version = release_version(self.root)
        self.sha = "f" * 40
        # A minimal inert sample of the metadata read by the Linux packager.
        self.binary = bytearray(128)
        self.binary[:2] = b"MZ"
        self.binary[60:64] = struct.pack("<I", 64)
        self.binary[64:70] = b"PE\0\0\x64\x86"
        self.binary += f"ProductVersion\0{self.version}+{self.sha}\0".encode("utf-16-le")
        self.binary += struct.pack("<Q", len(self.binary) + 41)
        self.binary += bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
        self.binary += b"\0" + struct.pack("<iii", 6, 0, 3)
        self.binary += b"Groundfly.dll\0Groundfly.Core.dll\0PresentationFramework.dll"
        self.app = self.root / "artifacts/app"
        self.app.mkdir(parents=True)
        (self.app / "Groundfly.exe").write_bytes(self.binary)
        notices = self.root / "microsoft.netcore.app.runtime.win-x64/10.0.1/THIRD-PARTY-NOTICES.TXT"
        notices.parent.mkdir(parents=True)
        notices.write_bytes(b"Fixture runtime notices")
        deps = project / "bin/Release/net10.0-windows/win-x64/Groundfly.deps.json"
        deps.parent.mkdir(parents=True)
        deps.write_bytes(b'{"libraries":{"runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.1":{}}}')
        (project / "obj").mkdir()
        (project / "obj/project.assets.json").write_text(json.dumps({"packageFolders": {str(self.root): {}}}))

    def test_shipped_version_and_archive(self):
        with redirect_stdout(io.StringIO()):
            archive = package(self.root, self.sha)
        self.assertEqual(archive.name, f"Groundfly-{self.version}-win-x64.zip")
        with zipfile.ZipFile(archive) as payload:
            self.assertEqual(payload.read("Groundfly.exe"), self.binary)
            self.assertIn(b"Fixture runtime notices", payload.read("NOTICES.txt"))
        with self.assertRaises(FileExistsError):
            package(self.root, self.sha)

    def test_stale_instructions_fail_before_packaging(self):
        (self.root / "docs/START.txt").write_bytes(b"Groundfly 0.0.0    Windows x64")
        with self.assertRaisesRegex(ValueError, "version"):
            package(self.root, self.sha)

    def test_reject_wrong_revision_and_test_bundles(self):
        with self.assertRaises(ValueError):
            package(self.root, "a" * 40)
        (self.app / "Groundfly.exe").write_bytes(self.binary + b"Groundfly.Windows.Tests.dll")
        with self.assertRaisesRegex(ValueError, "bundle"):
            package(self.root, self.sha)
        self.assertEqual([path.name for path in self.app.iterdir()], ["Groundfly.exe"])

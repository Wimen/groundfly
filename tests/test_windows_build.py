"""Exercise the archive checks offline with small non-executable fixtures."""
import hashlib
import io
from pathlib import Path
import tempfile
import unittest
import zipfile

from scripts.fetch_windows_build import unpack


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

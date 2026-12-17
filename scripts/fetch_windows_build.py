"""Check artifacts from a successful Windows push before re-testing the shipped files."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
import zipfile


def download(artifact, dest, executable, extra, repo):
    digest = artifact["digest"]
    number = artifact["id"]
    if type(number) is not int or not re.fullmatch(r"sha256:[0-9a-f]{64}", digest):
        raise ValueError("Invalid GitHub artifact identity")
    with tempfile.TemporaryFile() as data:
        subprocess.run(["gh", "api", f"{repo}/actions/artifacts/{number}/zip"],
                       stdout=data, check=True)
        data.seek(0)
        if "sha256:" + hashlib.file_digest(data, "sha256").hexdigest() != digest:
            raise ValueError("GitHub archive digest mismatch")
        unpack(data, dest, executable, extra)


def unpack(data, dest, executable, extra):
    names = sorted([executable, "SHA256SUMS.txt", *extra])
    with zipfile.ZipFile(data) as archive:
        if sorted(archive.namelist()) != names:
            raise ValueError("Unexpected package contents")
        if sum(item.file_size for item in archive.infolist()) > 240 * 1024 * 1024:
            raise ValueError("Unexpected package size")
        with archive.open(executable) as file:
            digest = hashlib.file_digest(file, "sha256").hexdigest()
        if archive.read("SHA256SUMS.txt").decode("utf-8-sig").splitlines() != [digest + "  " + executable]:
            raise ValueError("Executable hash mismatch")
        dest.mkdir(parents=True, exist_ok=False)
        archive.extractall(dest)
        print("Verified packaged", executable, digest)


def main():
    args = argparse.ArgumentParser()
    args.add_argument("--installer", action="store_true")
    options = args.parse_args()
    run_id = os.environ["RUN_ID"]
    if not re.fullmatch(r"[1-9][0-9]{0,18}", run_id) or os.environ["GITHUB_REPOSITORY"] != "Wimen/groundfly":
        raise ValueError("Unexpected build source")
    repo = "repos/Wimen/groundfly"
    url = f"{repo}/actions/runs/{run_id}"
    info = json.loads(subprocess.check_output(["gh", "api", url]))
    if (info["event"] != "push" or info["head_branch"] != "main" or
            info["path"] != ".github/workflows/windows.yml" or info["conclusion"] != "success" or
            info["id"] != int(run_id) or info["head_repository"]["full_name"] != "Wimen/groundfly"):
        raise ValueError("Expected a successful Windows build from main")
    artifacts = json.loads(subprocess.check_output(["gh", "api", url + "/artifacts"]))["artifacts"]

    def get(name):
        match, = [a for a in artifacts if not a["expired"] and a["name"] == name]
        return match

    download(get("Groundfly-win-x64"), Path("artifacts/app"), "Groundfly.exe",
             ["START.txt", "NOTICES.txt"], repo)
    if options.installer:
        download(get("Groundfly-Setup-win-x64"), Path("artifacts/installer"),
                 "Groundfly-Setup.exe", [], repo)
    print("Verified Windows build revision", info["head_sha"])


if __name__ == "__main__":
    main()

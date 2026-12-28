"""Run inside an isolated network namespace with loopback up."""
from contextlib import contextmanager
import json
import os
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

PLUGIN_ID = "7a742254-3da7-40d2-8ec2-3526dd0e1020"
BASE_URL = "http://127.0.0.1:8096"


def request(method, path, *, token=None, query=None, body=None, expected=200):
    if query:
        path += "?" + urllib.parse.urlencode(query)
    auth = 'MediaBrowser Client="Smoke Test", Device="Isolated", DeviceId="delete-smoke", Version="1"'
    if token:
        auth += f', Token="{token}"'
    req = urllib.request.Request(
        BASE_URL + path,
        headers={"Authorization": auth, "Content-Type": "application/json"},
        data=json.dumps(body).encode() if body is not None else None,
        method=method,
    )
    try:
        with urllib.request.urlopen(req, timeout=12) as res:
            status = res.status
            data = res.read()
    except urllib.error.HTTPError as error:
        status = error.code
        data = error.read()
    if method == "GET" and status == 503:
        return None
    if status != expected:
        raise AssertionError(f"{method} {path}: expected {expected}, received {status}: {data[:300]!r}")
    return json.loads(data) if data and status < 400 else None


def wait_for(get_result, timeout=40):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            result = get_result()
            if result:
                return result
        except (urllib.error.URLError, ConnectionError):
            pass
        time.sleep(0.5)
    raise RuntimeError("Timed out waiting for fixture")


def fixture(root, folder, filename):
    target = root / folder / filename
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text("http://127.0.0.1:1/fixture.mp4\n")
    return target


def check_media(token, root, filename, kind):
    result = request("GET", "/Items", token=token, query={
        "ParentId": root, "Recursive": "true", "Fields": "Path,MediaSources", "IncludeItemTypes": kind
    })
    return next((item for item in result["Items"] if Path(item["Path"]).name == filename), None)


@contextmanager
def webdav_mount(root, rclone):
    backing = root / "dav"
    mounted = root / "mounted"
    backing.mkdir()
    mounted.mkdir()
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]

    def ready():
        with socket.create_connection(("127.0.0.1", port), timeout=1):
            return True

    with (root / "dav.log").open("wb") as log:
        server = subprocess.Popen([
            "wsgidav", "-H", "127.0.0.1", "-p", str(port), "-r", str(backing),
            "--auth", "anonymous", "--no-config"
        ], stdout=log, stderr=subprocess.STDOUT)
        mount = None
        try:
            wait_for(ready)
            env = dict(os.environ, RCLONE_WEBDAV_URL=f"http://127.0.0.1:{port}/",
                       RCLONE_WEBDAV_VENDOR="other")
            mount = subprocess.Popen([
                rclone, "mount", ":webdav:", str(mounted), "--vfs-cache-mode", "off",
                "--config", "/dev/null"
            ], env=env, stdout=log, stderr=subprocess.STDOUT)
            wait_for(lambda: os.path.ismount(mounted))
            yield backing, mounted
        finally:
            for proc in (mount, server):
                if proc is not None and proc.poll() is None:
                    proc.terminate()
                    proc.wait(timeout=12)


def run(root, dll, backing, mounted):
    data = root / "data"
    plugins = data / "plugins"
    manifest_path = Path(__file__).resolve().parents[1] / "meta.json"
    manifest = json.loads(manifest_path.read_text())
    plugin = plugins / ("DeleteMergeVersions_" + manifest["version"])
    plugin.mkdir(parents=True)
    shutil.copyfile(dll, plugin / dll.name)
    shutil.copyfile(manifest_path, plugin / "meta.json")
    movies = backing / "movies"
    shows = backing / "shows"
    first = fixture(movies, "Disposable Movie 1080p", "Disposable Movie 1080p.strm")
    second = fixture(movies, "Disposable Movie 2160p", "Disposable Movie 2160p.strm")
    other = fixture(movies, "Unrelated Movie", "Unrelated Movie.strm")
    local1 = fixture(movies, "Same Folder (2026)", "Same Folder (2026) - 1080p.mkv")
    local2 = fixture(movies, "Same Folder (2026)", "Same Folder (2026) - 4K.mp4")
    sidecar = local1.with_name("notes.txt")
    sidecar.write_text("This file must survive deletion.")
    episodes = [fixture(shows, "Disposable Series", f"Disposable Series S01E0{i}.strm") for i in range(1, 5)]

    jellyfin_log = root / "jellyfin.log"
    with jellyfin_log.open("wb") as stream:
        process = subprocess.Popen([
            "/usr/bin/jellyfin", "--datadir", str(data), "--configdir", str(root / "config"),
            "--cachedir", str(root / "cache"), "--logdir", str(root / "logs"), "--nowebclient",
            "--ffmpeg", "/usr/bin/ffmpeg"
        ], stdout=stream, stderr=subprocess.STDOUT)
        try:
            wait_for(lambda: request("GET", "/Startup/FirstUser"))
            password = secrets.token_urlsafe(16)
            request("POST", "/Startup/User", body={"Name": "tester", "Password": password}, expected=204)
            request("POST", "/Startup/Complete", expected=204)
            token = request("POST", "/Users/AuthenticateByName", body={"Username": "tester", "Pw": password})["AccessToken"]

            def library(name, path, kind):
                request("POST", "/Library/VirtualFolders", token=token, expected=204, query={
                    "name": name, "paths": str(path), "collectionType": kind, "refreshLibrary": "false"
                }, body={"LibraryOptions": {
                    "EnableRealtimeMonitor": False, "EnableInternetProviders": False, "SaveLocalMetadata": False
                }})
                library_id = next(item["ItemId"] for item in request("GET", "/Library/VirtualFolders", token=token)
                                  if item["Name"] == name)
                request("POST", f"/Items/{library_id}/Refresh", token=token, expected=204, query={
                    "Recursive": "true", "MetadataRefreshMode": "None", "ImageRefreshMode": "None"
                })
                return library_id

            movie_library = library("Temporary Movies", mounted / "movies", "movies")
            episode_library = library("Temporary Series", mounted / "shows", "tvshows")
            endpoint = f"/Plugins/{PLUGIN_ID}/Configuration"
            assert uuid.UUID(request("GET", endpoint, token=token)["MoviesLibraryId"]).int == 0
            request("POST", endpoint, token=token, body={"MoviesLibraryId": movie_library}, expected=204)
            vids = [wait_for(lambda file=file: check_media(token, movie_library, file.name, "Movie")) for file in (first, second)]
            request("POST", "/Videos/MergeVersions", token=token, query={"ids": ",".join(v["Id"] for v in vids)}, expected=204)
            grouped = wait_for(lambda: next((
                item for item in (check_media(token, movie_library, file.name, "Movie") for file in (first, second))
                if item and len(item.get("MediaSources", [])) == 2
            ), None))
            request("DELETE", f"/Items/{grouped['Id']}", expected=401)
            assert first.is_file() and second.is_file()
            request("DELETE", f"/Items/{grouped['Id']}", token=token, expected=204)
            assert not first.exists() and not second.exists() and other.is_file()
            print("One authorized movie delete removed both linked STRMs. The unrelated movie survived.")

            same_folder = wait_for(lambda: next((
                item for item in (check_media(token, movie_library, file.name, "Movie") for file in (local1, local2))
                if item and len(item.get("MediaSources", [])) == 2
            ), None))
            request("DELETE", f"/Items/{same_folder['Id']}", token=token, expected=204)
            assert not local1.exists() and not local2.exists() and sidecar.is_file()
            print("One movie delete removed both native same-folder versions and preserved the sidecar.")

            ep_ids = [wait_for(lambda file=file: check_media(token, episode_library, file.name, "Episode"))["Id"] for file in episodes]
            request("DELETE", f"/Items/{ep_ids[0]}", token=token, expected=204)
            assert not episodes[0].exists() and all(file.exists() for file in episodes[1:])
            request("DELETE", "/Items", token=token, expected=204, query={"ids": ",".join(ep_ids[1:3])})
            assert not episodes[1].exists() and not episodes[2].exists() and episodes[3].exists()
            print("Single-episode and multi-episode deletes removed only the selected episodes.")
        except Exception:
            stream.flush()
            print(jellyfin_log.read_text(errors="replace")[-3200:], file=sys.stderr)
            raise
        finally:
            process.terminate()
            try:
                process.wait(timeout=12)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


if __name__ == "__main__":
    if os.readlink("/proc/self/ns/net") == os.readlink("/proc/1/ns/net"):
        sys.exit("Run this smoke test in a separate network namespace.")
    with tempfile.TemporaryDirectory(prefix="delete-merge-versions-test-") as directory:
        root = Path(directory)
        dll = Path(sys.argv[1]).resolve()
        if len(sys.argv) > 2:
            with webdav_mount(root, sys.argv[2]) as (backing, mounted):
                run(root, dll, backing, mounted)
        else:
            run(root, dll, root, root)

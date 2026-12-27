"""Publish releases and page descriptions to Nexus Mods through its v3 API.

Nothing on Nexus changes unless --apply is given. The API key is read from NEXUSMODS_API_KEY.
"""

import argparse
import base64
import difflib
import hashlib
import json
import os
import pathlib
import time
import typing
import urllib.error
import urllib.request

API: typing.Final = "https://api.nexusmods.com/v3"
AGENT: typing.Final = "nexus-publish"
REPO: typing.Final = pathlib.Path(__file__).resolve().parents[2]
NOTE_LIMIT: typing.Final = 255


class Mod(typing.NamedTuple):
    name: str
    version: str
    uid: str

    @property
    def description_file(self) -> pathlib.Path:
        return REPO / "docs" / "nexus" / f"{self.name}.bbcode"


def call(method: str, path: str, body: dict | None = None) -> typing.Any:
    if not (key := os.environ.get("NEXUSMODS_API_KEY", "").strip()):
        raise SystemExit("NEXUSMODS_API_KEY is not set")
    request: typing.Final = urllib.request.Request(
        API + path,
        method=method,
        data=None if body is None else json.dumps(body).encode(),
        headers={"apikey": key, "User-Agent": AGENT, "Content-Type": "application/json"},
    )
    try:
        with urllib.request.urlopen(request, timeout=120) as response:
            raw: typing.Final = response.read()
    except urllib.error.HTTPError as error:
        raise SystemExit(f"{method} {path}: {error.code} {error.read().decode()[:1500]}") from error
    return json.loads(raw)["data"] if raw else None


def load(name: str) -> Mod:
    """Read a mod's version and Nexus page (its authorURL) from mod.json."""
    manifest: typing.Final = json.loads((REPO / "Plugins" / name / "mod.json").read_text(encoding="utf-8"))
    domain, _, page = manifest["authorURL"].removeprefix("https://www.nexusmods.com/").partition("/mods/")
    if not page.isdigit():
        raise SystemExit(f"{name}: authorURL is not a Nexus mod page: {manifest['authorURL']}")
    return Mod(name, manifest["version"], call("GET", f"/games/{domain}/mods/{page}")["id"])


def live_description(mod: Mod) -> str:
    """Nexus stores a <br /> after each newline and adds them itself when saving."""
    return call("GET", f"/mods/{mod.uid}")["description"].replace("<br />", "").strip()


def upload(archive: pathlib.Path) -> str:
    data: typing.Final = archive.read_bytes()
    digest: typing.Final = hashlib.md5(data, usedforsecurity=False)
    session: typing.Final = call(
        "POST",
        "/uploads",
        {"size_bytes": len(data), "filename": archive.name, "md5": digest.hexdigest()},
    )
    urllib.request.urlopen(
        urllib.request.Request(
            session["presigned_url"],
            data=data,
            method="PUT",
            headers={
                "Content-Disposition": f'attachment; filename="{archive.name}"',
                "Content-MD5": base64.b64encode(digest.digest()).decode(),
                "Content-Type": "application/octet-stream",
            },
        ),
        timeout=300,
    ).close()
    state = call("POST", f"/uploads/{session['id']}/finalise")["state"]
    for _ in range(60):
        if state == "available":
            return session["id"]
        time.sleep(5)
        state = call("GET", f"/uploads/{session['id']}")["state"]
    raise SystemExit(f"{archive.name}: upload stuck in state {state}")


def publish_file(mod: Mod, release_dir: pathlib.Path, note: str | None, apply: bool) -> None:
    files: typing.Final = [item for item in call("GET", f"/mods/{mod.uid}/files")["mod_files"] if item["is_active"]]
    if len(files) != 1:
        raise SystemExit(f"{mod.name}: expected one active mod file, found {len(files)}")
    path: typing.Final = f"/mod-files/{files[0]['id']}/versions"
    if any(item["version"] == mod.version for item in call("GET", path)["versions"]):
        print(f"{mod.name}: file {mod.version} is already published")
        return
    archive: typing.Final = release_dir / f"{mod.name}-{mod.version}.zip"
    if not archive.is_file():
        raise SystemExit(f"{mod.name}: missing {archive}")
    if note is None:
        raise SystemExit(f"{mod.name}: --note is required to publish {mod.version}")
    print(f"{mod.name}: {'publishing' if apply else 'would publish'} {archive}")
    if apply:
        call(
            "POST",
            path,
            {
                "upload_id": upload(archive),
                "name": files[0]["name"],
                "version": mod.version,
                "description": note,
                "file_category": "main",
                "primary_mod_manager_download": True,
                "allow_mod_manager_download": True,
                "update_mod_version": True,
                "archive_existing_file": True,
            },
        )


def publish_changelog(mod: Mod, note: str | None, apply: bool) -> None:
    """Changelog entries only append, so skip a version that already has one."""
    if note is None:
        return
    if any(item["version"] == mod.version for item in call("GET", f"/mods/{mod.uid}/changelogs?page_size=100")):
        print(f"{mod.name}: changelog {mod.version} is already published")
        return
    print(f"{mod.name}: {'adding' if apply else 'would add'} changelog {mod.version}")
    if apply:
        call("POST", f"/mods/{mod.uid}/changelogs", {"version": mod.version, "changelog": note})


def publish_description(mod: Mod, apply: bool) -> None:
    wanted: typing.Final = mod.description_file.read_text(encoding="utf-8").strip()
    live: typing.Final = live_description(mod)
    if live == wanted:
        print(f"{mod.name}: description is up to date")
        return
    print(*difflib.unified_diff(live.splitlines(), wanted.splitlines(), "nexus", "repo", lineterm=""), sep="\n")
    if apply:
        call("PATCH", f"/mods/{mod.uid}", {"description": wanted})
        print(f"{mod.name}: description updated")


def main() -> None:
    mods: typing.Final = sorted(path.parent.name for path in (REPO / "Plugins").glob("*/mod.json"))
    parser: typing.Final = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=["publish", "pull"], help="pull saves the live descriptions into the repo")
    parser.add_argument("mods", nargs="*", metavar="mod", help=f"default: all of {', '.join(mods)}")
    parser.add_argument("--note", help="file description and changelog text for a new version")
    parser.add_argument("--release-dir", type=pathlib.Path, default=REPO.with_name(f"{REPO.name}.release"))
    parser.add_argument("--apply", action="store_true", help="make the changes on Nexus")
    args: typing.Final = parser.parse_args()
    if unknown := set(args.mods) - set(mods):
        parser.error(f"unknown mod: {', '.join(sorted(unknown))}")
    if args.note and len(args.note) > NOTE_LIMIT:
        parser.error(f"--note is limited to {NOTE_LIMIT} characters")
    for mod in [load(name) for name in args.mods or mods]:
        match args.command:
            case "pull":
                mod.description_file.write_text(live_description(mod) + "\n", encoding="utf-8")
                print(f"{mod.name}: wrote {mod.description_file}")
            case "publish":
                publish_file(mod, args.release_dir, args.note, args.apply)
                publish_changelog(mod, args.note, args.apply)
                publish_description(mod, args.apply)


if __name__ == "__main__":
    main()

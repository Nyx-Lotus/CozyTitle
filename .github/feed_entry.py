"""Keeps the plugin's Dalamud feed entry (repo.json on the latest full release) in step with the releases.

The feed reads repo.json from the latest full (non-pre-release) release. This script rewrites that file as the stable
entry plus testing fields that point at the newest pre-release above it, so people who opted in to testing versions get
the pre-release and everyone else stays on stable.

Before the first stable version there is only a testing one, but the feed still needs a full release to read. So the first
release is a full one whose entry says "IsTestingExclusive", which hides the plugin from everyone who doesn't have testing
builds turned on. That mark stays through every later testing build. Only promoting a version takes it off:
  - promoting a newer pre-release: its own entry never had the mark, and that entry becomes the stable one
  - promoting the first release itself: --approved with its tag removes the mark

Runs in the Release workflow after every build and promotion. Needs the gh CLI with GH_TOKEN and GITHUB_REPOSITORY.
--dry-run prints the entry without uploading it. feed_entry_test.py checks the rules without GitHub.
"""

import argparse
import json
import os
import re
import subprocess
import sys
import tempfile
import time

TESTING_KEYS = ("TestingAssemblyVersion", "TestingDalamudApiLevel", "DownloadLinkTesting", "TestingChangelog",
                "IsTestingExclusive")


def version(tag):
    return tuple(int(part) for part in re.findall(r"\d+", tag))


def is_plugin(release):
    """The server's releases are in the same repo, with tags like server-v0.1.0. They're not for the feed."""
    return re.fullmatch(r"v\d+(\.\d+)+", release["tag_name"]) is not None


def newest_testing(stable, releases):
    """The newest pre-release of the plugin that's above the stable version, or None."""
    newer = [r for r in releases if is_plugin(r) and r["prerelease"] and not r["draft"]
             and version(r["tag_name"]) > version(stable["tag_name"])]
    return max(newer, key=lambda r: version(r["tag_name"]), default=None)


def release_entry(manifest, url, changelog, now, first):
    """A new release's own entry. The very first one is marked as testing only."""
    entry = {**manifest, "DownloadLinkInstall": url, "DownloadLinkUpdate": url, "DownloadLinkTesting": url,
             "Changelog": changelog, "LastUpdate": now}
    if first:
        entry.update(testing_fields(entry), IsTestingExclusive=True)
    return entry


def testing_fields(entry):
    return {
        "TestingAssemblyVersion": entry["AssemblyVersion"],
        "TestingDalamudApiLevel": entry["DalamudApiLevel"],
        "DownloadLinkTesting": entry["DownloadLinkInstall"],
        "TestingChangelog": entry.get("Changelog", ""),
    }


def build_entry(stable, testing, approved=False):
    """The feed entry: the stable release's own entry, plus testing fields from a newer pre-release's entry."""
    entry = {key: value for key, value in stable.items() if key not in TESTING_KEYS}
    exclusive = stable.get("IsTestingExclusive") is True and not approved
    if testing or exclusive:
        # A plugin that's only for testing has to have testing fields, or Dalamud can't show it to anyone.
        entry.update(testing_fields(testing or stable))
    else:
        entry["DownloadLinkTesting"] = entry["DownloadLinkInstall"]
    if exclusive:
        entry["IsTestingExclusive"] = True
    return entry


def gh(*args):
    return subprocess.check_output(["gh", *args], text=True, encoding="utf-8")


def attached_entry(repo, release):
    for asset in release["assets"]:
        if asset["name"] == "repo.json":
            raw = gh("api", f"repos/{repo}/releases/assets/{asset['id']}", "-H", "Accept: application/octet-stream")
            return json.loads(raw)[0]
    sys.exit(f"{release['tag_name']} has no repo.json")


def main():
    options = argparse.ArgumentParser()
    options.add_argument("--dry-run", action="store_true")
    options.add_argument("--approved", metavar="TAG", help="this version was just approved as stable")
    options = options.parse_args()
    repo = os.environ["GITHUB_REPOSITORY"]

    stable = json.loads(gh("api", f"repos/{repo}/releases/latest"))
    if not is_plugin(stable):
        sys.exit(f"The latest full release is {stable['tag_name']}, which isn't a plugin version.")
    if options.approved and options.approved != stable["tag_name"]:
        sys.exit(f"{options.approved} was approved, but the latest full release is {stable['tag_name']}.")
    newest = newest_testing(stable, json.loads(gh("api", f"repos/{repo}/releases?per_page=100")))

    current = attached_entry(repo, stable)
    entry = build_entry(current, attached_entry(repo, newest) if newest else None, approved=bool(options.approved))

    label = f"full release {stable['tag_name']}" + (f", testing {newest['tag_name']}" if newest else ", no newer testing build")
    label += ", testing only" if entry.get("IsTestingExclusive") else ", stable for everyone"
    if entry == current:
        print(f"Feed entry already up to date ({label}).")
        return

    entry["LastUpdate"] = int(time.time())
    if options.dry_run:
        print(f"Would upload ({label}):")
        print(json.dumps([entry], indent=2))
        return

    with tempfile.TemporaryDirectory() as folder:
        path = os.path.join(folder, "repo.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump([entry], f, indent=2)
        gh("release", "upload", stable["tag_name"], path, "--clobber", "--repo", repo)
    print(f"Feed entry updated ({label}).")


if __name__ == "__main__":
    main()

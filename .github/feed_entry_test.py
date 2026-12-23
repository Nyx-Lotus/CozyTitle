"""Checks the rules in feed_entry.py, without GitHub. Run with: python .github/feed_entry_test.py"""

import unittest

from feed_entry import build_entry, newest_testing, release_entry


def new(number, first=False):
    manifest = {"InternalName": "CozyTitle", "AssemblyVersion": f"{number}.0", "DalamudApiLevel": 15}
    return release_entry(manifest, f"https://example.com/v{number}/latest.zip", f"- changes in {number}", 1000, first)


def release(tag, prerelease=True, draft=False):
    return {"tag_name": tag, "prerelease": prerelease, "draft": draft}


def dalamud_offers(entry, testing_builds, opted_in):
    """What Dalamud does with an entry (PluginManager.cs, 15.0.4.3): the version and link it installs, or None if hidden."""
    exclusive = entry.get("IsTestingExclusive", False)
    if exclusive and not testing_builds:
        return None
    level = entry.get("TestingDalamudApiLevel")
    has_testing = "TestingAssemblyVersion" in entry and entry["TestingAssemblyVersion"] > entry["AssemblyVersion"] and level == 15
    use_testing = exclusive or (testing_builds and opted_in and has_testing)
    if use_testing:
        return entry["TestingAssemblyVersion"], entry["DownloadLinkTesting"]
    return entry["AssemblyVersion"], entry["DownloadLinkInstall"]


def offer(number):
    return f"{number}.0", f"https://example.com/v{number}/latest.zip"


class BeforeTheFirstStableVersion(unittest.TestCase):
    def check_testing_only(self, entry, number):
        self.assertIs(entry["IsTestingExclusive"], True)
        self.assertIsNone(dalamud_offers(entry, testing_builds=False, opted_in=False))
        self.assertEqual(dalamud_offers(entry, testing_builds=True, opted_in=False), offer(number))
        self.assertEqual(dalamud_offers(entry, testing_builds=True, opted_in=True), offer(number))

    def test_first_release(self):
        self.check_testing_only(new("0.1.0", first=True), "0.1.0")

    def test_running_again_changes_nothing(self):
        first = new("0.1.0", first=True)
        self.assertEqual(build_entry(first, None), first)

    def test_stays_testing_only_through_later_testing_builds(self):
        entry = new("0.1.0", first=True)
        for number in ("0.1.1", "0.1.2"):
            entry = build_entry(entry, new(number))
            self.check_testing_only(entry, number)
            self.assertEqual(entry["TestingChangelog"], f"- changes in {number}")


class AfterApproval(unittest.TestCase):
    def check_stable(self, entry, number):
        self.assertNotIn("IsTestingExclusive", entry)
        for testing_builds in (False, True):
            self.assertEqual(dalamud_offers(entry, testing_builds, opted_in=testing_builds), offer(number))

    def test_approving_the_first_release_itself(self):
        entry = build_entry(new("0.1.0", first=True), None, approved=True)
        self.check_stable(entry, "0.1.0")
        self.check_stable(build_entry(entry, None), "0.1.0")

    def test_approving_a_later_testing_build(self):
        self.check_stable(build_entry(new("0.1.2"), None, approved=True), "0.1.2")

    def test_the_next_testing_build_only_reaches_testers(self):
        entry = build_entry(build_entry(new("0.1.2"), None, approved=True), new("0.2.0"))
        self.assertNotIn("IsTestingExclusive", entry)
        self.assertEqual(dalamud_offers(entry, testing_builds=False, opted_in=False), offer("0.1.2"))
        self.assertEqual(dalamud_offers(entry, testing_builds=True, opted_in=False), offer("0.1.2"))
        self.assertEqual(dalamud_offers(entry, testing_builds=True, opted_in=True), offer("0.2.0"))


class ChoosingTheTestingBuild(unittest.TestCase):
    def test_newest_plugin_version_above_stable(self):
        releases = [release("v0.1.9"), release("v0.1.10"), release("v0.0.9"), release("v0.3.0", draft=True),
                    release("v0.1.0", prerelease=False), release("server-v9.0.0")]
        self.assertEqual(newest_testing(release("v0.1.0", prerelease=False), releases)["tag_name"], "v0.1.10")

    def test_none(self):
        self.assertIsNone(newest_testing(release("v0.1.0"), [release("v0.1.0"), release("server-v0.2.0")]))


if __name__ == "__main__":
    unittest.main()

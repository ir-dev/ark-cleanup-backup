"""Tests for release_version.py:  python3 -m unittest discover -s .github/scripts"""
import datetime
import unittest

from release_version import Refused, next_tag, plan, version_code

DEC = datetime.date(2026, 12, 3)


class VersionCode(unittest.TestCase):
    def test_release_and_candidates(self):
        self.assertEqual(version_code("v2026.12.1"), 26120199)
        self.assertEqual(version_code("v2026.12.3-rc.2"), 26120302)
        self.assertEqual(version_code("v2026.12.3-beta7"), 26120307)
        self.assertEqual(version_code("v2099.12.99"), 99129999)

    def test_order_is_what_play_needs(self):
        order = ["v2026.12.1-rc.1", "v2026.12.1-rc.2", "v2026.12.1", "v2026.12.2-rc.1", "v2026.12.2",
                 "v2026.12.10", "v2027.01.1-rc.1", "v2027.01.1"]
        codes = [version_code(t) for t in order]
        self.assertEqual(codes, sorted(codes))
        self.assertEqual(len(set(codes)), len(codes))

    def test_refuses_other_tags(self):
        for t in ["v1.0.0", "v2026.12", "v2026.1.1", "v2026.13.1", "v2026.12.0", "v2026.12.100", "v2026.12.1-rc",
                  "v2026.12.1-rc.99", "v2026.12.1-rc.0", "2026.12.1", "v1999.12.1"]:
            with self.assertRaises(Refused, msg=t):
                version_code(t)


class NextTag(unittest.TestCase):
    def test_first_of_the_month(self):
        self.assertEqual(next_tag([], DEC), "v2026.12.1")
        self.assertEqual(next_tag(["v2026.11.4"], DEC), "v2026.12.1")
        self.assertEqual(next_tag([], datetime.date(2027, 1, 2)), "v2027.01.1")

    def test_counts_up(self):
        self.assertEqual(next_tag(["v2026.12.1", "v2026.12.2", "junk"], DEC), "v2026.12.3")

    def test_finishes_an_open_candidate(self):
        self.assertEqual(next_tag(["v2026.12.1", "v2026.12.2-rc.1"], DEC), "v2026.12.2")
        self.assertEqual(next_tag(["v2026.12.2", "v2026.12.2-rc.1"], DEC), "v2026.12.3")

    def test_candidates(self):
        self.assertEqual(next_tag([], DEC, prerelease=True), "v2026.12.1-rc.1")
        self.assertEqual(next_tag(["v2026.12.1-rc.1"], DEC, prerelease=True), "v2026.12.1-rc.2")
        self.assertEqual(next_tag(["v2026.12.1-rc.1", "v2026.12.1"], DEC, prerelease=True), "v2026.12.2-rc.1")


class Plan(unittest.TestCase):
    def test_auto(self):
        self.assertEqual(plan("", ["v2026.12.1"], DEC),
                         {"tag": "v2026.12.2", "prerelease": "false", "version_code": "26120299"})
        self.assertEqual(plan("", [], DEC, prerelease=True)["prerelease"], "true")

    def test_pushed_tag_is_in_the_list_itself(self):
        self.assertEqual(plan("v2026.12.2", ["v2026.12.1", "v2026.12.2"], DEC)["version_code"], "26120299")

    def test_refuses_a_code_play_would_refuse(self):
        with self.assertRaises(Refused):
            plan("v2026.11.9", ["v2026.12.1"], DEC)             # an older month
        with self.assertRaises(Refused):
            plan("v2026.12.1-rc.3", ["v2026.12.1"], DEC)        # a candidate after its release
        with self.assertRaises(Refused):
            plan("v2026.12.1-beta.1", ["v2026.12.1-rc.1"], DEC)  # the same code twice

    def test_ignores_other_tags_in_the_list(self):
        self.assertEqual(plan("", ["v1.0.0", "old-reclaim"], DEC)["tag"], "v2026.12.1")


if __name__ == "__main__":
    unittest.main()

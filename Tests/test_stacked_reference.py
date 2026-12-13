"""Offline regression tests. No game or third-party Python packages required."""

import json
import unittest
from unittest.mock import patch
from pathlib import Path

import stacked_reference as ref


def table():
    data = []
    for tag in ("a", "b", "c"):
        for name, cycle, mode in ref.schedule(3, 3):
            cost = {"view": 0.4, "kept": 0.7, "live": 0.73}[mode]
            data.append(dict(tag=tag, floor=3, name=name, cycle=cycle, mode=mode, main=cost,
                             captureSide=cost - .2, nonIssueMap=.15, otherCapture=.05, featurePlusIssue=.002))
    return data


class Reference(unittest.TestCase):
    def test_config(self):
        ref.check_config(dict(set="reference", cycles="6"))
        ref.check_config(dict(set="perf", cfgs="off,kept,live", views="s24-up3"))
        for params in (dict(cycles="4"), dict(proof="1", cycles="3"), dict(proof="1", perfFrames="60"),
                       dict(busy="0"), dict(scene="court", proof="dynamic"), dict(uncap="0"),
                       dict(upper="2"), dict(proof="true"), dict(keep="1"), dict(scene="foo")):
            with self.subTest(params=params), self.assertRaises(ValueError):
                ref.check_config(dict(set="reference", **params))
        for params in (dict(cfgs="copies"), dict(cfgs="stacked"), dict(cfgs="kept,kept"), dict(speed="pause"),
                       dict(views="s24-up1,s24-up1"), dict(views="s1-up4"), dict(views="s24-up3junk"), dict(proof="0")):
            with self.subTest(params=params), self.assertRaises(ValueError):
                ref.check_config(dict(set="perf", **params))
        with self.assertRaises(ValueError):
            json.loads('{"set":"perf","set":"reference"}', object_pairs_hook=ref.unique)

    def test_orders(self):
        modes = [mode for _, _, mode in ref.schedule(3, 6)]
        self.assertEqual(len(set(tuple(modes[i:i+3]) for i in range(0, 18, 3))), 6)
        for i in range(3):
            self.assertEqual(set(modes[i:9:3]), set(ref.MODES))

    def test_joins(self):
        row = dict(same=True, threadId=1, unity=11, callback=11, issueAt=11, end=11, preceding=10,
                   cap=8, lowerId=8, hostId=8, viewId=8, packet=8, hostPacket=8, reason="", fault="",
                   maps=1, issues=1, frames=1, lowers=1, hosts=1, views=1, game=600, absolute=630000,
                   mapId=2, bandId=4, pawnCount=50, x=63.5, z=575.5, size=24, camera=True, clean=True,
                   on=True, hostPayload=True, marker=True, requests=3, viewPayload=True, snapshotInLower=True,
                   snapshots=3, **{k: 0 for k in ref.PARTS + ref.ALLOC})
        row.update(map=400, frame=500, lower=100, snapshot=60, issue=200, mapList=90, viewed=30)
        lock = dict(tick=600, abs=630000, map=2, band=4, pawns=50, x=63, z=575)
        def check(r):
            ref.join(r, dict(unity=10, packet=7), lock, dict(thread=1))
        check(row)
        for key, value in (("lowerId", 7), ("preceding", 8), ("frames", 2), ("snapshot", 101),
                           ("snapshotInLower", False), ("snapshots", 2), ("camera", False), ("mapB", -1)):
            with self.subTest(key=key), self.assertRaises(ValueError):
                check(dict(row, **{key: value}))
        row.update(sections=3, kept=10, drawn=4, culled=5, records=0, refreshes=0)
        result = ref.metrics(row, 1000)
        self.assertEqual((result["main"], result["captureSide"], result["lowerExSnapshot"]), (900, 420, 40))

    def test_sealed(self):
        r = dict(run=True, reach=1, keep=True, requests=0, passes=0, floors=0, requestAt=-1, compositeAt=-1,
                 lowerPayload=False, viewPayload=False, failed=0, skipped=0, viewSkip=0, recordSkips=0,
                 sect=0, dyn=0, drawn=0, culled=0, live=0, kept=0, sections=0, entries=0, records=0,
                 refreshes=0, reused=0)
        ref.workload(r, 0, "kept")
        with self.assertRaises(ValueError):
            ref.workload(r, 3, "kept")
        with self.assertRaises(ValueError):
            ref.workload(dict(r, entries=1), 0, "kept")

    def test_drift_and_replication(self):
        def result(data):
            return ref.compare(data)[2][0]
        self.assertEqual(result(table())["verdict"], "consistent direction")
        self.assertIn("replication", result(table()[:18])["flags"])
        for k, val, flag in (("otherCapture", .2, "sentinel"), ("nonIssueMap", .4, "sentinel"),
                             ("main", .39, "sign"), ("main", .5, "spread"), ("featurePlusIssue", .4, "spread")):
            data = table()
            data[1 if k == "featurePlusIssue" else 0][k] = val
            self.assertIn(flag, result(data)["flags"])
        data = table()
        for r in data[18:]:
            r["main"] += .5
        self.assertIn("spread", result(data)["flags"])

    def test_quantiles(self):
        self.assertEqual(ref.summarize([dict(ms=i) for i in range(1, 101)]), dict(ms=50.5, ms_p95=95, ms_p99=99))

    def test_invalid_audits(self):
        cleanup = dict.fromkeys(("inputsUnchanged", "modsUnchanged", "ownedGameStopped", "ownedProcessStopped",
                                 "watchdogStopped", "passed"), True)
        result = dict(status="passed", caseStatus="passed", validationStatus="passed", unexpectedErrorCount=0,
                      processExit=0, startupClean=True, hostFailure=None, runtimeIdentity=True, runtimeIdentityReasons=[],
                      cleanup=cleanup, steamDisabled=True)
        power = dict.fromkeys(("start", "end"), dict(source="AC Power", lowPowerMode=0, knownThrottling=False))
        log = "SteamAPI.Init() failed"
        ref.validate_result(result, power, cleanup, log)
        for key in ("runtimeIdentity", "steamDisabled", "startupClean"):
            with self.assertRaises(ValueError):
                ref.validate_result(dict(result, **{key: False}), power, cleanup, log)
        with self.assertRaises(ValueError):
            ref.validate_result(result, power, cleanup, "")
        with self.assertRaises(ValueError):
            ref.validate_result(dict(result, cleanup={}), power, {}, log)
        with self.assertRaises(ValueError):
            ref.validate_result(result, dict(power, end=dict(power["end"], knownThrottling=True)), cleanup, log)

    def test_duplicate_launch(self):
        with self.assertRaisesRegex(ValueError, "duplicate run"):
            ref.analyze([Path("a"), Path("a")], None, False)
        with patch.object(ref, "audit", return_value=({"reference-lock": [], "stacked-check": []}, [], {"install": {}}, (1, 2), "hash")), \
             patch.object(ref, "timing", return_value=([], [])), self.assertRaisesRegex(ValueError, "duplicate process"):
            ref.analyze([Path("a"), Path("b")], None, False)


if __name__ == "__main__":
    unittest.main()

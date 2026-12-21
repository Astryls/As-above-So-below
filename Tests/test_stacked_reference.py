"""Offline regression tests. No game or third-party Python packages required."""

import json
import unittest
from unittest.mock import patch
from pathlib import Path

import stacked_reference as ref


def table(calibration=False):
    data = []
    for rotation, tag in enumerate(("a", "b", "c")):
        for name, cycle, mode in ref.schedule(3, 6, rotation, calibration):
            cost = {"view": 0.4, "kept": 0.7, "live": 0.73, "a": .5, "aa": .5, "dose": 1}[mode]
            data.append(dict(rotation=rotation, stalls=0, gc0=0, gc1=0, gc2=0, snapshotMs=.05,
                             totalRecords=0, totalRefreshes=0, expectedRecords=0, doseMs=.5 if mode == "dose" else 0,
                             tag=tag, floor=3, name=name, cycle=cycle, mode=mode, main=cost,
                             captureSide=cost - .2, nonIssueMap=.15, otherCapture=.05, featurePlusIssue=.002))
    return data


class Reference(unittest.TestCase):
    def test_config(self):
        ref.check_config(dict(set="reference", cycles="6"))
        ref.check_config(dict(set="perf", cfgs="off,kept,live", views="s24-up3"))
        for params in (dict(cycles="3"), dict(rotation="3"), dict(calibrate="1", scene="sealed"),
                       dict(proof="kept", scene="court"), dict(proof="1", rotation="0"), dict(proof="1", cycles="3"), dict(proof="1", perfFrames="60"),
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
        starts = [next(ref.schedule(3, 6, i))[2] for i in range(3)]
        self.assertEqual(tuple(starts), ref.MODES)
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
        row.update(mapPacket=8, entered=100, nextEntry=120, gc0=0, gc1=0, gc2=0, nextGc0=0, nextGc1=0, nextGc2=0,
                   entries=10, doseTicks=0, map=400, frame=500, lower=100, snapshot=60, issue=200, mapList=90, viewed=30)
        lock = dict(tick=600, abs=630000, map=2, band=4, pawns=50, x=63, z=575, size=24)
        def check(r):
            ref.join(r, dict(unity=10, packet=7, nextEntry=100, nextGc0=0, nextGc1=0, nextGc2=0), lock, dict(thread=1))
        check(row)
        first = dict(row, preceding=-1)
        ref.join(first, None, lock, dict(thread=1))
        for k in ("cap", "lowerId", "hostId", "viewId", "packet", "hostPacket"):
            first[k] += 1
        with self.assertRaisesRegex(ValueError, "frame identity"):
            ref.join(first, None, lock, dict(thread=1))
        for key, value in (("nextEntry", 100), ("gc0", 1), ("mapPacket", 9), ("lowerId", 7), ("preceding", 8), ("frames", 2), ("snapshot", 101),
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

    def test_fixture(self):
        world = dict(tile=13, worldSeed="world", activeMods=ref.PACKAGES, biome="TemperateForest", hilliness="Mountainous")
        lock = dict(x=64, z=526, band=4, size=24, tick=600, abs=630000, width=1920, height=1200, pawns=27)
        events = {"world-tile": [world], "sites": [dict(slot=128, surface=1, bands=5, at="(64, 0, 142)")],
                  "map-generated": [dict(tile=13, worldSeed="world", size=[126, 640], seed="71001")],
                  "court-built": [dict(at="(64, 0, 142)", pawns=27)], "reference-lock": [lock]}

        def fixture():
            return ref.fixture(events, dict(scene="court", tile="13"), [3])

        point = dict(observations=dict(cpu=dict(available=True, exit=0, stdout="M5")))
        identity = dict(install=dict(rotation=0), params={}, fixture=fixture(), cpu=ref.cpu_model(dict(start=point, end=point)))
        key = ref.matched_identity(identity)
        self.assertEqual(key, ref.matched_identity(dict(identity, install=dict(rotation=1))))
        self.assertNotEqual(key, ref.matched_identity(dict(identity, cpu="M6")))
        for subject, name in ((world, "tile"), (lock, "x"), (lock, "z"), (lock, "size"), (lock, "pawns")):
            with patch.dict(subject, {name: subject[name] + 1}), self.assertRaises(ValueError):
                fixture()
        with self.assertRaisesRegex(ValueError, "CPU"):
            ref.cpu_model(dict(start=point, end=dict(observations=dict(cpu=dict(available=True, exit=0, stdout="M6")))))

    def test_local_flags_and_ranges(self):
        data = table()
        data[0]["nonIssueMap"] = .8
        data[2]["snapshotMs"] = .4
        pairs, runs, summary = ref.compare(data, "busy")
        self.assertEqual([s["matched"] for s in summary], [17, 18, 17, 17, 17, 17])
        self.assertEqual(runs[0]["affected"], 1)
        self.assertEqual(len(pairs), 108)
        self.assertTrue(summary[0]["adequate"])
        self.assertFalse(ref.compare(data[:36], "busy")[2][0]["adequate"])
        for row in data[36:]:
            row["captureSide"] += .6
        data[0]["captureSide"] = .8
        observed = ref.compare(data, "busy")[2][1]
        self.assertAlmostEqual(observed["median"], .3)
        self.assertEqual(observed["cycleRangeVsHalfMs"], "touches or crosses")
        data[0]["captureSide"] = .1
        self.assertEqual(ref.compare(data, "busy")[2][1]["observed"], "range includes zero")
        for row in data:
            row["captureSide"] = .2
        sealed = ref.compare(data, "sealed")[2][1]
        self.assertEqual((sealed["observed"], sealed["cycleRangeVsHalfMs"]), ("range includes zero", ""))

    def test_pacing_and_refresh(self):
        normal = dict(intervalMs=16, collections0=0, collections1=0, collections2=0, records=0, refreshes=0)
        stalled = dict(normal, intervalMs=86, collections0=1)
        for before, after in [(normal, stalled), (stalled, normal)]:
            pacing = ref.pacing(before, [normal, after])
            self.assertEqual((pacing["stalls"], pacing["gc0"]), (1, 1))
        data = table()
        data[0].update(stalls=1, captureSide=1.1)
        data[5].update(totalRecords=21, totalRefreshes=21, expectedRecords=20)
        pairs, runs, summary = ref.compare(data, "busy")
        self.assertEqual([p["flags"] for p in pairs[:2]], ["stall", "refresh"])
        self.assertEqual(runs[0]["matched"], 4)
        self.assertAlmostEqual(summary[1]["cycleHigh"], .9)
        self.assertEqual(summary[3]["matched"], 18)

    def test_calibration(self):
        data = table(True)
        def controls():
            return ref.compare(data, "busy", True)[2]
        self.assertEqual([s["median"] for s in controls()], [0, 0, .5, .5])
        self.assertTrue(all(s["control"] == "within tolerance" for s in controls()))
        for key, value in (("doseMs", .510), ("main", .4), ("captureSide", 1.2)):
            with patch.dict(data[2], {key: value}):
                self.assertIn("unresolved", [s["control"] for s in controls()])
        with patch.dict(data[1], captureSide=.8):
            self.assertEqual(controls()[1]["control"], "unresolved")
        for row in data[:9]:
            row["stalls"] = 1
        self.assertTrue(all(s["control"] == "unresolved" for s in controls()))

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
        with patch.object(ref, "audit", return_value=({"reference-lock": [], "stacked-check": []}, [], {"install": {}, "params": {}, "cpu": "test", "fixture": {}}, (1, 2), "hash")), \
             patch.object(ref, "timing", return_value=([], [])), self.assertRaisesRegex(ValueError, "duplicate process"):
            ref.analyze([Path("a"), Path("b")], None, False)


if __name__ == "__main__":
    unittest.main()

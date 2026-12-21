"""Audit native RWTF stacked reference runs. Only frozen timing runs enter comparisons."""

import argparse
import csv
import hashlib
import json
import math
import re
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median

ROOT = Path(__file__).resolve().parents[1]
MOD = "1.7/Assemblies/AsAboveSoBelow.dll"
PACKAGES = ["ludeon.rimworld", "local.rwtf.bridge", "brrainz.harmony", "astryl.asabovesobelow2"]
MODES = ("kept", "view", "live")
CONTROLS = ("a", "aa", "dose")
PAIRS = (("kept", "view"), ("live", "view"), ("live", "kept"))
PACKET = "redirect composite recordSkips recorded scene retired disposed disposedView floorDraws reused overlap cleared packetOk".split()
PARTS = "map frame issue pass sect dyn lower mapList viewed snapshot".split()
ALLOC = "mapB frameB issueB lowerB hostB viewB snapshotB".split()


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read(path):
    return json.loads(path.read_text(), object_pairs_hook=unique)


def unique(pairs):
    require(len(pairs) == len(dict(pairs)), "duplicate JSON key")
    return dict(pairs)


def check_config(params):
    """Run before RWTF flattens JSON parameters to environment variables."""
    common = set("set scene screenW screenH seed biome hilliness tile width lower upper".split())
    def number(key, default, lo, hi):
        value = str(params.get(key, default))
        require(value.isascii() and value.isdecimal() and str(int(value)) == value and lo <= int(value) <= hi, key)
        return int(value)

    upper = number("upper", 3, 1, 1000)
    if params["set"] == "reference":
        mode = params.get("proof", "0")
        scene = params.get("scene", "busy")
        require(scene in ("busy", "court", "sealed") and upper >= 3 and mode in ("0", "1", "kept", "dynamic")
                and (mode in ("0", "1") or scene == "busy"), "reference scene, proof or upper")
        allowed = common | {"proof"}
        if mode == "0":
            allowed.update(("cycles", "perfFrames", "rotation", "calibrate"))
            number("cycles", 6, 6, 6)
            number("rotation", 0, 0, 2)
            require(not number("calibrate", 0, 0, 1) or scene == "busy", "calibrate requires busy")
            number("perfFrames", 60, 30, 240)
    else:
        require(params["set"] == "perf" and params.get("scene", "court") in ("busy", "court")
                and params.get("speed", "normal") in ("normal", "ultrafast"), "perf set, scene or speed")
        allowed = common | set("busy cfgs views cycles perfFrames speed perfGrabs uncap".split())
        for spec in (("busy", 170, 0, 10000), ("cycles", 3, 1, 1000), ("perfFrames", 90, 1, 100000),
                     ("perfGrabs", 0, 0, 9), ("uncap", 0, 0, 1)):
            number(*spec)
        labels = params.get("cfgs", "kept,live").split(",")
        require(len(set(labels)) == len(labels) and set(labels) <= set("kept live off refresh norefresh fast".split()), "cfgs")
        views = set()
        for v in params.get("views", "s24-up1,s24-up2,s24-up3,s60-up1,s60-up2,s60-up3").split(","):
            match = re.fullmatch(r"s([1-9][0-9]*(?:\.[0-9]+)?)-up(0|[1-9][0-9]*)(-seam)?", v)
            require(match, "malformed view")
            key = float(match[1]), int(match[2]), match[3]
            require(key[0] <= 60 and key[1] <= upper and key not in views, "duplicate or unavailable view")
            views.add(key)
    require(not (params.keys() - allowed), "unused parameters " + str(params.keys() - allowed))


def validate_result(result, power, cleanup, log):
    require(result["status"] == result["caseStatus"] == result["validationStatus"] == "passed"
            and result["unexpectedErrorCount"] == result["processExit"] == 0
            and result["startupClean"] is True and result["hostFailure"] is None
            and result["runtimeIdentity"] is True and not result["runtimeIdentityReasons"], "failed RWTF audit")
    required = {"inputsUnchanged", "modsUnchanged", "ownedGameStopped", "ownedProcessStopped", "watchdogStopped", "passed"}
    require(cleanup == result["cleanup"] and required <= cleanup.keys()
            and all(v is True for v in cleanup.values()), "incomplete cleanup")
    require(result["steamDisabled"] is True and "SteamAPI.Init() failed" in log, "Steam isolation")
    for point in (power["start"], power["end"]):
        require(point["source"] == "AC Power" and point["lowPowerMode"] == 0
                and point["knownThrottling"] is False, "power or throttling")


def cpu_model(power):
    values = []
    for point in (power["start"], power["end"]):
        cpu = point["observations"]["cpu"]
        require(cpu["available"] is True and cpu["exit"] == 0 and cpu["stdout"].strip(), "unknown CPU model")
        values.append(cpu["stdout"].strip())
    require(values[0] == values[1], "CPU model changed")
    return values[0]


def fixture(events, params, floors):
    world, = events["world-tile"]
    generated, = [m for m in events["map-generated"] if "worldSeed" in m]
    sites, = events["sites"]
    court = params.get("scene") == "court"
    built, = events["court-built" if court else "busy-built"]
    tile = int(params.get("tile", -1))
    width = int(params.get("width", 126))
    require(world["activeMods"] == PACKAGES and world["worldSeed"] == generated["worldSeed"]
            and world["tile"] == generated["tile"] and (tile < 0 or tile == world["tile"])
            and world["biome"] == params.get("biome", "TemperateForest")
            and world["hilliness"] == params.get("hilliness", "Mountainous")
            and generated["seed"] == params.get("seed", "71001")
            and generated["size"] == [width, sites["slot"] * sites["bands"]]
            and sites["surface"] == int(params.get("lower", 1))
            and sites["bands"] == sites["surface"] + 1 + int(params.get("upper", 3)), "world or map mismatch")
    if court:
        require(built["at"] == sites["at"], "court site")
    else:
        require(all(built["counts"][k] > 0 for k in ("item", "plant", "building", "colonist", "animal")), "empty colony")
    views = []
    for floor, lock in zip(floors, events["reference-lock"]):
        require(built["at"] == f"({lock['x']}, 0, {lock['z'] - floor * sites['slot']})"
                and lock["size"] == 24 and lock["pawns"] == built["pawns"]
                and lock["width"] == int(params.get("screenW", 1920))
                and lock["height"] == int(params.get("screenH", 1200)), "fixture camera or pawns")
        views.append({k: lock[k] for k in ("band", "x", "z", "size", "width", "height", "tick", "abs", "pawns")})
    return dict(world=world, generated=generated, built=built, views=views)


def identities(manifest, loaded):
    game, sdk = manifest["game"], manifest["sdkBuild"]
    require(manifest["mods"] == loaded["mods"] == PACKAGES and not manifest["nativeExpansions"]["roots"]
            and loaded["game"] == game["build"] == "1.7.5028 rev893", "unexpected packages or engine")
    game_root = Path(game["launcherContract"]["games"]["1.7"]["root"])
    roots = {**manifest["expectedModRoots"], PACKAGES[0]: str(game_root / "Data/Core")}
    require([x["packageId"] for x in loaded["modRoots"]] == PACKAGES, "loaded roots")
    for item in loaded["modRoots"]:
        root = item["root"]
        require(manifest["rootAliases"].get(root, root) == roots[item["packageId"]], "wrong mod root")

    compiler = sdk["compilerInputHashes"]
    observed = {a["name"]: a["sha256"] for a in loaded["assemblies"]}
    engine = {}
    for name in ("RimWorld", "Waylith", "UnityStubs"):
        key = str(game_root / "RimWorld.app/Contents/MacOS" / (name + ".dll"))
        require(observed[name] == compiler[key], "engine identity " + name)
        engine[name] = observed[name]

    inputs = manifest["inputs"]
    target = inputs["targets"]["astryl.AsAboveSoBelow2"]
    require(target[MOD] == digest(ROOT / MOD) == compiler[str(Path(roots[PACKAGES[-1]]) / MOD)], "target DLL")
    extension = sdk["extensionArtifact"]
    require(extension["sourceSha256"] == digest(ROOT / "Tests/StackedRender.cs"), "adapter source")
    groups = loaded["modAssemblies"]
    require([x["packageId"] for x in groups] == PACKAGES, "loaded assembly groups")
    for group, names, hashes, prefix in (
        (groups[1], {"Rwtf", "Rwtf.Core", "Rwtf.Extension"}, inputs["bridge"], "Assemblies/"),
        (groups[2], {"0Harmony", "HarmonyMod"}, inputs["targets"]["brrainz.harmony"], "1.7/Assemblies/"),
        (groups[3], {"AsAboveSoBelow"}, target, "1.7/Assemblies/"),
    ):
        require({a["name"] for a in group["assemblies"]} == names, "unexpected mod assemblies")
        for a in group["assemblies"]:
            require(a["sha256"] == hashes[prefix + a["name"] + ".dll"], "assembly hash " + a["name"])
            if a["name"] == "Rwtf.Extension":
                require(all(a[k] == extension["identity"][k] for k in ("mvid", "sha256")), "extension identity")
    return engine


def audit(path):
    result = read(path / "result.json")
    hashes = result["evidenceHashes"]
    require({"manifest.json", "events.jsonl", "game.log", "power-context.json", "cleanup.json",
             "log-review.json", "watchdog-audit.json"} <= hashes.keys(), "incomplete evidence")
    for name, expected in hashes.items():
        require(Path(name).name == name and digest(path / name) == expected, "evidence hash " + name)
    power = read(path / "power-context.json")
    validate_result(result, power, read(path / "cleanup.json"), (path / "game.log").read_text())
    m = read(path / "manifest.json")
    require(m["case"] == "aasb.stacked-render" and m["rendered"] is True and m["runId"] == path.name
            and m["progression"]["mode"] == "native-frames-v1" and m["parameters"]["set"] == "reference"
            and m["powerContextStart"] == power["start"]
            and f"-savedatafolder={path / 'profile'}" in m["command"], "wrong run, profile or power record")
    events = defaultdict(list)
    for line in (path / "events.jsonl").read_text().splitlines():
        event = json.loads(line, object_pairs_hook=unique)
        events[event["type"]].append(event["data"])
    loaded, = events["loaded"]
    engine = identities(m, loaded)
    require([v["stage"] for v in events["fixture-validation"]] ==
            ["preflight", "after-warmup", "checkpoint", "end", "reload"]
            and all(v["passed"] is True and v["supported"] is True for v in events["fixture-validation"]),
            "fixture lifecycle")
    checks = events["stacked-check"]
    require(checks and all(v["pass"] is True for v in checks), "failed adapter check")
    install, = events["reference-install"]
    params = m["parameters"]
    check_config(params)
    scene, proof = params.get("scene", "busy"), params.get("proof", "0")
    calibration = params.get("calibrate", "0") == "1"
    require(install["scene"] == scene and install["proof"] == proof
            and install["calibrate"] is calibration and install["rotation"] == int(params.get("rotation", 0))
            and install["proofHooks"] == {"0": 0, "1": 7, "kept": 7, "dynamic": 8}[proof] and install["guard"] is True
            and install["frequency"] > 0 and install["presentation"] in ("FifoKHR", "MailboxKHR", "ImmediateKHR"),
            "instrumentation or scene mismatch")
    require(bool(events["shot"]) == (proof != "0") and not events["perf"], "mixed proof and timing")
    labels = Counter(v["label"] for v in checks)
    require(install["refresh"] >= 0 and not events["perf-memory"], "invalid settings or mixed measurements")
    for key in ("reference hook isolation", "reference restored", "unpatched default draws"):
        require(labels[key] == 1, "missing " + key)
    locks = events["reference-lock"]
    floors = [3] if scene == "sealed" or proof != "0" or calibration else [1, 2, 3]
    require(install["floors"] == floors and len(locks) == len(floors), "incomplete views")
    sites, = events["sites"]
    for floor, lock in zip(floors, locks):
        require(lock["band"] == sites["surface"] + floor and lock["fingerprint"] and lock["pawns"] > 0
                and all(lock[key] == locks[0][key] for key in ("tick", "abs", "fingerprint", "map", "width", "height", "x"))
                and lock["z"] - locks[0]["z"] == (floor - floors[0]) * sites["slot"], "view lock")
    for key in ("idle preflight", "preflight map and gate installed", "frozen and complete", "render totals between idle intervals"):
        require(labels[key] == len(floors), "missing " + key)
    rows = [r for batch in events["reference-rows"] for r in batch]
    grouped = groups(rows, "name")
    checked = {v["label"]: v["data"] for v in checks}
    for (name,), block in grouped.items():
        stats = checked["reference " + name]
        require(stats["count"] == len(block) and stats["bad"] == 0 and stats["took"] == install["take"]
                and stats["rejected"] == sum(r["reason"] != "" for r in block)
                and all(r["n"] == i and r["Window"] is (install["warm"] < i <= install["warm"] + install["take"])
                        for i, r in enumerate(block, 1)), "invalid block " + name)
    require(len(grouped) == sum(k.startswith("reference up") for k in labels), "missing block")
    totals = [v["data"] for v in checks if v["label"] == "render totals between idle intervals"]
    for lock, stats in zip(locks, totals):
        wanted = sum(r["viewPayload"] for r in rows if r["bandId"] == lock["band"])
        require(stats["redirects"] == stats["composites"] == stats["wanted"] == wanted
                and stats["skips"] == stats["KeptSetsAlive"] == 0, "render totals")
    process = result["processIdentity"]
    identity = dict(engine=engine, inputs=m["inputs"], machine=m["machine"], binaries=m["gameBinaries"],
                    params=params, install=install, cpu=cpu_model(power), fixture=fixture(events, params, floors),
                    seed=m["seed"], recipe=m["initialWorldRecipe"], host=m["hostSourceHashes"])
    return events, rows, identity, (process["pid"], process["startedUTC"]), hashes["events.jsonl"]


def schedule(floor, cycles, rotation=0, calibration=False):
    require(cycles == 6 and rotation in range(3), "unbalanced schedule")
    modes = CONTROLS if calibration else MODES
    for c in range(cycles):
        positions = range(3) if c // 3 % 2 == 0 else (2, 1, 0)
        for position, i in enumerate(positions):
            mode = modes[(rotation + c + i) % 3]
            yield f"up{floor}-{3*c + position + 1}-{mode}", c + 1, mode


def join(r, prev, lock, install):
    require(r["same"] is True and r["threadId"] == install["thread"]
            and r["unity"] == r["callback"] == r["issueAt"] == r["end"]
            and r["mapPacket"] == r["cap"] == r["hostId"] == r["viewId"] == r["packet"] == r["hostPacket"]
            and r["lowerId"] == r["cap"] - int(r["reason"] == "identity" and r["fault"] == "shift")
            and all(r[k] == 1 for k in ("maps", "issues", "frames", "lowers", "hosts", "views")), "frame identity")
    require(0 < r["entered"] < r["nextEntry"] and all(0 <= r[f"gc{i}"] <= r[f"nextGc{i}"] for i in range(3)),
            "invalid monotonic interval or collection count")
    if prev is not None:
        require(prev["nextEntry"] == r["entered"] and all(prev[f"nextGc{i}"] == r[f"gc{i}"] for i in range(3)),
                "missing interval boundary")
        require(prev["unity"] == r["unity"] - 1 == r["preceding"] and prev["packet"] + 1 == r["packet"], "frame gap")
    else:
        require(r["preceding"] == -1, "unexpected previous frame")
    require(r["game"] == lock["tick"] and r["absolute"] == lock["abs"] and r["mapId"] == lock["map"]
            and r["bandId"] == lock["band"] and r["pawnCount"] == lock["pawns"]
            and all(abs(r[k] - lock[k] - .5) < .01 for k in ("x", "z")) and abs(r["size"] - lock["size"]) < .01
            and all(r[k] is True for k in ("camera", "clean", "on", "hostPayload", "marker")), "scene changed")
    require(all(type(r[k]) is int and r[k] >= 0 for k in PARTS + ALLOC)
            and r["sect"] + r["dyn"] <= r["pass"] <= r["issue"] <= r["map"]
            and r["lower"] + r["mapList"] + r["viewed"] <= r["frame"]
            and r["issueB"] <= r["mapB"] and r["lowerB"] + r["hostB"] + r["viewB"] <= r["frameB"]
            and r["map"] > 0 and r["lower"] > 0 and r["mapList"] > 0, "invalid span")
    lower = r["requests"] > 0
    require(r["snapshotInLower"] is lower and r["snapshots"] == 1 + lower + r["viewPayload"]
            and 0 < r["snapshot"] <= r["lower" if lower else "mapList"]
            and r["snapshotB"] <= r["lowerB" if lower else "hostB"], "missing or misplaced shared snapshot")


def workload(r, expected, mode):
    control = mode == "view"
    positive = not control and expected > 0
    require(0 <= r["refreshes"] <= r["records"] and min(r["sections"], r["kept"], r["entries"]) >= 0,
            "invalid cache counts")
    require(r["run"] is (not control) and r["reach"] == int(not control) and r["keep"] is (mode != "live")
            and r["requests"] == r["passes"] == r["floors"] == (expected if positive else 0)
            and r["requestAt"] == r["compositeAt"] == (r["unity"] if positive else -1)
            and r["lowerPayload"] is positive and r["viewPayload"] is positive
            and r["failed"] == r["skipped"] == r["viewSkip"] == r["recordSkips"] == 0, "gate, payload or skip")
    if positive:
        require(min(r["pass"], r["sect"], r["dyn"], r["viewed"]) > 0, "missing lower work")
        if mode != "live" and r["Window"]:
            require(min(r["sections"], r["kept"], r["entries"]) > 0, "no reuse")
    else:
        require(all(r[k] == 0 for k in ("sect", "dyn", "drawn", "culled", "live")) and (not control or r["pass"] == 0), "residual draw")
    if mode == "live" or not positive:
        require(all(r[k] == 0 for k in ("kept", "sections", "entries", "records", "refreshes", "reused")), "cache residue")


def metrics(r, frequency):
    ms = 1000 / frequency
    return {
        "intervalMs": (r["nextEntry"] - r["entered"]) * ms,
        "doseMs": r["doseTicks"] * ms,
        **{f"collections{i}": r[f"nextGc{i}"] - r[f"gc{i}"] for i in range(3)},
        "main": (r["map"] + r["frame"]) * ms,
        "captureSide": (r["issue"] + r["lower"] + r["mapList"] + r["viewed"]) * ms,
        "nonIssueMap": (r["map"] - r["issue"]) * ms,
        "otherCapture": (r["frame"] - r["lower"] - r["mapList"] - r["viewed"]) * ms,
        "lowerExSnapshot": (r["lower"] - (r["snapshot"] if r["snapshotInLower"] else 0)) * ms,
        "featurePlusIssue": (r["issue"] + r["lower"] + r["viewed"]) * ms,
        "mainBytes": r["mapB"] + r["frameB"],
        "captureSideBytes": r["issueB"] + r["lowerB"] + r["hostB"] + r["viewB"],
        **{k + "Ms": r[k] * ms for k in PARTS},
        **{k: r[k] for k in ALLOC + ["sections", "kept", "entries", "drawn", "culled", "records", "refreshes"]},
    }


def summarize(samples):
    out = {}
    for key in samples[0]:
        values = sorted(r[key] for r in samples)
        out[key] = median(values)
        for q in (95, 99):
            out[f"{key}_p{q}"] = values[math.ceil(len(values) * q / 100) - 1]
    return out


def pacing(inbound, values):
    # Intervals run from one map entry to the next. Include both edges of the window.
    intervals = [inbound, *values]
    return dict(stalls=sum(v["intervalMs"] >= 50 for v in intervals),
                longestMs=max(v["intervalMs"] for v in intervals),
                **{f"gc{i}": sum(v[f"collections{i}"] for v in intervals) for i in range(3)},
                totalRecords=sum(v["records"] for v in values),
                totalRefreshes=sum(v["refreshes"] for v in values))


def timing(tag, events, rows, identity):
    cfg, params = identity["install"], identity["params"]
    warm, take, cycles = cfg["warm"], cfg["take"], cfg["cycles"]
    require(cfg["proof"] == "0" and warm == 45 and 30 <= take <= 240
            and take == int(params.get("perfFrames", 60)) and cycles == 6, "timing config")
    require(len(rows) == len(cfg["floors"]) * cycles * 3 * (warm + take), "incomplete schedule")
    blocks, raw = [], []
    it = iter(rows)
    for floor, lock in zip(cfg["floors"], events["reference-lock"]):
        prev = None
        expected = 0 if cfg["scene"] == "sealed" else floor
        start = len(raw)
        for name, cycle, mode in schedule(floor, cycles, cfg["rotation"], cfg["calibrate"]):
            values = []
            for n in range(1, warm + take + 1):
                r = next(it)
                require((r["name"], r["cycle"], r["mode"], r["n"], r["expected"]) == (name, cycle, mode, n, expected)
                        and r["Window"] is (n > warm) and r["fault"] == r["reason"] == "" and r["bypassed"] == 0
                        and not any(r[k] for k in PACKET), "wrong timing row " + name)
                join(r, prev, lock, cfg)
                workload(r, expected, mode)
                require(0 <= r["doseTicks"] <= r["issue"] and
                        (r["doseTicks"] >= cfg["frequency"] // 2000 if mode == "dose" else r["doseTicks"] == 0),
                        "missing or misplaced calibration")
                prev = r
                data = metrics(r, cfg["frequency"])
                raw.append(dict(tag=tag, floor=floor, **{k: v for k, v in r.items() if k not in PACKET}) | data)
                if n == warm:
                    inbound = data
                if n > warm:
                    values.append(data)
            blocks.append(dict(tag=tag, floor=floor, cycle=cycle, mode=mode, name=name, rotation=cfg["rotation"],
                               excluded=warm, accepted=take, **summarize(values), **pacing(inbound, values)))
        typical = median(r["intervalMs"] for r in raw[start:] if r["Window"])
        for b in blocks[-cycles * 3:]:
            b["expectedRecords"] = round(b["entries"] * take * typical / (1000 * cfg["refresh"])) if cfg["refresh"] else 0
    return raw, blocks


def proof(path, events, rows, identity):
    cfg = identity["install"]
    lock, = events["reference-lock"]
    dynamic = cfg["proof"] == "dynamic"
    sealed = cfg["scene"] == "sealed"
    require(cfg["proof"] != "0" and cfg["cycles"] == 0 and cfg["warm"] == 10 and cfg["take"] == 8, "proof config")
    checks = {v["label"]: v["data"] for v in events["stacked-check"]}
    released = checks["retired packets and released references"]
    require(released["pending"] == released["held"] == released["KeptSetsAlive"] == 0 and
            (sealed or min(released["sets"], released["images"]) > 0), "retirement")
    if dynamic:
        require("isolated dynamic opening predicate" in checks, "missing predicate")
    else:
        abort, end = checks["abort workload"], checks["abort retirement"]
        kept = cfg["proof"] == "kept"
        counts = [abort[k] for k in ("sections", "reused", "held", "KeptEntries", "KeptSetsAlive")]
        require("mid-block abort restored" in checks and end["remaining"] == 0 and abort["packet"] > rows[-1]["packet"]
                and abort["mode"] == ("kept" if kept else "live")
                and (min(counts) > 0 and end["drops"] > 0 if kept else not any(counts)), "abort recovery")
    expected = Counter() if dynamic else Counter(identity=1, missing=18) if sealed else Counter(identity=1, gate=2, skip=1, reuse=2)
    require(Counter(r["reason"] for r in rows if r["reason"]) == expected, "wrong negative controls")
    prev = None
    for r in rows:
        join(r, prev, lock, cfg)
        prev = r
        require(r["packetOk"] is True and r["recorded"] == r["scene"] == r["retired"] == 1
                and r["disposed"] == int(r["lowerPayload"]) and r["disposedView"] == int(r["viewPayload"])
                and r["redirect"] == r["composite"] == int(r["viewPayload"])
                and r["floorDraws"] == r["passes"] and r["recordSkips"] == r["doseTicks"] == 0
                and r["cleared"] is r["lowerPayload"]
                and r["reused"] == (r["entries"] if r["passes"] and r["keep"] else 0), "packet lifecycle")
        if not r["reason"]:
            workload(r, 0 if sealed else 3, r["mode"])
        if r["overlap"]:
            require(r["passes"] == 3 and r["mode"] == "kept", "wrong held packet")
    if dynamic:
        normal = rows[0]["drawn"]
        require({r["mode"] for r in rows} == {"dynamic", "kept"} and rows[-1]["drawn"] == normal
                and len({r["drawn"] + r["culled"] for r in rows}) == 1
                and all((r["drawn"] > normal and r["bypassed"] > 0) if r["mode"] == "dynamic"
                        else (r["drawn"] == normal and not r["bypassed"]) for r in rows), "dynamic predicate")
    elif not sealed:
        held, = [i for i, r in enumerate(rows) if r["overlap"]]
        require(rows[held + 1]["mode"] == "view" and not rows[held + 1]["redirect"], "no held/control overlap")
    shots = [s["name"] for s in events["shot"]]
    if dynamic:
        names = ["up3-1-kept", "up3-2-dynamic", "up3-3-kept"]
    elif sealed:
        names = ["up3-1-kept", "up3-2-view", "up3-3-live", "up3-4-kept", "up3-7-kept"]
    else:
        names = ["up3-1-kept", "up3-3-view", "up3-4-live", "up3-5-kept", "up3-11-kept"]
    require(shots == names + ["restored"] and set(names) <= {r["name"] for r in rows}
            and all(s["band"] == lock["band"] and s["size"] == lock["size"] and s["stacked"] is True
                    and s["centre"] == f"({lock['x']}, 0, {lock['z']})" for s in events["shot"]), "proof screenshots")
    return {s: digest(path / (s + ".png")) for s in shots}


def groups(rows, *keys):
    result = defaultdict(list)
    for r in rows:
        result[tuple(r[k] for k in keys)].append(r)
    return result


def mark_blocks(view):
    sentinels = ("nonIssueMap", "otherCapture")
    baseline = {s: median(b[s] for b in view) for s in sentinels}
    for run in groups(view, "tag").values():
        local = {s: median(b[s] for b in run) for s in sentinels}
        for arm in groups(run, "mode").values():
            snapshot = median(b["snapshotMs"] for b in arm)
            for b in arm:
                b["drift"] = ",".join(s for s in sentinels if any(
                    abs(b[s] - ref) > max(.010, .20 * ref) for ref in (baseline[s], local[s])))
                b["snapshotDrift"] = abs(b["snapshotMs"] - snapshot) > max(.010, .20 * snapshot)


def pair_flags(left, right, metric):
    flags = set()
    for b in (left, right):
        if b["stalls"]:
            flags.add("stall")
        if any(b[f"gc{i}"] for i in range(3)):
            flags.add("gc")
        if not b["totalRecords"] == b["totalRefreshes"] == b["expectedRecords"]:
            flags.add("refresh")
        if b["snapshotDrift"]:
            flags.add("snapshot")
        if metric == "main" and b["drift"]:
            flags.update(b["drift"].split(","))
    if left["mode"] in CONTROLS and left["totalRecords"] != right["totalRecords"]:
        flags.add("refresh")
    return ",".join(sorted(flags))


def compare(blocks, scene, calibration=False):
    """All contrasts include affected pairs. The subset is a sensitivity diagnostic."""
    pairs, launches, summaries = [], [], []
    contrasts = (("aa", "a"), ("dose", "a")) if calibration else PAIRS
    for (floor,), view in groups(blocks, "floor").items():
        mark_blocks(view)
        for left, right in contrasts:
            for metric in ("main", "captureSide"):
                key = dict(floor=floor, contrast=left + "-" + right, metric=metric)
                series = []
                for (tag,), run in groups(view, "tag").items():
                    deltas, clean, affected = [], [], []
                    for (cycle,), trio in groups(run, "cycle").items():
                        by = {b["mode"]: b for b in trio}
                        d = by[left][metric] - by[right][metric]
                        flags = pair_flags(by[left], by[right], metric)
                        deltas.append(d)
                        (affected if flags else clean).append(d)
                        pairs.append(dict(**key, tag=tag, cycle=cycle, order="/".join(by), delta=d, flags=flags))
                    def spread(mode):
                        v = [b[metric] for b in run if b["mode"] == mode]
                        return max(v) - min(v)
                    series.append(dict(**key, tag=tag, rotation=run[0]["rotation"],
                                       median=median(deltas), low=min(deltas), high=max(deltas),
                                       matched=len(clean), matchedMedian=median(clean) if clean else None,
                                       affected=len(affected), affectedMedian=median(affected) if affected else None,
                                       leftSpread=spread(left), rightSpread=spread(right),
                                       emptyProxy=max((b["featurePlusIssue"] for b in run if b["mode"] == "view"), default=None)))
                launches.extend(series)
                values = [r["median"] for r in series]
                lo, hi = min(r["low"] for r in series), max(r["high"] for r in series)
                adequate = sorted(r["rotation"] for r in series) == [0, 1, 2] and all(r["matched"] >= 4 for r in series)
                direction = "positive" if lo > 0 else "negative" if hi < 0 else "range includes zero"
                budget = ""
                if (scene, floor, left, right, metric) == ("busy", 3, "kept", "view", "captureSide"):
                    budget = "below" if hi < .5 else "above" if lo > .5 else "touches or crosses"
                check = ""
                if calibration:
                    target = .5 if left == "dose" else 0
                    within = (all(abs(v - target) <= .050 for v in values)
                              and max(abs(lo - target), abs(hi - target)) <= .150
                              and all(.500 <= b["doseMs"] <= .505 for b in view if b["mode"] == "dose"))
                    check = "within tolerance" if within and adequate else "unresolved"
                summaries.append(dict(**key, launches=len(values), median=median(values), low=min(values), high=max(values),
                                      cycleLow=lo, cycleHigh=hi, observed=direction, matched=sum(r["matched"] for r in series),
                                      adequate=adequate, cycleRangeVsHalfMs=budget, control=check))
    if calibration:
        for controls in groups(summaries, "metric").values():
            passed = all(row["control"] == "within tolerance" for row in controls)
            for row in controls:
                row["calibration"] = "within tolerance" if passed else "unresolved"
    return pairs, launches, summaries


def matched_identity(identity):
    # Rotation varies by design. A thread ID belongs to its process.
    return {**identity, "params": {k: v for k, v in identity["params"].items() if k != "rotation"},
            "install": {k: v for k, v in identity["install"].items() if k not in ("rotation", "thread")}}


def write(path, rows):
    with path.open("x", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)


def analyze(paths, out, diagnostic):
    raw, blocks, audit_rows = [], [], []
    require(len({p.name for p in paths}) == len(paths), "duplicate run tag")
    processes, evidence = set(), set()
    reference = None
    for path in paths:
        events, rows, identity, process, event_hash = audit(path)
        require(process not in processes and event_hash not in evidence, "duplicate process or evidence")
        processes.add(process)
        evidence.add(event_hash)
        if reference is None:
            reference = matched_identity(identity)
        require(matched_identity(identity) == reference, "incompatible scene, engine, host, settings or build")
        shots = {}
        if diagnostic:
            shots = proof(path, events, rows, identity)
            raw.extend(dict(tag=path.name, **r) for r in rows)
        else:
            samples, table = timing(path.name, events, rows, identity)
            raw.extend(samples)
            blocks.extend(table)
        audit_rows.append(dict(path=str(path), process=process, events=event_hash, install=identity["install"],
                               cpu=identity["cpu"], fixture=identity["fixture"], locks=events["reference-lock"], checks=events["stacked-check"], shots=shots))
    out.mkdir(parents=True, exist_ok=False)
    (out / "audit.json").write_text(json.dumps(audit_rows, indent=2) + "\n")
    write(out / ("proof.csv" if diagnostic else "raw.csv"), raw)
    if not diagnostic:
        cfg = reference["install"]
        pairs, launches, summaries = compare(blocks, cfg["scene"], cfg["calibrate"])
        for key, data in (("blocks", blocks), ("cycles", pairs), ("launches", launches), ("summary", summaries)):
            write(out / (key + ".csv"), data)
        for v in summaries:
            print(f"+{v['floor']} {v['contrast']} {v['metric']} {v['median']:.3f} ms "
                  f"cycles [{v['cycleLow']:.3f}, {v['cycleHigh']:.3f}] {v['matched']}/{6*v['launches']} matched "
                  f"{v.get('calibration', 'descriptive only')}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--proof", action="store_true", help="audit proof packets only, without producing timing tables")
    parser.add_argument("--check-config", type=Path, help="lint one RWTF config before launch")
    parser.add_argument("--out", type=Path, help="new output directory")
    parser.add_argument("runs", type=Path, nargs="*", help="matching, validated RWTF run directories")
    args = parser.parse_args()
    if args.check_config and not (args.runs or args.out or args.proof):
        check_config(json.loads(args.check_config.read_text(), object_pairs_hook=unique)["parameters"])
    elif args.out and args.runs and not args.check_config:
        analyze([p.resolve() for p in args.runs], args.out, args.proof)
    else:
        parser.error("supply --check-config CONFIG or [--proof] --out DIR RUN ...")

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
        require(scene in ("busy", "court", "sealed") and upper >= 3 and mode in ("0", "1", "dynamic")
                and (mode != "dynamic" or scene == "busy"), "reference scene, proof or upper")
        allowed = common | {"proof"}
        if mode == "0":
            allowed.update(("cycles", "perfFrames"))
            require(number("cycles", 3, 3, 12) % 3 == 0, "cycles")
            number("perfFrames", 60, 30, 240)
    else:
        require(params["set"] == "perf" and params.get("scene", "court") in ("busy", "court")
                and params.get("speed", "normal") in ("normal", "ultrafast"), "perf set, scene or speed")
        allowed = common | set("busy cfgs views cycles perfFrames speed perfGrabs uncap".split())
        for spec in (("busy", 170, 0, 10000), ("cycles", 3, 1, 1000), ("perfFrames", 90, 1, 100000),
                     ("perfGrabs", 0, 0, 9), ("uncap", 1, 0, 1)):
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
    require(scene in ("busy", "court", "sealed") and proof in ("0", "1", "dynamic")
            and install["scene"] == scene and install["proof"] == proof
            and install["proofHooks"] == {"0": 0, "1": 7, "dynamic": 8}[proof] and install["guard"] is True
            and install["frequency"] > 0 and install["presentation"] in ("FifoKHR", "MailboxKHR", "ImmediateKHR"),
            "instrumentation or scene mismatch")
    require(bool(events["shot"]) == (proof != "0") and not events["perf"], "mixed proof and timing")
    labels = Counter(v["label"] for v in checks)
    require(install["refresh"] >= 0 and not events["perf-memory"], "invalid settings or mixed measurements")
    for key in ("reference hook isolation", "reference restored", "unpatched default draws"):
        require(labels[key] == 1, "missing " + key)
    locks = events["reference-lock"]
    floors = [3] if scene == "sealed" or proof != "0" else [1, 2, 3]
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
                    params=params, install=install, width=locks[0]["width"], height=locks[0]["height"],
                    seed=m["seed"], recipe=m["initialWorldRecipe"], host=m["hostSourceHashes"])
    return events, rows, identity, (process["pid"], process["startedUTC"]), hashes["events.jsonl"]


def schedule(floor, cycles):
    require(3 <= cycles <= 12 and cycles % 3 == 0, "unbalanced cycles")
    for c in range(cycles):
        positions = range(3) if c // 3 % 2 == 0 else (2, 1, 0)
        for position, i in enumerate(positions):
            mode = MODES[(c + i) % 3]
            yield f"up{floor}-{3*c + position + 1}-{mode}", c + 1, mode


def join(r, prev, lock, install):
    require(r["same"] is True and r["threadId"] == install["thread"]
            and r["unity"] == r["callback"] == r["issueAt"] == r["end"]
            and r["cap"] == r["hostId"] == r["viewId"] == r["packet"] == r["hostPacket"]
            and r["lowerId"] == r["cap"] - int(r["reason"] == "identity" and r["fault"] == "shift")
            and all(r[k] == 1 for k in ("maps", "issues", "frames", "lowers", "hosts", "views")), "frame identity")
    if prev is not None:
        require(prev["unity"] == r["unity"] - 1 == r["preceding"] and prev["packet"] + 1 == r["packet"], "frame gap")
    else:
        require(r["preceding"] == -1, "unexpected previous frame")
    require(r["game"] == lock["tick"] and r["absolute"] == lock["abs"] and r["mapId"] == lock["map"]
            and r["bandId"] == lock["band"] and r["pawnCount"] == lock["pawns"]
            and all(abs(r[k] - lock[k] - .5) < .01 for k in ("x", "z")) and abs(r["size"] - 24) < .01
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
        "main": (r["map"] + r["frame"]) * ms,
        "captureSide": (r["issue"] + r["lower"] + r["mapList"] + r["viewed"]) * ms,
        "nonIssueMap": (r["map"] - r["issue"]) * ms,
        "otherCapture": (r["frame"] - r["lower"] - r["mapList"] - r["viewed"]) * ms,
        "lowerExSnapshot": (r["lower"] - (r["snapshot"] if r["snapshotInLower"] else 0)) * ms,
        "featurePlusIssue": (r["issue"] + r["lower"] + r["viewed"]) * ms,
        "mainBytes": r["mapB"] + r["frameB"],
        "captureSideBytes": r["issueB"] + r["lowerB"] + r["hostB"] + r["viewB"],
        **{k + "Ms": r[k] * ms for k in PARTS},
        **{k: r[k] for k in ALLOC + ["sections", "kept", "drawn", "culled", "records", "refreshes"]},
    }


def summarize(samples):
    out = {}
    for key in samples[0]:
        values = sorted(r[key] for r in samples)
        out[key] = median(values)
        for q in (95, 99):
            out[f"{key}_p{q}"] = values[math.ceil(len(values) * q / 100) - 1]
    return out


def timing(tag, events, rows, identity):
    cfg, params = identity["install"], identity["params"]
    warm, take, cycles = cfg["warm"], cfg["take"], cfg["cycles"]
    require(cfg["proof"] == "0" and warm == 45 and 30 <= take <= 240
            and take == int(params.get("perfFrames", 60)) and cycles == int(params.get("cycles", 3)), "timing config")
    require(len(rows) == len(cfg["floors"]) * cycles * 3 * (warm + take), "incomplete schedule")
    blocks, raw = [], []
    it = iter(rows)
    for floor, lock in zip(cfg["floors"], events["reference-lock"]):
        prev = None
        expected = 0 if cfg["scene"] == "sealed" else floor
        for name, cycle, mode in schedule(floor, cycles):
            values = []
            for n in range(1, warm + take + 1):
                r = next(it)
                require((r["name"], r["cycle"], r["mode"], r["n"], r["expected"]) == (name, cycle, mode, n, expected)
                        and r["Window"] is (n > warm) and r["fault"] == r["reason"] == "" and r["bypassed"] == 0
                        and not any(r[k] for k in PACKET), "wrong timing row " + name)
                join(r, prev, lock, cfg)
                workload(r, expected, mode)
                prev = r
                data = metrics(r, cfg["frequency"])
                raw.append(dict(tag=tag, floor=floor, **{k: v for k, v in r.items() if k not in PACKET}) | data)
                if n > warm:
                    values.append(data)
            blocks.append(dict(tag=tag, floor=floor, cycle=cycle, mode=mode, name=name,
                               excluded=warm, accepted=take, **summarize(values)))
    return raw, blocks


def proof(path, events, rows, identity):
    cfg = identity["install"]
    lock, = events["reference-lock"]
    dynamic = cfg["proof"] == "dynamic"
    sealed = cfg["scene"] == "sealed"
    require(cfg["proof"] != "0" and cfg["cycles"] == 0 and cfg["warm"] == 10 and cfg["take"] == 8, "proof config")
    labels = {v["label"] for v in events["stacked-check"]}
    require("retired packets and released references" in labels and
            ("isolated dynamic opening predicate" if dynamic else "mid-block abort restored") in labels, "proof recovery")
    expected = Counter() if dynamic else Counter(identity=1, missing=18) if sealed else Counter(identity=1, gate=2, skip=1, reuse=2)
    require(Counter(r["reason"] for r in rows if r["reason"]) == expected, "wrong negative controls")
    prev = None
    for r in rows:
        join(r, prev, lock, cfg)
        prev = r
        require(r["packetOk"] is True and r["recorded"] == r["scene"] == r["retired"] == 1
                and r["disposed"] == int(r["lowerPayload"]) and r["disposedView"] == int(r["viewPayload"])
                and r["redirect"] == r["composite"] == int(r["viewPayload"])
                and r["floorDraws"] == r["passes"] and r["recordSkips"] == 0, "packet lifecycle")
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
    require(shots[-1] == "restored" and len(shots) == (4 if dynamic else 6), "proof screenshots")
    return {s: digest(path / (s + ".png")) for s in shots}


def groups(rows, *keys):
    result = defaultdict(list)
    for r in rows:
        result[tuple(r[k] for k in keys)].append(r)
    return result


def compare(blocks):
    """Pair block medians within each cycle. Never pool frames or subtract across launches."""
    pairs, launches, verdicts = [], [], []
    for (floor,), view in groups(blocks, "floor").items():
        sentinels = ("nonIssueMap", "otherCapture")
        baseline = {s: median(b[s] for b in view) for s in sentinels}
        for (tag,), run in groups(view, "tag").items():
            local = {s: median(b[s] for b in run) for s in sentinels}
            for b in run:
                b["drift"] = ",".join(s for s in sentinels if any(
                    abs(b[s] - ref) > max(.010, .20 * ref) for ref in (baseline[s], local[s])))
            observer = max(b["featurePlusIssue"] for b in run if b["mode"] == "view")
            for left, right in PAIRS:
                for metric in ("main", "captureSide"):
                    spread = {}
                    for mode in (left, right):
                        values = [b[metric] for b in run if b["mode"] == mode]
                        spread[mode] = max(values) - min(values)
                    common = dict(tag=tag, floor=floor, contrast=left + "-" + right, metric=metric)
                    deltas = []
                    for (cycle,), trio in groups(run, "cycle").items():
                        by = {b["mode"]: b for b in trio}
                        d = by[left][metric] - by[right][metric]
                        deltas.append(d)
                        pairs.append(dict(**common, cycle=cycle, order="/".join(by), delta=d,
                                          drift=any(b["drift"] for b in trio)))
                    launches.append(dict(**common, median=median(deltas), low=min(deltas), high=max(deltas),
                                         leftSpread=spread[left], rightSpread=spread[right], observerBound=observer,
                                         drift=any(b["drift"] for b in run)))
        for (contrast, metric), subset in groups([r for r in launches if r["floor"] == floor], "contrast", "metric").items():
            values = [r["median"] for r in subset]
            lo, hi = min(r["low"] for r in subset), max(r["high"] for r in subset)
            by_mode = [[b[metric] for b in view if b["mode"] == mode] for mode in contrast.split("-")]
            spread = max(max(vals) - min(vals) for vals in by_mode)
            bound = max(spread, max(r["observerBound"] for r in subset))
            problems = []
            if len(subset) < 3:
                problems.append("replication")
            if any(r["drift"] for r in subset):
                problems.append("sentinel")
            if lo <= 0 <= hi:
                problems.append("sign")
            if min(abs(lo), abs(hi)) <= bound:
                problems.append("spread")
            verdicts.append(dict(floor=floor, contrast=contrast, metric=metric, launches=len(values),
                                 median=median(values), low=min(values), high=max(values), cycleLow=lo, cycleHigh=hi,
                                 sameModeSpread=spread, bound=bound, verdict="inconclusive" if problems else "consistent direction",
                                 flags=",".join(problems)))
    return pairs, launches, verdicts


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
            reference = identity
        require(identity == reference, "incompatible scene, engine, host, settings or build")
        shots = {}
        if diagnostic:
            shots = proof(path, events, rows, identity)
            raw.extend(dict(tag=path.name, **r) for r in rows)
        else:
            samples, table = timing(path.name, events, rows, identity)
            raw.extend(samples)
            blocks.extend(table)
        audit_rows.append(dict(path=str(path), process=process, events=event_hash, install=identity["install"],
                               locks=events["reference-lock"], checks=events["stacked-check"], shots=shots))
    out.mkdir(parents=True, exist_ok=False)
    (out / "audit.json").write_text(json.dumps(audit_rows, indent=2) + "\n")
    write(out / ("proof.csv" if diagnostic else "raw.csv"), raw)
    if not diagnostic:
        pairs, launches, verdicts = compare(blocks)
        for key, data in (("blocks", blocks), ("cycles", pairs), ("launches", launches), ("summary", verdicts)):
            write(out / (key + ".csv"), data)
        for v in verdicts:
            print(f"+{v['floor']} {v['contrast']} {v['metric']} {v['median']:.4f} ms  {v['verdict']} {v['flags']}")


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

# SkipTech autonomous work replays

Use the real MigCorp – SkipTech Workshop item 3626074566 (`migcorp.skiptech`) with the candidate AASB 1.7 build and Harmony. Use a disposable standalone game environment with the RimWorld Test Framework host lease. The fixture comes from `WorkshopParity.cs` and the job cases come from `SkipTechJobs.cs`.

Use a RimWorld Test Framework config for the chosen 1.7 game build with `fixtureMode` set to `scenario`. Select Harmony, AASB and SkipTech in `mods` and point `extensionReferences` to the selected 1.7 Harmony DLL. Use this fixture contract.

```json
{
  "id": "aasb-workshop-parity",
  "version": "1",
  "intent": "Two connected levels with room for power and pollution controls",
  "horizonTicks": 4000,
  "capabilities": ["generated-map", "environment", "save-reload"],
  "interventions": ["manual-two-band-layout", "controlled-floor-and-roof", "storyteller-disabled", "fixed-weather-temperature", "ambient-wildlife-disabled"],
  "invariants": {"bands": 2, "width": 128}
}
```

From the repo root, compose one trusted adapter on Scratch for the framework's single-source build interface. The commands assume `config` and `adapter` are absolute paths outside the repo.

```sh
{ printf 'using System.Reflection;\n'; cat Tests/WorkshopParity.cs; sed '/^using /d' Tests/SkipTechJobs.cs; } > "$adapter"
rwtf --config "$config" build --version 1.7 --adapter "$adapter"
for lane in haul rescue mixed-mining; do
  rwtf --config "$config" run --version 1.7 --case "aasb.skiptech-$lane" \
    --seed 43210 --ticks 1 --timeout 130 --tag "skiptech-$lane"
done
```

The framework's bounded exercise advances ordinary game ticks. Each case generates a colonist eligible for the relevant work type and releases them after warmup. The adapter supplies the work target and controls door power and access. The vanilla work giver must start the expected job and the worker must complete the task. Door notifications count actual landings. Each case checks that the walker cannot reach the room without skipdoors, that power changes the live answer and that a pawn whose allowed area excludes the doors gets no remote job.

| Case | Required outcome |
| --- | --- |
| `aasb.skiptech-haul` | Haul all 17 steel from a sealed room on the other floor to a stockpile. Destroy the exit during the initial cold charge and observe no stale landing. Replace the door and complete both legs. |
| `aasb.skiptech-rescue` | Find an eligible bed from the isolated patient's room and carry the patient to it through the same-floor pair. |
| `aasb.skiptech-mixed-mining` | Discover and mine vanilla designated ore in a sealed upstairs room after using the stairs and then a same-floor skip. |

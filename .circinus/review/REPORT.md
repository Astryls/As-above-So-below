# Roslyn review of As above, So below II (Source/, 166 files, 69,267 lines)

Date: build tree as of card #1065. Nothing under Source/ was changed by this review.

## Method

Four automated passes, each run against the real tree (not the schematic), then every
flagged site read by hand.

1. Compiler: `csc /warn:9999`, all CS diagnostics enabled.
2. .NET analyzers (SDK 10.0.300 bundled Microsoft.CodeAnalysis.NetAnalyzers) at `AnalysisLevel=latest-all`.
3. Code-style analyzers (`EnforceCodeStyleInBuild`) restricted to correctness rules:
   IDE0051/0052 unused or write-only private members, IDE0059 dead assignments,
   IDE0060 unused parameters, IDE0064 readonly-struct mutation, IDE0044, IDE0100, IDE0110.
4. Custom semantic pass (`harmonycheck/`, built on the SDK's own Microsoft.CodeAnalysis.dll,
   `MetadataImportOptions.All` so private members resolve):
   - every `[HarmonyPatch]` class and method: target resolution exactly as Harmony does it
     (declared members only, overload choice by argument types, MethodType getter/setter/ctor),
     then each patch parameter checked against the target: `__instance` type, `__result`
     type (exact for ref/out), `___field` existence and type, positional `__N`, named
     parameters by exact name and type, return type per patch kind, pass-through postfix shape;
   - the class-level attribute HarmonyBoot requires; void prefix writing `__result`;
     `__state` read with no writer;
   - every reflection-by-string lookup (`AccessTools.Field/Method/Property*/FieldRefAccess/
     StaticFieldRefAccess/Constructor/Inner/TypeByName`, `typeof(T).Get*`) with a compile-time
     type (or a variable assigned once from `TypeByName("literal")`) verified against the
     referenced assemblies, including 26 foreign mod DLLs (`extra-dlls.txt`);
   - `sig` mode: declared signatures with parameter names for the 60 foreign targets the
     patches name parameters against (`sig-queries*.txt`, `sig-results.txt`).
   Sanity: a scratch copy with a misspelled field, a misspelled method and a renamed Harmony
   parameter produced exactly those three ERRORs.

## Results

| Pass | Diagnostics | Would break a feature |
|---|---|---|
| 1 compiler | 0 | 0 |
| 2 analyzers | 1296 (413 CA1031, 250 CA1707, 173 CA1305, 150 CA2211, 142 CA1051, rest design/perf) | 0 |
| 3 code-style | 331 (300 IDE0051, of which all but 6 are Harmony/DebugAction reflection entry points) | 0 |
| 4 Harmony + reflection | 232 patch classes, 286 patch methods, 23 manual `Patch()` calls; 209 targets resolved statically, 96 runtime targets verified by shipped-DLL signature; 343 reflection lookups | 0 |

verify_patches (the app's index) agrees: 201 resolved, 97 runtime, 1 "no such member"
(`Map.get_Center`, see below), 12 manual lookups for mods not installed here.

## Findings worth acting on (none breaks a feature)

1. `Source/V2/ABStructureFit.cs:112` `[HarmonyPatch(typeof(Map), "get_Center")]`. Reflection
   finds accessor methods by name, so this binds at runtime (confirmed run #108), but the
   app's verify_patches cannot resolve it, which is why every run_test_cycle needs
   `force: true` and the launch guard is muted for the whole mod. Writing it as
   `[HarmonyPatch(typeof(Map), nameof(Map.Center), MethodType.Getter)]` is behaviour-identical
   and un-mutes the guard. One line; not applied, awaiting the operator's word.
2. Dead code (harmless):
   - `ABBandEnv.BasementTempOffset` (const, unused since the lapse-rate rewrite).
   - `ABSkyBandGen.KindOutside` (const, unused).
   - `ABCombatRelay.lastCaster` written at :173, never read.
   - `ABBandedGeneration.CarveInner(.., rocks, noises)`: both parameters superseded by the
     per-band `ABBandRocks.ForBand` (§99.A); the outer `MakeNoises` call at :676 is wasted work
     at generation time only.
   - `ABMapSizeLimit.cs:641,645` last `rowY` assignments unread (the Below row is the column's last).
   - Unused helper parameters: `SectionLayer_ABBelowV2.IsPrintAnchor(.., air, ..)`,
     `ABWormholePather.LandingCell(pawn, ..)`, `ImmersiveOpeningCompat.BuildTour(map, ..)`.
3. Analyzer false positives, recorded so nobody re-derives them:
   - CA2000 on `ABBandLocal.Wrap(...)` and the `Perlin` constructions: LibNoise `ModuleBase`
     is nominally IDisposable; these are stored on the worker for the map's lifetime, not scopes.
   - CA1508 `d == null` in `MapPreviewCompat.TryRegisterSizeTransform`: `Delegate.CreateDelegate(.., throwOnBindFailure:false)` does return null; the analyzer is wrong.
   - CA1508 `map != null` in `V2CombatReport`: redundant inner test, harmless.
   - CA1810 static ctors (`CelestialLightingCompat`, `ABGameHooks`, `ABForeignPipeLayerHide`): none touches a DefOf; lazy binding on first use is intended.
   - CA1310/CA1308 string culture rules: ASCII type-name prefixes only.
   - IDE0060 `map` on `Patch_GL_ABLandformTransplantElevation.Postfix` and `P` on
     `Patch_DubsPipes_ABRiserLink.Postfix`: Harmony binds by name; both names verified
     against the shipped GL 1.7.13.1 and Dubs assemblies.

## Foreign targets verified by shipped-DLL signature (parameter names match)

CE `TryFindCEShootLineFromTo(root, targ, out resultingLine, out targetPos)` (4-arg overload picked
by count), `Building_TurretGunCE.OrderAttack(targ)`, `JobDriver_Hunt.GetOptimalHuntRange(hunter, victim)`;
Dubs `RebuildPipeGrid(int P)` x3, `MainTabWindow_MiniMap.Minimap(inRect)`, `UpdateMapTex(map, forced)`;
Eccentric `InitConduit(conduit)`, `DeregisterConduit(conduit, mass)`;
GL `GeneratePostElevationFertility(map)`, `GeneratePostTerrain(map)`, `SetRoofsFromLandform(map)`,
`Landform.Prepare(tileInfo, mapSize, seed)`, `ApplyBuffered<T>(IntVec3 mapSize, ..)`,
`GetOrBuildUnroofedCacheForMap(map)`, `PostProcessBiomeGrid(map)`, `BiomeGrid.map` (inherited, `___map` walks bases);
MapPreview `DetermineMapSize(world, tile, mapParent)`, `MapPosFromScreenPos(mapRect, screenPos)`,
`UpdateElementSize(elementsPerRow)`, `TexCoords` getter, `OnWorldTileSelected`;
Progress Renderer `Rendering` setter, `DoManualRendering(forceRenderFullMap)`;
VGE `FindSpawnCell(map, targetTile, startTile, targetCell)`, `FindEdgeCell(map, worldTarget)`, `TickInterval(delta)`;
PipeSystem `NeighbourThingsCardinal(thing)`; KCSG `AddFirstPoint(rect, topLeft)`;
Perspective Shift `HandleDropOrInteract(cell, ..)`; SimpleFX `ProcessSplashes(map)`, `ColdGlow(c, temperature, map)`;
Sun and Moon Beams `CreateSingleBeam(position, map, ..)`, `SetMap(map)`, `SunLightManager : MapComponent`;
Cloud Sky Overlay `DrawNow(map)`; VLE `GetNoiseValue(cell)`, `Crater.Init(map)`, `CenterOffsetRange` getters, `outerRim/opening/innerAsh` fields;
Smarter Construction (positional `__0/__1/__4` verified against declared order), Smart Deconstruct
`CheckForRoofsBeforeJob(toils, __instance)` (`__1` is their parameter), Common Sense `Hauling_Opportunity(billJob, pawn)`,
Giddy-Up `TryAutoMount(pawn, ..)`, Toggleable Overlays `WriteSettings()`, Immersive Opening x3, RimIOT `RebuildAllNetworks()`.
Vanilla manual patches: `Graphics.Internal_DrawMesh(.., Matrix4x4 matrix, ..)`, `GenDraw.DrawLineBetween(Vector3 A, Vector3 B, ..)`,
`SteadyEnvironmentEffects.DoCellSteadyEffects(IntVec3 c)`, `GenTemperature.TryGetTemperatureForCell(c, map, out tempResult)`,
`TileMutatorWorker_River.GenerateRiverGraph(Map map)`, `FleckSystem/FleckManager.CreateFleck(fleckData)`.

Not verifiable on this machine: Celestial Lighting (`CelestialLighting.CellResolver`, `OverlayPasses`,
`Patch_VectorLightFill`); the mod is not installed here. The bridge stands down cleanly when absent.

## Re-running

    cd .circinus/review/harmonycheck
    dotnet build -c Release
    dotnet bin/Release/net10.0/HarmonyCheck.dll <Source dir> ../refs-all.txt ../pass4-harmony-all.txt
    dotnet bin/Release/net10.0/HarmonyCheck.dll sig ../refs-all.txt ../sig-queries.txt

`refs.txt` is the exact csc reference list of the mod build; `refs-all.txt` adds the foreign DLLs.
Regenerate `refs.txt` from a `-v:d` build when the csproj's references change.

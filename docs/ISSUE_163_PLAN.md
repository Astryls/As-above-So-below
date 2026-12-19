# Issue 163 · Sky arrivals and elevation

Final delivery plan · 18 December 2026 · [Issue #163](https://github.com/ZadesSC/As-above-So-below/issues/163)

## Governing directive

**Make vanilla understand elevation with the smallest maintainable intervention.** AASB supplies the missing physical dimension. Vanilla and other mods retain their gameplay decisions and consequences. When an outcome looks undesirable, establish who caused it before changing anything.

Read this directive before each change, after a context reset and at each review. If a proposed fix requires a second implementation of a vanilla system, stop and revisit the earliest point where AASB changed the inputs. Prefer deleting an unnecessary intervention over adding a compensating patch.

| AASB owns | Vanilla and the calling mod own |
| --- | --- |
| Horizontal coordinates, floor bounds and separators | Search strategy, candidate order, budgets and failure results |
| Physical surfaces, obstructions and coherent rotated footprints | Terrain affordances, standability, water, fog, safety, rooms and reachability |
| Vertical traversal, roof crossings and rendering across floors | Impact, final roof effects, damage, explosions and destruction |
| Translating physical targets and protecting floor boundaries | Cargo release, placement, stacking, pawn generation, spawning and AI |

A valid landing can be inaccessible or fail to unload. Neither outcome alone establishes a defect in elevation handling.

## Starting point and ownership

- Preserve the validated work in #213–219. Start from `integration/issue-163` at `b23e3e6` and base subsequent branches on the latest reviewed integration tip. Main was `a17bf4e` at the checkpoint.
- Keep [#220](https://github.com/ZadesSC/As-above-So-below/pull/220) at `61a3c1f` unmerged as evidence. Supersede it with a small placement correction. Do not import its commits wholesale. Preserve #212, its branch and all prior evidence.
- Astra in the primary thread owns the design, source, committed tests, builds, corrections and integration decisions. No implementation delegation. Sol independently verifies gameplay. Fresh Astra and Fable reviewers independently assess each PR, including whether each intervention is justified. No nested delegation.
- Use the PM and RimWorld testing workflows with the owner's risk-based testing rules. Reviewer suggestions are evidence to assess. Only the owner can expand gameplay scope or authorize a new policy.

## The arrival contract

1. Give sky searches a horizontal domain one floor wide and one floor high. Convert physical coordinates to local coordinates only for horizontal sampling, distances and bounds. Keep actual map coordinates for world state, rooms, reach and placement. Never resize the real map or enable a shared sky-search mode.
2. Preserve the caller's logical origin, radius, selection rules and explicit target. A colonist in a basement may anchor a raid horizontally. Ordinary sky arrivals cannot target the basement or a separator.
3. Resolve each candidate from the highest represented floor down to ground using the shared trace. Open air passes. An exposed wall top blocks and supplies no landing. Distinguish a real roof over a wall from an exposed wall. Respect actual roof thickness, permitted penetration, live floors and supports. A blocked trace is not a destination.
4. Supply the physical endpoint to the original validator before acceptance. Return the same cell on success. Preserve original vetoes, failure values, retries and intentional relaxations. Do not validate the ground and then move an accepted result to a different unvalidated floor.
5. Let vanilla check ordinary footprint suitability. Add only missing vertical and boundary checks, including a higher surface over part of a lower footprint. Use the actual rotation when known and the caller's declared footprint during selection.
6. Once committed, follow the physical trajectory. Re-evaluate remaining layers if geometry changes. Prefer a valid new surface in the same column. Do not search for a better site because unloading might fail. Preserve vanilla impact and release.
7. In Ground Floor Only, use ground dimensions, terrain and actual ground roofs. Ignore every other floor, including plateaus. Preserve vanilla ground roof punching and consequences. Ordinary unbanded maps and unrelated generation remain vanilla.

A disconnected plateau can receive enemies, aid or purchases where vanilla permits it. Keep a worker's own reach requirement, including a real beacon or room origin. Add no general colony accessibility preference. Future climbing and digging are separate work. A deliberately forced invalid spawn may take vanilla consequences. Distinguish that bypass from an ordinary arrival already carrying world pawns.

## Harmony strategy

Use plain C# for geometry and coordinate translation. Keep the existing trace. Introduce a separate coordinate helper only where it removes duplication. Prefer an existing vanilla call, then a wrapped validator or additional physical veto, then a narrow call-site swap only when necessary. Minimize the combined scope, fragility and count of patches. A global interception is not a shortcut.

| Path | Intended treatment |
| --- | --- |
| Random drops, quest rewards and quest nodes | Share a uniform column adapter where general floor sampling redraws open air. Keep vanilla predicates, separate fallback policies and safe-search attempts. |
| Near drops, raids and skyfallers | Replace the two duplicate `LandedNear` implementations. Use vanilla directly where bounds are equivalent. Use one small local bounds adapter where they differ. The raid square call with a null predicate needs one draw. Skyfaller searches can require exhaustive completion. Preserve both contracts. |
| Trade, distant raids and direct callers | Audit searches that bypass shared finders, including raw map enumeration and last-resort random draws. Change only demonstrated elevation errors. Correct reach origins before retiring compensating trade searches. |
| Physical and player targeting checks | Preserve vanilla rejection. Retain only necessary vertical vetoes. Test whether the common gate already covers each footprint before keeping another hook. |
| Spawn and flight | Prefer caller-specific correction before transfer. Narrow generic skyfaller interception to proven paths. Preserve unrelated air, separator, generation, load, reversed flight and gravship protections. |

For every retained or proposed hook record its caller, the defect without it, why a simpler integration fails, affected mod hooks and behavior on signature mismatch. Verify expected call counts on the supported build. Never silently turn another mod's rejection or exception into an unvalidated success. No blanket patches to map dimensions, generic cell selection or GenPlace. Flag unrelated suspect legacy code for owner disposition.

## Delivery sequence

Each row is a reviewable unit. Combine related changes where that improves clarity. Split only when a distinct mechanism or risk warrants it.

| Phase | Deliverable | Acceptance evidence |
| --- | --- | --- |
| 2 · Consolidate selection | Share horizontal candidate translation, eliminate duplicated nearby search logic, preserve original reach and room anchors, and remove the extra colony-wide delivery preference. | Normal and cliff-edge beacons, both seam ends, connected and disconnected terrain, nested validator veto, wide and radius-five searches, real refusal and raid fallback. |
| 2 · Simplify placement | Replace #220. Keep legal shallow-water and sandbag choices. Separate geometric validity from alternative-site preferences. Narrow generic redirects and validate direct shuttle footprints before commitment where possible. | Vanilla relaxed fallback, legal ordinary arrival, forced bypass, rotated cliff footprint, passenger identity at transfer, a supported late surface and ground-only control. Complete the phase 2 regression matrix. |
| 3 · Flight and rendering | Align live roof crossings and relay timing. Reassess permission carriers and the final roof guard against the committed endpoint and vanilla definition. Retain only necessary durable crossing state and preserve old saves. | Multiple thin roofs, thick and occupied obstructions, no-punch and retry, nested arrivals, live changes, overlapping pods, reload, mode change, one body and shadow, vanilla ground impact. |
| 4 · Groups and formations | Scatter independent members horizontally before resolving each elevation. Keep each object coherent. Leave formation placement and member fallbacks to vanilla. | Accessible cliff split and disconnected control, ship chunks within the caller radius, unsplit meteorite carrier, Royalty clusters and no-fit with no unintended side effects. |
| 5 · Original issue and combined delivery | Diagnose remaining incident and construction failures, then verify the combined branch against current main. | Trigger results and named pawns, closed observation windows, live geometry, early route and lord checks, separate later AI observations, ladder job and reservation evidence, Core, Royalty, legacy and compatibility coverage. |

### Explicit limits on placement work

The matched single-layer diagnostic on RimWorld 1.7.5028 reproduced all five tested loss cases with AASB absent. The ordinary finder independently selected the same centre for the two single-slot cases and the competing-steel case. Dense and mixed wood-first deliveries used controlled coordinates. These results establish vanilla release limitations. They do not establish correct AASB routing.

- Exclude `CargoFits`, placement replay, stack prediction, reservations, cargo-driven map searches, inventory holds and the proposed `abCallerCell` and `abPickedLanding` save fields.
- Once committed, a pod keeps its horizontal aim and its original countdown. Stop at a new physical surface in that column. If a bare wall blocks it, impact on the wall’s own floor and let vanilla place the receiver nearby. No search across floors, suspension, retry or special cargo policy. Vanilla can lose the contents if even the receiver cannot be placed.
- Retain #219's proven nested-permission fix until a simpler endpoint rule is shown to preserve the relevant crossings. A search preference alone does not prove a permanent prohibition on vanilla roof impact.
- Treat seam spills or failures caused by AASB moving an already valid target as elevation defects. Correct the first wrong coordinate or boundary decision. Do not guarantee cargo survival, reposition for accessibility or change vanilla AI.

## Acceptance and release gates

Before escalating a finding, record the ordinary or supported entry path, equivalent vanilla behavior, first material AASB difference, scope and comparative risk of fixing it. Where vanilla has no vertical counterpart, state the exact physical invariant. Synthetic probes can establish mechanisms without establishing a product requirement.

- Reuse trustworthy evidence for unchanged code and conditions. Run only necessary baseline comparisons. Normally use 3–6 focused development scenarios, including negative controls and directly affected smoke tests. Expand for concrete risk. Revise and rerun affected paths only.
- Keep meaningful assertions on outcomes, identities, failure and ownership. Diagnose flakes before retrying. Preserve failed runs. Do not widen timeouts without cause or require exact RNG sequences or private implementation details as gameplay behavior.
- Use isolated standalone runs, the host lease, Steam-disabled verification and external Scratch for bulky artifacts. Prefer completion notifications or blocking execution. Record time, runs, reused evidence and limitations.
- At each major phase boundary cover the full relevant matrix, crediting equivalent validated runs. At final integration run comprehensive regression and compatibility verification. Never infer combined-build success from separate PR results.
- For each PR verify the built DLL, pinned assembly fingerprints, exact pushed commit and manual `dev-build.yml` CI on the feature head. Sol verifies that build independently in game, emphasizing complementary outcomes. Publish and verify relevant screenshots or video before fresh Astra and Fable reviews. Reassess the whole affected mechanism after corrections.
- Merge into `integration/issue-163` only after gameplay, CI and both independent approvals. The final combined PR into `main` requires independent checks, both reviews and explicit owner approval. Never use the `dev` branch, change the version or release under this plan.

## Selection hook record for RimWorld 1.7.5028

The following decisions apply to the first selection correction after #219. Vanilla keeps the outer finders and their validators. The adapters carry no shared search state. No generic cell finder or map dimension is patched.

| Caller | Why this interception exists | Compatibility and failure |
| --- | --- | --- |
| `TryFindDropSpotNear` | Replacing the centre changed the room, reach origin and failure output. Swap the single near call in its local search function so all three validators receive physical cells. | Depend on the generated function and its captured permission field. Preserve vanilla radius growth and patches on the inner finder. |
| `TryFindSkyfallerCell` | A raw near square can cross a separator, and a valid ground centre can have a partly covered footprint. Share the near adapter and retain the separate edge-margin draw. | Native near search and its patches run. The banded not-edge draw bypasses the generic not-edge finder. The swap requires one call of each kind. |
| `TradeDropSpot` | The open beacon already uses the near finder. Powered buildings have a separate square search. Three random branches can otherwise sample inaccessible physical layers or overweight exposed columns. | Project the one building search and three random draws. No colony-wide retry. Generic random finder patches remain active outside all-floor projection. |
| `RandomDropSpot` and two quest searches | General random floor sampling redraws open air. Use uniform columns with the original predicates and limits. | Require two random calls for random drops and one per quest method. Validator exceptions propagate without a second unprojected search. |
| Close raid and specific raid | A null-predicate square needs one floor-local draw. A specific raid's aim is a column, so start its own group search at the physical endpoint. | Keep the close-walk call. The null-predicate draw bypasses the inner near finder. Reuse the group permission hook for the specific worker and leave incident parameters intact. |
| Distant raid | Vanilla measures distance in stacked rows. Its last random draw bypasses the gate and produced 21 invalid results in 32 full-fog draws on integration. | Translate only the distance operands and restrict only the final enumeration to landings. Require two enumerations and one subtraction in order. An empty physical domain returns Invalid. |
| Physical gates | The shared drop gate excludes covered cells. The player targeter knows the shuttle rotation. Removing the separate skyfaller check admitted four additional rooftop centres in an integration sweep, so keep it pending the shuttle audit. | Postfixes can veto success and preserve existing refusals. They do not choose alternate sites. |

An unexpected instruction shape leaves the original method in place. The existing random, quest, skyfaller and close-raid swaps log a mismatch. The local-function, trade, distant and group swaps reject unsupported shapes through the per-class Harmony startup handler. Check startup logs and verify the patched paths after game updates. An inner near-search patch can see a translated sampling origin where a square would cross a seam. The caller's physical path origin remains unchanged.

## Placement hook record for RimWorld 1.7.5028

- The pod spawn hook handles explicit destinations and initializes the existing flight cursor and permission. The tick hook rechecks the remaining layers and never suppresses vanilla ticking. A blocked column is still refused by ordinary selection. For a committed arrival the obstruction itself determines the impact floor. No new flight state.
- Ground Floor Only projects forced arrivals into the same ground column, even over rock. A separator aim clamps to the last row of the floor. A committed shuttle projected from another floor in Ground Floor Only retains the existing standable-site fallback before passengers leave the world. Raw spawns do not search for neighbours.
- The existing `ShipJob_Arrive.TryStart` hook checks the incoming and landed footprints before passenger transfer. If either footprint extends over a non-landing cell or the initial north-facing spawn would leave the map, it asks vanilla's private `GenPlace.TryFindPlaceSpotNear` for a same-floor alternative. A missing signature, exception or failed search leaves the column endpoint for vanilla. This does not patch placement. The original job hook still depends on the cell-selection call and the per-class patch failure handler.
- `DropTravellingDropPods` receives a sky aim. Using the hidden ground as the reach origin made a plateau arrival scatter onto the ground beyond the cliff. A prefix translates that argument before vanilla scatters. Other patches on this worker can see the translated aim. A signature mismatch skips the class at startup. The shared near finder still preserves physical origins such as beacons.

## Flight hook record for RimWorld 1.7.5028

- Vanilla checks the landing roof 15 ticks before impact. The existing pod tick hook handles only the additional layers and physical obstructions. A pod crossing the floor above that roof leaves the view on the same tick. Each further storey adds 18 ticks. Departures, other skyfallers and ground-only rendering keep their existing timing.
- The trade and group call sites still distinguish the successful no-punch search from vanilla's relaxed retry. The saved permission and next upper roof remain necessary to continue that route through reload. No additional save data or timer is introduced.
- Keep vanilla Skyfaller.HitRoof running. The collapse filter protects supported surfaces and separators. A no-punch route stops on an available rooftop. If a late thin roof has no surface above it, leave the impact to vanilla. Ground Floor Only leaves the roof to vanilla. If the collapse call changes, the per-class patch handler reports the mismatch and vanilla retains its own roof effects.
- If the original surface disappears or becomes a punchable roof, re-evaluate the remaining column before crossing roofs. A lower endpoint after the original roof check gives vanilla a new final roof to check on its own tick. The existing cursor handles intervening storeys. No additional tick, patch or save field is needed.

## Groups and formations on RimWorld 1.7.5028

- `DropPodUtility.DropThingGroupsNear` and the specific-location worker already scatter each member with the projected near finder. The caller's reach rule can keep a disconnected cliff on one side. With a ladder, each valid draw can land on either floor. The only missed branch was the last random fallback. Reuse the existing group transpiler and column adapter so vanilla checks walkability and thick roofs on the actual endpoint. This fallback still allows shallow water, walkable obstacles and fog.
- The group swap expects one random call, two near searches, one pod creation and the original permission and instant-drop arguments. A mismatch goes through the per-class startup handler. The original random finder remains in use during direct placement, generation, ground-only mode and on ordinary maps. Patches on the generic random finder do not see the projected fallback in all-floor mode. Vanilla still owns exhaustion of its draw budget and the consequences of an invalid result.
- Ship chunks already have separate near draws and one meteorite has a single incoming carrier. No new incident patch.
- Royalty mech clusters have no preferred floor arrangement. Keep the original sketch and let vanilla move individual members. A cliff may divide a cluster or leave all its members together. The anchor may lie in an empty part of the sketch. Only actual member footprints need a landing, and the horizontal bounds cannot wrap across a separator.
- In `FindClusterPosition`, pass both candidate scores through the physical check before vanilla ranks them. Checking only the final answer refused 121 of 200 draws in a controlled run, including a real ground-only incident. The two-call guard reports a mismatch through the patch loader. The adapter calls the original scoring method with the unchanged sketch, so patches on that method still run. Unbanded maps and generation use the original score directly.
- Vanilla can return an unscored cell on failure. Recheck the returned anchor and explicit targets before vanilla clears blueprints or creates a lord. Refuse a physically invalid aim without searching for a substitute. Keep the raid, quest and verb failure guards on banded maps. On ordinary maps and during generation, the quest and verb ignore an empty spawn list as vanilla does. Remove the secondary near, random and exhaustive cluster searches and their unused reach preference. On a physical surface, let vanilla score ordinary obstructions such as sandbags and retry the individual building or pawn nearby. A blocked member position alone does not veto the whole sketch. No global sketch or placement hook.
- When a mech starts over open air, vanilla retries within 12 cells of its sketch position. The raw square can include the opposite edge of the adjacent floor. In `SpawnCluster`, wrap the one pawn retry predicate with a floor bounds check. This keeps valid cliff aims eligible and lets the original finder and its patches choose a nearby standable cell. A call-count mismatch logs an error and retains the original search. Building retries also have radius 12. The standard 10-row construction exclusion plus two separator rows protects them. Mods that shrink the exclusion may expose the building case, which has no dedicated hook.

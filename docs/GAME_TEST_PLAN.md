# Game test: a whole small game made through Link

Decided 04.12.2026: Link grows from making one small game end to end with its agents. Every stage of game making
(models two ways, textures, lighting, UI, the game itself) runs as Link tasks, and each run leaves a record. Link's
next changes come from those records, not from guesses. The art tooling (shots, sheets, generators, palette, the
`art-critic` role) is in [ART_PLAN.md](ART_PLAN.md); this plan uses it and does not repeat it.

## Baseline (04.12)

`C:\Users\user\Documents\DesertDrift` (work PC), Unity 6000.2.10f1, built-in render pipeline, old Input Manager, no
packages beyond the built-in modules, not a git repo. One Claude Code run (opus-5-5, medium) made a graybox in 515 s:
29 turns, 28 tools, 1 tool error, 1.53M tokens in (1.45M cached), 48.8k out, $1.88, 11 files.

- A raycast-suspension car that drifts, a follow camera, WASD + handbrake.
- 66 crates that burst into plank primitives, drift points with a multiplier, an IMGUI score HUD.
- `DesertDriftSceneBuilder` generates the scene, terrain and materials, so the scene is code.
- `DemoDriver` (autopilot) and `DemoCapture` play the game unattended and write screenshots.

## The game

A short, active incremental game: drive a run, smash crates, spend the coins on upgrades, then drive again. An idle
layer (the autopilot) joins later.

**Loop.** A run lasts 60 s at first, on a small desert arena. Crates give coins, and a drift combo multiplies them.
When the run ends, the results screen opens, then the garage with upgrades, then the next run. The early pace is about
one upgrade per run. The reviews of close games complain most about grind.

**Crates.** Tiers come in as upgrades unlock:

| Tier | Breaks when | Value |
|---|---|---|
| Wood | any hit | 1× |
| Reinforced | speed above a threshold | 3× |
| Metal | Ram level ≥ N | 10× |
| Explosive | any hit, breaks crates nearby | chain |
| Gold | rare, any hit | 50× |

Waves respawn crates to keep the arena full.

**Upgrades.** Cost = base × g^level, with g between 1.07 and 1.15 per upgrade. Effects grow linearly, with ×2 steps at
levels 10, 25 and 50.

| Upgrade | Effect |
|---|---|
| Engine | acceleration, top speed |
| Ram | mass; breaks higher tiers |
| Tyres | drift control, combo gain |
| Fuel | run time |
| Crate value | coins per crate |
| Magnet | pickup radius |
| Spawner | crate density, waves |
| Combo window | how long a drift chain holds |

**Automation.** The Autopilot upgrade reuses `DemoDriver`. It earns while the player is in the garage and offline,
with a cap. Target: first unlocked within about 3 minutes of play.

**Reveal.** The garage shows only the bought upgrades and the next two or three. New tiers and upgrades appear as the
player reaches them.

**Prestige (optional, only after the loop is fun).** A new location resets the coins. Its currency grows as a root of
lifetime earnings and gives permanent multipliers. Target: first prestige at 10 to 15 minutes. It should feel like
gaining power, not losing progress.

**Basics.**
- Number format K/M/B/T.
- Save to JSON in `persistentDataPath`; offline earnings on load.
- Results: coins, crates, best combo, time to the next upgrade.

**Balance is code.**
- One table holds base costs, growth and effects.
- An EditMode simulator plays the autopilot for N runs and prints:
  - time to each upgrade;
  - coins per minute;
  - when automation and prestige come.
- The targets above are its asserts.
- A balance change is a change to the table plus a green simulation.

## Stages

Each stage is one or more Link tasks. The user judges a stage's result on screenshots from the game camera. Agents
and roles below are the first try, and changing them is part of the test. Art stages need an agent that sees images.
In ART_PLAN, Link's own model (GLM) neither draws nor judges.

| # | Stage | How it is done well | Role, skills | Done when |
|---|---|---|---|---|
| 0 | Graybox | done 04.12 | — | drives, smashes, scores |
| 1 | Loop and economy | run timer, coins, garage, save; the table and the simulator above; HUD can stay IMGUI until stage 6 | gameplay-developer; unity-editor, unity-verify | the autopilot plays 10 runs, the simulator meets its targets |
| 2 | Models A: no sculpting | low-poly silhouette by bpy script; one-segment bevel on bevel-weighted edges plus weighted normals instead of baking ([polycount], [runevision], [80.lv]); the crate family as a generator with seeds (`gen.py`); the car by `vehicle.md` | 3d-artist + art-critic (another agent); blender-model, blender-procedural, blender-live | game-camera sheet accepted; FBX in Unity at scale 1 |
| 3 | Models B: sculpting | high-poly → retopology (QuadriFlow or by hand) → UV → bake normal and AO in Cycles, Selected to Active, with a cage or extrusion ([itch], [respawn], [meshy]). Three ways: (a) scripted brush strokes, (b) Multires with displacement and booleans, (c) the user sculpts, the agent retopologizes and bakes | same | the same assets (a hero crate, a rock) made in A and B side by side; the cost of each way is recorded |
| 3f | Fracture | Cell Fracture (a Blender extension) or a script bisect generator → pieces with centred origins → separate meshes; Unity swaps the intact prefab for the broken one on impact, pieces get Rigidbody and colliders, are pooled and despawn ([swap], [unity-fracture]) | 3d-artist, gameplay-developer | crates break into their own pieces, frame time stays flat with 60 crates |
| 4 | Textures | procedural materials → bake to images ([BlenderNation], [nodragem]). Base Map in sRGB; Metallic in R and Smoothness in A (smoothness = 1 − roughness), linear; Occlusion in its own map (G); normals in OpenGL +Y, so no flip in Unity. Built-in Standard and URP Lit read the same layout. An `AssetPostprocessor` sets the import settings, nobody by hand | 3d-artist; art-style | crate tiers and the car read at game distance; sand tiles without visible repeats |
| 5 | Lighting | URP (needs a yes, see the decisions below): low golden-hour sun with warm light and long shadows; Adaptive Probe Volumes for bounce from the sand ([Unity 6 GI], [APV]); Volume post-processing (tonemapping, colour grading, bloom, vignette); distance fog; tyre dust particles. The scene builder makes all of it, so a look is a code change | 3d-artist, gameplay-developer (the builder) | the same three camera shots before and after; two looks side by side, the user picks |
| 6 | UI | UI Toolkit: UXML and USS are text an agent edits and diffs. Runtime data binding for coins, timer and combo. The uGUI-versus-Toolkit trade-off is in [UI compare]. The `uielements` module is already in the project. Screens: HUD, garage (upgrade cards: cost, level, effect, locked or next), results | ui-ux-designer; unity-editor | screenshots at 16:9 and 21:9, numbers formatted, the garage usable by mouse |
| 7 | Feel and playtest | screen shake, hit stop, coins flying to the counter, sounds; the autopilot as a regression bot; the user plays | qa-playtest, gameplay-developer | the user's playtest notes are closed; first upgrade, automation and prestige times meet the targets |

Suggested order: 1 → 2 → 3f → 4 → 3 → 5 → 6 → 7. The user's order is art first (2–5), then UI, then the game; that is
the user's call.

The case for the loop first: the graybox already drives and smashes. A playable loop shows the scale, the camera and
which assets matter before the art budget goes into them. Sculpting (3) comes after textures, because it needs the bake
pipeline that stage 4 sets up.

## Data per run

One row per Link task in `docs/game-test/runs.md`, filled after each run. Most numbers come from the run's `[Agent]`
line in `link.log`. Where the tokens went comes from `agent-token-review`.

| Field | Source |
|---|---|
| date, stage, task in a few words | the card |
| agent, model, effort, access | the `[Agent]` line |
| role and skills Link picked; what was needed | the card, the Harness column; the user |
| wall time, turns, tools, tool errors, helpers, searches | the `[Agent]` line |
| tokens in, cached, out; cost | the `[Agent]` line |
| files changed, lines | git in DesertDrift, a commit per stage |
| verdict: accept, redo or drop; score 1–5 | the user, on screenshots |
| user corrections: how many, about what | the thread |
| manual steps by the user (clicks in Unity or Blender, installs) | the user |
| loops and stuck points (same error twice and more) | `agent-token-review` |
| what the agent saved (skill, rule, pack file); was it used later | `LinkPacks`, the next run |
| Link UX friction: missing views, wrong defaults, extra clicks | the user and the observer |

A repeat task per stage is the learning check, for example the second crate tier or the second UI screen. Fewer turns,
tokens and corrections on the repeat show that what Link kept helped.

Baseline row: 04.12, stage 0, "drift game in the desert", Claude Code opus-5-5 medium, 515 s, 29 turns, 28 tools,
1 error, 1.53M/1.45M/48.8k tokens, $1.88, 11 files; its screenshots show the game working, the user's verdict is pending.

## What Link may need: hypotheses to check against the data

- Look at a stage's result in Link: renders and game shots side by side, variant A against B (Works), without opening
  folders.
- A Unity editor bridge. DesertDrift checks run in batch mode with the editor closed, which blocks while the user has
  it open. Count how often this happens.
- An engine-aware role pick: the word «скриптом» alone picked Gameplay Developer. The Harness column should follow
  the open card.
- Learning from corrections: today Reflect only reads. The repeat tasks show whether that costs turns.
- The run row filled by Link itself from the `[Agent]` line, if filling it by hand becomes the chore.

## Open decisions for the user

1. Order: the loop first (suggested) or the art first.
2. `git init` in DesertDrift, a commit per stage. This gives diffs per stage and undo.
3. Switching to URP for stage 5 (a package install, the materials get converted; the builder changes with it), or
   staying on built-in.
4. Installing the Cell Fracture extension, or a fracture generator by script.
5. Agents: whether to run the same code stage on Claude Code and on Pi (GLM) to compare the cost. Each run spends
   limits.

## Risks

- Blender's view is not the game's view: shader, fog and post-processing differ. The final word is a shot from Unity.
- Images are expensive: a critic gets at most 6 shots as pictures; sheets go as single images.
- Agent sculpting has no published evaluation. Scripted brush strokes may fail; this is why (b) and (c) exist.
- Raw `bpy` breaks across Blender versions: pin the version in the project's notes.
- Physics debris can cost frames: pool the pieces and cap their count.

## Sources

- Sculpt, retopology, bake: [itch], [respawn], [meshy]
- Hard surface without baking: [polycount], [runevision], [80.lv]
- Agents in Blender: [planner-actor-critic] (a critic and a human's reflection improve the geometry), [blender-mcp]
  (viewport shots for self-checks)
- Fracture: [swap], [unity-fracture]
- Textures: [nodragem], [BlenderNation]
- Lighting: [Unity 6 GI], [APV]
- UI: [UI compare]
- Incremental design: [idle math I], [idle math III], [Kongregate], [idle principles], [7 idle games]
- Close games: [Car Demolition Clicker], [Smash Physics], [Crush It]

[itch]: https://synthnostate.itch.io/sanguinity-demo/devlog/543539/howto-sculpt-retopo-bake-pbr-textures-in-blender3
[respawn]: https://respawn.outlookindia.com/gaming/gaming-guides/how-to-build-a-zero-cost-game-art-workflow-with-blender-krita
[meshy]: https://www.meshy.ai/tutorials/3d-modeling-for-games
[polycount]: https://polycount.com/discussion/238054/weighted-normals-mid-poly-workflow-clarification
[runevision]: https://blog.runevision.com/2017/01/the-quest-for-automatic-smooth-edges.html
[80.lv]: https://80.lv/articles/hard-surface-modeling-tips-tricks-for-creating-a-vintage-quirky-looking-gun
[planner-actor-critic]: https://arxiv.org/html/2601.05016v1
[blender-mcp]: https://github.com/ahujasid/blender-mcp
[swap]: https://discussions.unity.com/t/swapping-out-an-object-on-collision/36436
[unity-fracture]: https://github.com/elasticsea/unity-fracture
[nodragem]: https://nodragem.github.io/Blog/post/gamedev/02_pbr_blender_to_unity
[BlenderNation]: https://www.blendernation.com/2021/03/08/baking-procedural-materials-to-textures-blender-and-unity/
[Unity 6 GI]: https://unity.com/blog/engine-platform/new-ways-of-applying-global-illumination-in-unity-6
[APV]: https://docs.unity3d.com/Manual/urp/probevolumes-concept.html
[UI compare]: https://docs.unity.com/en-us/engine/current/manual/uitoolkits/ui-system-compare
[idle math I]: https://gamedeveloper.com/design/the-math-of-idle-games-part-i
[idle math III]: https://gamedeveloper.com/design/the-math-of-idle-games-part-iii
[Kongregate]: https://blog.kongregate.com/quest-for-progress-the-math-of-idle-games
[idle principles]: https://ericguan.substack.com/p/idle-game-design-principles
[7 idle games]: https://dev.to/aguier/i-built-7-idle-games-in-30-days-what-i-learned-about-incremental-design-5d3f
[Car Demolition Clicker]: https://store.steampowered.com/app/705740
[Smash Physics]: https://apps.apple.com/cg/app/smash-physics/id1583273902
[Crush It]: https://browsergamers.gg/game/crush-it

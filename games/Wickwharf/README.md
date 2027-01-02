# Wickwharf

Keep the ferry running in a 110-second shift on a windswept pier. Carry four lanterns to the turquoise landing before the fog closes in. The red wind-up crab costs six seconds per hit. Wait for it to cross the landing before turning in from the end of a fence.

![Pip carrying the first lantern past the red warehouse](reference.png)

## Run from a clean checkout

Use .NET 10 and an x64 desktop with SDL graphics support. See [graphics setup](../../docs/offscreen-gpu.md) for drivers and fonts. The following commands use Bash, including Git Bash on Windows. Start at the repository root. Use an empty destination for each build.

```sh
out="$(mktemp -d)"
dotnet publish src/Engine.Tool -c Release -o "$out/sdk"
dotnet "$out/sdk/engine.dll" new --template skyway --name Wickwharf --out "$out/Wickwharf"
cp -R games/Wickwharf/. "$out/Wickwharf/"
cd "$out/Wickwharf"
dotnet build -c Release -p:EngineHeadless=true
game() { dotnet bin/Release/net10.0/Wickwharf.dll "$@"; }
game play
```

The generated project supplies the libraries, native SDL host, licenses and build properties. The files here replace the example flight game. The portable target supports the SDL window on both desktops. Keep the generated project together when moving it.

| Action | Keyboard | Gamepad |
|---|---|---|
| Walk | Arrow keys or WASD | D-pad or left stick |
| Begin, lift, lower, try again | Space | A |
| Reset to title | R | Y |
| Close the host | Escape | Back |

Tap the action button near a lantern on a gold stand. Carry it over the turquoise circle and tap again. The wings fold down while the lantern arcs to its slot. The crab briefly stuns Pip, who keeps the lantern and gets a short grace period. Light all four slots or let the clock expire to see the two endings. Either ending lets you play again.

## Change the pier

Edit `data/level.json` in the assembled project, rebuild with the same command and run `game validate`. The build copies data next to the DLL. Restart the process after editing a model.

- Each `quay.place` selects a model in `data/models.json` and a role. X and Z use integer centimetres from the landing in the stock scene. Positive X goes right and positive Z goes toward the camera. Set `w` and `d` to change a wall's full collision width and depth. Pip has a 41 cm square half-extent, which also covers a carried lantern. Height scales the model vertically and Y offsets it in metres. Set `mirror` to flip an instance on X. The beacon uses `footprint` to convert its 0.61 m mesh width to a 1 m base.
- Keep four lamp entities and one each of the start, pad, crab, boards and bases. Leave space for the four lights at X ±164 cm and Z ±46 cm relative to the pad. The route bot expects the middle lane to reach both ends past the short fences. The role-specific arrays in `SkyScene.cs` repeat boards, posts and foam. Move the crab lane with its Z coordinate.
- `quay.tide` sets the duration, pace in cm per tick, hit cost in seconds, crab pace and patrol half-length in cm, and shadow range in metres. The simulation runs at 20 Hz. Only the world controls the outcome. The renderer computes swing, bob and claw motion from the tick. With this fixed camera the far pier corners are within 28 m. A 35 m shadow range keeps the playable deck inside the full-strength first 31.5 m. Watch the offset shadow on the boards under the lifted lamp.
- Run `python3 make_art.py` to regenerate the original GLBs, PNG material maps embedded in each GLB, model catalog, WAV effects and sound catalog. This overwrites the generated art in that copy. Edit the mesh and material functions before regeneration. The two glass materials use all five maps. The fern cuts holes in its leaves with `MASK`. Each model reference is checked by the asset registry.

## Inspect and verify

Run these commands in the assembled project with the `game` function above.

```sh
game validate
game models
game models --name lantern
game frame3d --entity westHouse --detail true
game frame3d --replay data/win.json --ticks 225 --limit 500
game verify --cases data/cases.json
game render --replay data/win.json --ticks 225 --out carrying.png
game render --replay data/fall.json --ticks 2201 --out fog.png
game perf --replay data/win.json
game audit audit-results
```

Choose unused output paths. The state-driven bot starts, gets hit, brings four lights back and finishes at tick 1273. The idle route times out at tick 2201. The audit writes both tapes and one line of state hash per update in that order. It checks three save/restore forks through the end, tests reachability with 30 random seeds at 3,600 updates each and times the scene with and without shadows. GPU readback timings on software renderers are diagnostic only.

For the full check, run `python3 -B -X utf8 tests/check_wickwharf.py artifacts/wickwharf/ticks.txt` at the repository root with a desktop or Xvfb and a window manager. Use `python` on Windows. The check assembles a fresh game, tests invalid data, replays the entire win through `play --drive` twice and verifies the keyboard and gamepad recordings. CI compares all 3,474 hashes between operating systems.

The check samples `frame3d` at most 20 ticks apart, including every input segment end, hits and lowering midpoints. A fresh CLI process loads the models and computes CPU visibility each time. This bounds the cost of inspection while retaining turn and action boundaries. Occlusion between samples is possible. The query treats cutouts as solid. Inspect the render too.

The reference is a 1280 × 720 RGBA render of tick 225. Both desktops compare decoded pixels. The mean absolute channel error must be at most 1.5 out of 255 and at most 1.5% of pixels may differ by over 12 in any channel. Small lighting and sampling differences can move shadow and silhouette edges between Vulkan and D3D12. The mean also constrains changes across broad surfaces. A mismatched resolution or missing text fails the test.

Read the [brief](BRIEF.md) and [authoring log](FRICTION.md) for design and workflow notes.

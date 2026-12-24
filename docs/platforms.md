# Windows and Linux replay checks

## Select a build

Use the .NET 10 SDK. Each sample or generated game targets one framework per build. The default is `net10.0-windows` on Windows and `net10.0` on Linux. The CLI uses the same registration, scene loading, simulation and inspection code in both builds.

| Operation | Windows desktop | Headless |
| --- | --- | --- |
| Startup without arguments | Start play | Print help |
| `describe`, `validate`, `run`, `verify`, `inspect`, `snapshot`, `trace`, `diff`, `report` | Yes | Yes |
| `play`, `play --record`, `capture` | Yes | Hidden from help, exit 2 if requested |
| Windows Forms, audio output and D3D11 | Available | Excluded |

From the repository root, run the same command on either system.

```sh
dotnet run --project samples/Relay -- run --replay samples/Relay/data/win.json
```

Use `EngineHeadless` to override the default. The first command runs headless on Windows. The second cross-compiles the Windows target on Linux. Running that target requires the Windows .NET Desktop Runtime. Each target has separate outputs, compiler intermediates and NuGet assets. No clean or `-f` is needed.

```sh
dotnet run --project samples/Relay -p:EngineHeadless=true -- --help
dotnet build samples/Relay -p:EngineHeadless=false
```

The generator runs on `net10.0` everywhere. It carries desktop assemblies as template data under `windows/`. Keep the generated source, `Directory.Build.props`, `lib/` and `data/` together when switching systems. Rebuild from source on the destination. Use `*.Windows.cs` for presentation code and `#if WINDOWS` at the binding site. A headless game leaves `lib/windows/` out of its output. With `--modules action2d`, physics runs on either OS. See [module support](action2d.md).

## What matched

We compared Windows x64 with Ubuntu 24.04 x64 under WSL, both on .NET 10.0.16 in Release. The exact guarantee covers only the bundled scenes, recordings and seeded test below in the compared configurations. CI repeats these checks on the Windows and Ubuntu x64 runners. A mismatch fails the build. No tolerance is applied.

| Case | Last tick | Compared frames including tick 0 |
| --- | ---: | ---: |
| RELAY win / hit | 535 / 56 | 536 / 57 |
| SUNPOST win / fall | 410 / 103 | 411 / 104 |
| SKYWAY win / fall | 380 / 87 | 381 / 88 |
| Random streams `loot` and `spawn`, seed 314159 | 600 | 601 |

All 2,178 required frames matched, including inputs, state hashes and registered values. The checks also require matching trace conditions and endings. The [Windows v2 recording](../tests/PlatformProbe/relay-windows.json) used the RELAY window's step callback with D held until impact. Linux accepted it without overrides or warnings and reproduced the v1 collision at tick 56.

The [test-only probes](../tests/PlatformProbe/Program.cs) record observations in registered components. The following two results are measurements. CI prints the first changed tick, field and values if they diverge and still requires valid, complete traces.

- **Physics2D** matched for 601 frames. A rotating crate hits a frictional floor and a hinged pendulum swings for 600 steps at 60 Hz. The trace includes positions, velocity, angles and the collision count. It measures those values only. The solver's internal state is outside the snapshot.
- **Camera2D** matched for 601 frames. A moving target and changing half-life exercise `FollowSmooth` and `MathF.Pow`. The trace contains the camera center and projected target.

Other inputs, scenes, solver configurations, floating-point environments, runtime versions and CPU architectures such as ARM have no general equality guarantee. We did not compare ARM, macOS, rendered pixels, device input timing or audio.

## Repeat the comparison

Use the same revision on both machines. Run from the repository root with Python 3 and the .NET SDK. Use `python3` where that is the Python executable. Use a new output directory for each recording.

```sh
dotnet build GameEngine.slnx -c Release
dotnet test tests/Engine.Tests -c Release --no-build
python tests/check_platform.py samples
python tests/check_platform.py projects
python tests/check_platform.py record artifacts/traces
```

The projects check builds four templates plus a SUNPOST action2d consumer outside the repository. Compare the printed digests. They cover all relative file names and the exact bytes of all non-DLL files, including line endings. The check runs a physics step in the generated action2d build.

Place only the resulting JSONL files under `artifacts/windows-traces` and `artifacts/linux-traces` on one machine. CI retains these test traces for one day. No binaries are uploaded. Use the comparison script for all nine traces or the CLI for an individual pair.

```sh
python tests/check_platform.py compare artifacts/windows-traces artifacts/linux-traces
dotnet run --project samples/Relay -- diff --before artifacts/windows-traces/Relay-hit.jsonl --after artifacts/linux-traces/Relay-hit.jsonl
```

The script checks exact counts and verifies that changing just the RELAY speed at tick 1 triggers exit 1. For a mismatch, compare the first divergent tick with the preceding tick. A malformed or incomplete trace fails even for the two observational probes. Use only synthetic public data in CI. Traces can contain inputs, seeds and scene values.

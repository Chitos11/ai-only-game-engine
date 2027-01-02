# Android feasibility probe

This experiment uses an Android build of the GPU test host. It links the same RELAY and Wickwharf game, frame and scene files as the desktop comparison. The host supplies its own data root, display loop and activity lifecycle. Both builds use the GPU test assembly name to exercise the internal SDL APIs. The desktop templates and solution do not import either project.

## Build

On an x64 Linux host with .NET 10, Vulkan, the .NET Android workload, JDK 21 and an already licensed Android SDK with platform 36, run the following at the repository root.

```sh
python3 -B experiments/android/build.py
```

The two packages are `experiments/android/obj/probe-android-x64.apk` and `experiments/android/obj/probe-android-arm64.apk`. Debug signing uses the standard SDK debug identity. The packages contain the application assemblies so a debugger is unnecessary. The build prints the five largest entries by uncompressed size for each ABI. It also reports the minimum ELF load alignment of every shared object, its compression and the alignment of uncompressed file data inside the signed ZIP. If available, the SDK’s `zipalign -c -P 16 -v 4` runs as a diagnostic. The Android SDK is supplied by the runner. No license prompt is answered by the build.

Without the Android tools, run `python3 -B experiments/android/build.py --desktop` to create and verify the references. Each tape also runs against a deliberately corrupted tenth tick. The checker must identify that tick. `python3 -B experiments/android/test_probe.py` checks the log reader with divergent states, missing events, failed images and an unavailable GPU.

## Run on an ARM64 test phone

Use the `engine-probe-arm64` artifact from the specific Engine checks run. Extract the APK and install the debug app on a test phone. Different runners can have different debug identities. If Android refuses an update because the signer changed, use a clean test device or remove only the old test app if you are willing to lose its cached data.

1. Launch **엔진 기반 시험** in landscape. Dismiss Android’s first-use fullscreen navigation tip if it appears. Listen for one pickup effect and wait for the results over the moving pier. If the GPU or audio output cannot open, the card includes SDL's error. If an image fails, both games' mean channel error and percentage of pixels outside tolerance appear.
2. Tap the centre of the card. A regular engine button receives SDL mouse events from the touch. No virtual controller is installed.
3. Return to the home screen, wait a few seconds, then reopen the same app. Repeat three times. Check the animation after each return.
4. Capture the results, including the device, Vulkan details and the home return count. While the card shows **측정 중**, let the app run in the foreground. After a two-second warmup it measures up to 600 complete frame intervals within ten seconds. Going home before completion restarts the measurement. The card shows the count, median and 95th percentile of the intervals and mean drawing thread CPU time, in milliseconds. These are diagnostic measurements. The app does not upload it.

For timing and debugging, the `EngineProbe` log tag contains one JSON object per event. The `start` entry measures time from activity construction to data readiness. The `ready` entry includes simulation checks and the first presentation sample. Memory uses process PSS. The first run extracts the archive to private storage. The next launch uses that copy, unless the app version or archive digest changed.

## CI checks

A separate job boots an x64 API 35 emulator with KVM, installs the package, compares the two hashes with the Linux files, waits for app input focus after the fullscreen tutorial, taps the centre, checks three home/return cycles, then force-stops and starts the app again. A missing event, changed process, hash mismatch or bad image fails the check. When SDL reports device creation failure, the error is retained and the presentation test is deferred to the phone. In that case `present` confirms the foreground simulation checkpoint only. A separate launch on the CI x64 emulator requests a missing SDL backend and checks that the complete error fits on the visible card. The failure switch is excluded from arm64 builds.

Desktop and mobile compare RELAY at tick 180 and Wickwharf at tick 225. The reference files store the original RGBA bytes in gzip streams. The mean absolute channel difference must be at most 1.5 levels and at most 1.5% of pixels may differ by more than 12 in any channel. This allows small filter and raster edge differences while detecting a broad colour shift. Each successful GPU return checks the captured game frame and an in-memory Android screenshot outside the measured card bounds. The latter excludes an extra four pixels at the card and the outermost 5% horizontally and 6.25% vertically for system bars. Both require an RGB range of at least 20 levels with at least 5% of pixels differing from the most frequent RGB colour. Alpha never contributes. Black, white, alpha-only and card-only images must fail.

The two pinned packages target Android API 23 or later. The bridge has an Android 23 supported-platform attribute and both arm64 libraries identify NDK target 23. Vulkan availability is queried separately. The package notices are preserved with the app. See [NOTICE.txt](NOTICE.txt) for the FreeType attribution.

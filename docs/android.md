# Android APKs

## Prepare

Use .NET 10, JDK 21, Android SDK platform 36, build tools, platform tools (`adb`)
and the .NET `android` workload. Use a device with Vulkan and an arm64 CPU, or
an x86_64 emulator with Vulkan enabled. Have the SDK owner review licenses.
For NETSDK1147 install the missing workload with `dotnet workload install android`.
For XA5300 check the SDK location (`AndroidSdkDirectory`) and the JDK
(`JavaSdkDirectory`). XA5207 means a platform is missing.

## Build

Use the same engine SDK that created the desktop game. Run the first two
commands once. For an existing project start at the second command.

```sh
engine new --template relay --name Courier --out Courier
engine android --project Courier --id dev.example.courier --title Courier
cd Courier
dotnet build android
```

Edit the original sources and `data`, then repeat only the build.
`-p:GameAbi=x64` selects the emulator APK. The default ID is `dev.game.` plus
the lowercase project name without hyphens. Choose your own ID before shipping.
Both Debug and `-c Release` use a development key. Neither uses trimming or AOT.
Release disables debugging and ignores command arguments. Keep SDL and dependency
notices with the app. Exclude `android/.build`, `android/.host/.build` and
`android/out` from version control.

## Install and play

```sh
id=dev.example.courier
adb install -r android/out/Courier-arm64.apk
adb shell am start -W -n "$id/.GameActivity"
```

For x64 install `Courier-x64.apk` instead. Play uses a landscape fullscreen
window and a hardware keyboard. Touch controls are not included.

## Debug commands

From a POSIX shell, stop the app between commands. Only the Debug app reads
an argument array from its private storage. The intent flag selects that mode.
Wait for `exitcode` before reading the two complete streams.

```sh
adb shell am force-stop "$id"
adb shell run-as "$id" mkdir -p files
adb shell run-as "$id" rm -f files/exitcode
printf '%s' '["verify","--cases","data/cases.json"]' |
  adb shell -T run-as "$id" tee files/arguments.json >/dev/null
adb shell am start -W -n "$id/.GameActivity" --ez engineCli true
adb shell run-as "$id" cat files/exitcode
adb exec-out run-as "$id" cat files/stdout > result.json
adb exec-out run-as "$id" cat files/stderr > errors.txt
```

For a frame use `["render","--replay","data/win.json","--ticks","15","--out","frame.png"]`
and `adb exec-out run-as "$id" cat files/game/frame.png > frame.png`.
`run` and `perf` use the same arguments as on desktop.

## Save

Keep saves outside `data`. The host replaces that directory on a data or
version change. Set `PlaySession.Suspending` to flush the current save
between ticks during `OnStop` when the activity becomes invisible. Keep this callback
short, avoid SDL calls and leave simulation state untouched. It runs on the
Android UI thread or on desktop minimize. Losing focus alone does not save. Use `Resumed` to record elapsed
time on the next input. Keep `Closed` for normal exits. A force-stop in the
foreground can bypass all callbacks.

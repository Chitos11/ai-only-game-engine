#!/usr/bin/env bash
# Run only on a disposable CI runner with an existing, licensed Android SDK.
set -euo pipefail
test "${GITHUB_ACTIONS:-}" = true
: "${ANDROID_HOME:?Expected Android SDK}"
export PATH="$ANDROID_HOME/cmdline-tools/latest/bin:$ANDROID_HOME/platform-tools:$ANDROID_HOME/emulator:$PATH"
image="system-images;android-35;google_apis;x86_64"
# Closed stdin prevents acceptance of new license agreements.
sdkmanager --install "emulator" "$image" </dev/null
test -x "$ANDROID_HOME/emulator/emulator"
test -d "$ANDROID_HOME/system-images/android-35/google_apis/x86_64"
echo no | avdmanager create avd --name engine_probe --package "$image" --device pixel_5
test -c /dev/kvm
runner=()
if ! test -w /dev/kvm; then
  # Use the runner's existing virtualization group only for the emulator process.
  # No chmod, group membership or device rules are changed.
  runner=(sudo -n -u "$(id -un)" -g "$(stat -c %G /dev/kvm)" env "HOME=$HOME" "ANDROID_HOME=$ANDROID_HOME")
fi
adb start-server
"${runner[@]}" "$ANDROID_HOME/emulator/emulator" @engine_probe -port 5554 -accel on \
  -no-snapshot -no-window -no-audio -no-boot-anim -no-metrics -gpu swiftshader -feature Vulkan \
  -cores 2 -memory 3072 -skin 720x1280 > "$RUNNER_TEMP/engine-emulator.log" 2>&1 &
process=$!
trap 'adb -s emulator-5554 emu kill >/dev/null 2>&1 || true' EXIT
for attempt in {1..150}; do
  if ! kill -0 "$process" 2>/dev/null; then
    grep -Ei 'ERROR|PANIC|FATAL' "$RUNNER_TEMP/engine-emulator.log" | tail -8
    exit 1
  fi
  if test "$(adb -s emulator-5554 shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = 1; then
    adb -s emulator-5554 shell input keyevent KEYCODE_WAKEUP
    adb -s emulator-5554 shell wm dismiss-keyguard
    python3 -u -B experiments/android/device.py
    exit 0
  fi
  sleep 2
done
echo "Android emulator boot timed out" >&2
exit 1

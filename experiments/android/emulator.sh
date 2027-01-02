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
# avdmanager and the emulator can have different defaults for the AVD directory.
export ANDROID_AVD_HOME="$RUNNER_TEMP/engine-avd"
mkdir "$ANDROID_AVD_HOME"
echo no | avdmanager create avd --name engine_probe --package "$image" --device pixel_5 \
  --path "$ANDROID_AVD_HOME/engine_probe.avd"
test -s "$ANDROID_AVD_HOME/engine_probe.ini"
test -s "$ANDROID_AVD_HOME/engine_probe.avd/config.ini"
test -c /dev/kvm
runner=()
if ! test -w /dev/kvm; then
  # Only the SDK emulator needs KVM. Use the GitHub-hosted runner's existing
  # sudo access without modifying device permissions, groups or runner policy.
  test "${RUNNER_ENVIRONMENT:-}" = github-hosted
  runner=(sudo -n -- env "HOME=$HOME" "ANDROID_HOME=$ANDROID_HOME" "ANDROID_AVD_HOME=$ANDROID_AVD_HOME")
fi
emulator="$ANDROID_HOME/emulator/emulator"
log="$RUNNER_TEMP/engine-emulator.log"
options=()
if "$emulator" -help-all > "$RUNNER_TEMP/engine-emulator-options" 2>&1 &&
   grep -Eq '^[[:space:]]*-no-metrics([[:space:]]|$)' "$RUNNER_TEMP/engine-emulator-options"; then
  options+=(-no-metrics)
fi

boot_failure() {
  # Preserve unknown-option and startup failures even if they lack an ERROR prefix.
  grep -Ei 'error|panic|fatal|unknown|invalid|failed|could not|cannot|denied|not found|not support|requires|unable|sudo:' "$log" \
    | sed -E 's@/[^ ]+@<path>@g' | tail -12 || true
  exit 1
}

adb start-server
"${runner[@]}" "$emulator" -avd engine_probe -port 5554 -accel on \
  -no-snapshot -no-window -no-audio -no-boot-anim "${options[@]}" -gpu swiftshader -feature Vulkan \
  -cores 2 -memory 3072 -skin 720x1280 > "$log" 2>&1 &
process=$!
trap 'adb -s emulator-5554 emu kill >/dev/null 2>&1 || true' EXIT
for attempt in {1..150}; do
  if ! kill -0 "$process" 2>/dev/null; then
    boot_failure
  fi
  if test "$(adb -s emulator-5554 shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = 1; then
    adb -s emulator-5554 shell input keyevent KEYCODE_WAKEUP
    adb -s emulator-5554 shell wm dismiss-keyguard
    case "${1:-probe}" in
      probe) python3 -u -B experiments/android/device.py ;;
      games) python3 -u -B tests/android/emulated.py ;;
      *) exit 2 ;;
    esac
    exit 0
  fi
  sleep 2
done
echo "Android emulator boot timed out" >&2
boot_failure

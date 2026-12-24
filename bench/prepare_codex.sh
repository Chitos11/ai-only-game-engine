#!/bin/sh
# Extract only the official Linux x64 executables into a fresh private directory.
set -eu
umask 077
dest=$(mktemp -d)
cd "$dest"
curl -q -fsSL --retry 2 --proto '=https' --proto-redir '=https' \
  'https://registry.npmjs.org/@openai/codex/-/codex-0.180.0-linux-x64.tgz' -o codex.tgz
# dist.integrity from @openai/codex@0.180.0-linux-x64, decoded from base64.
digest=27834356eb39a264c22bea2737e6bc28551c5e63f675d737141fc53e292b1907c8539789c8c67fe60bb96efa78f7ef696dbbf1d98c0ee950ccaa64fe6ab73242
printf '%s  codex.tgz\n' "$digest" | sha512sum --check --status
vendor=package/vendor/x86_64-unknown-linux-musl
tar -xzf codex.tgz --no-same-owner --strip-components=4 \
  "$vendor/bin/codex" "$vendor/bin/codex-code-mode-host" "$vendor/codex-path/rg" \
  "$vendor/codex-resources/bwrap"
rm -- codex.tgz
mkdir codex-resources
mv bwrap codex-resources/
for binary in codex codex-code-mode-host rg codex-resources/bwrap; do
  test -x "$binary"
done
printf '%s/codex\n' "$dest"

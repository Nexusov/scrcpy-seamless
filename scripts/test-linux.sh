#!/usr/bin/env bash
# Verify packaged runtime and lifecycle without a connected device.
set -euo pipefail

package=${1:?pass the extracted package}
export SCRCPY_TEST_PRODUCTION_RUNTIME="$package/runtime"
export SCRCPY_TEST_MACHINE_CHILD=${2:?pass the production-linked fixture}
project=tests/desktop/ScrcpySeamless.Infrastructure.Tests/ScrcpySeamless.Infrastructure.Tests.csproj
test -x "$SCRCPY_TEST_MACHINE_CHILD"
test -f "$SCRCPY_TEST_PRODUCTION_RUNTIME/runtime-manifest.json"
test -x "$package/ocr/tesseract"
fixture=tests/desktop/ScrcpySeamless.UpdateFixture
export SCRCPY_TEST_UPDATE_FIXTURE="$(dirname "$SCRCPY_TEST_MACHINE_CHILD")/update-fixture"
dotnet restore "$fixture" --locked-mode
dotnet publish "$fixture" --configuration Release --no-restore --output "$SCRCPY_TEST_UPDATE_FIXTURE"
dotnet restore "$project" --locked-mode
SCRCPY_TEST_X11_PREVIEW=1 LD_LIBRARY_PATH=${3:?pass the fixture library directory} \
    xvfb-run -a dotnet test "$project" --configuration Release --no-restore

# The isolated preview must map a real window and respond to a normal close.
timeout 35s xvfb-run -a bash -euc '
    openbox &
    wm=$!
    trap "kill $wm 2>/dev/null || true" EXIT
    until wmctrl -m >/dev/null 2>&1; do kill -0 "$wm"; sleep 0.1; done
    "$1/ScrcpySeamless.Desktop" --preview &
    app=$!
    window=$(xdotool search --sync --onlyvisible --all --pid "$app" --name "^scrcpy Seamless$" | head -1)
    xdotool getwindowgeometry "$window"
    wmctrl -ic "$window"
    wait "$app"
' bash "$package"

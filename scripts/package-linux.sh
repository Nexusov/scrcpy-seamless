#!/usr/bin/env bash
# Run from a clean checkout with JDK 17, Android SDK and the pinned .NET SDK.
set -euo pipefail

cd "$(git rev-parse --show-toplevel)"
source_sha=$(git rev-parse HEAD)
[[ $(uname -sm) == 'Linux x86_64' && -z $(git status --porcelain) ]] || {
    echo 'A clean Linux x86_64 checkout is required.' >&2
    exit 1
}
mkdir -p work dist/portable
work=$(mktemp -d "$PWD/work/linux-x64.XXXXXXXX")
echo "Build directory: $work"
project=src/desktop/ScrcpySeamless.Desktop
version=$(dotnet msbuild "$project" -nologo -getProperty:Version)
name=scrcpy-seamless-$version-linux-x64
archive="$PWD/dist/portable/$name.tar.gz"
[[ ! -e $archive && ! -e $archive.sha256 ]] || { echo "Already exists: $archive" >&2; exit 1; }

(
    cd src/scrcpy
    bash gradlew :server:assembleRelease --no-daemon --dependency-verification=strict
)
bash scripts/build-linux-deps.sh "$work/deps"
bash scripts/build-linux-ocr.sh "$work/ocr"
export PKG_CONFIG_PATH="$work/deps/prefix/lib/pkgconfig"
options=(-Dportable=true -Dcompile_server=false -Dusb=false -Dv4l2=false)
meson setup "$work/debug" src/scrcpy --buildtype=debug "${options[@]}"
meson compile -C "$work/debug" -j "${JOBS:-4}"
LD_LIBRARY_PATH="$work/deps/prefix/lib" meson test -C "$work/debug" --print-errorlogs
meson setup "$work/release" src/scrcpy --buildtype=release --strip "${options[@]}"
meson compile -C "$work/release" -j "${JOBS:-4}"
meson install -C "$work/release" --destdir "$work/install" --no-rebuild

dotnet restore "$project" --locked-mode
dotnet publish "$project" -f net10.0 -r linux-x64 --self-contained true -c Release \
    --no-restore -p:ContinuousIntegrationBuild=true -p:SourceRevisionId="$source_sha" \
    --output "$work/publish"
python3 scripts/stage-linux.py "$work" "$source_sha" "$version"

# Exercise the extracted tree at a different location with no build paths.
stage="$work/$name"
tar -C "$work" -czf "$work/$name.tar.gz" "$name"
extract="$work/extracted package"
mkdir "$extract"
tar -C "$extract" -xzf "$work/$name.tar.gz"
diff -qr "$stage" "$extract/$name"
runtime="$extract/$name/runtime"
(
    cd "$extract/$name"
    sha256sum --quiet -c SHA256SUMS
    test -x ScrcpySeamless.Desktop && test -x runtime/adb && test -x runtime/scrcpy
    env -u LD_LIBRARY_PATH runtime/scrcpy --version
)
SCRCPY_TEST_UPDATE_ARCHIVE="$work/$name.tar.gz" \
    bash scripts/test-linux.sh "$extract/$name" "$work/debug/app/test_machine_child" "$work/deps/prefix/lib"

[[ $(git rev-parse HEAD) == "$source_sha" && -z $(git status --porcelain) ]]
cp --no-clobber "$work/$name.tar.gz" "$archive"
cmp "$work/$name.tar.gz" "$archive"
(cd dist/portable && sha256sum "$name.tar.gz" | tee "$name.tar.gz.sha256")

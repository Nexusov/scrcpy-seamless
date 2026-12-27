#!/usr/bin/env bash
# Build the PNG-only local recognizer without Tesseract's network or training tools.
set -euo pipefail

work=${1:?pass an OCR build directory}
mkdir -p "$work"
cd "$work"
jobs=${JOBS:-4}

unpack() {
    local name=$1 url=$2 hash=$3 target=$4
    if [[ ! -f $name ]]; then
        curl --fail --location --silent --show-error --proto '=https' "$url" -o "$name"
    fi
    echo "$hash  $name" | sha256sum -c -
    mkdir "$target"
    tar -xf "$name" --strip-components=1 -C "$target"
}

unpack leptonica-1.87.0.tar.gz https://github.com/DanBloomberg/leptonica/releases/download/1.87.0/leptonica-1.87.0.tar.gz \
    c73363397f96eb1295602bf44d708a994ad42046c791bf03ea0505d829bdb6a7 lep
unpack tesseract-5.5.6.tar.gz https://codeload.github.com/tesseract-ocr/tesseract/tar.gz/fd17c671c51d6f752f5497345b8cd789297042a6 \
    4db5e15f270712bb7a86926c478a2bcf2aea4cd90f7ff20f333237742f8b3547 tess

prefix="$PWD/prefix"
common=(-G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$prefix" -DBUILD_SHARED_LIBS=OFF)
cmake -S lep -B build-lep "${common[@]}" -DBUILD_PROG=OFF \
    -DENABLE_GIF=OFF -DENABLE_JPEG=OFF -DENABLE_TIFF=OFF -DENABLE_WEBP=OFF -DENABLE_OPENJPEG=OFF
cmake --build build-lep --parallel "$jobs"
cmake --install build-lep
cmake -S tess -B build-tess "${common[@]}" -DCMAKE_PREFIX_PATH="$prefix" \
    -DBUILD_TRAINING_TOOLS=OFF -DENABLE_NATIVE=OFF -DDISABLE_ARCHIVE=ON \
    -DDISABLE_CURL=ON -DDISABLE_TIFF=ON -DGRAPHICS_DISABLED=ON \
    -DDISABLED_LEGACY_ENGINE=ON -DFAST_FLOAT=OFF -DINSTALL_CONFIGS=OFF
cmake --build build-tess --parallel "$jobs" --target tesseract
cmake --install build-tess --strip
"$prefix/bin/tesseract" --version

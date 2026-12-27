#!/usr/bin/env bash
# Build the shared libraries from the same upstream sources as the Windows release.
set -euo pipefail

work=${1:?pass an empty build directory}
mkdir -p "$work"
work=$(realpath "$work")
cd "$work"
prefix="$work/prefix"
jobs=${JOBS:-4}

unpack() {
    local name=$1 url=$2 hash=$3
    if [[ ! -f $name ]]; then
        curl --fail --location --silent --show-error --proto '=https' "$url" -o "$name"
    fi
    echo "$hash  $name" | sha256sum -c -
    mkdir "$name.src"
    tar -xf "$name" --strip-components=1 -C "$name.src"
}

unpack sdl-3.4.22.tar.gz https://github.com/libsdl-org/SDL/archive/refs/tags/release-3.4.22.tar.gz \
    57f2e10625fcc9190e3393d1c28dc9162e86c72414c50fff679d3e3c3519c349
unpack dav1d-1.5.5.tar.xz https://downloads.videolan.org/pub/videolan/dav1d/1.5.5/dav1d-1.5.5.tar.xz \
    ca96b1d0ba3f01f55de7231d775892b64994ba061aaeeaaa4f662a390b3abf9e
unpack ffmpeg-9.1.tar.xz https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz \
    1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433

cmake -S sdl-3.4.22.tar.gz.src -B sdl -G Ninja -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_INSTALL_PREFIX="$prefix" -DCMAKE_INSTALL_LIBDIR=lib -DSDL_SHARED=ON \
    -DSDL_STATIC=OFF -DSDL_TEST_LIBRARY=OFF -DSDL_TESTS=OFF -DSDL_X11=ON
cmake --build sdl --parallel "$jobs"
cmake --install sdl --strip

meson setup dav1d dav1d-1.5.5.tar.xz.src --prefix="$prefix" --libdir=lib \
    --default-library=static --buildtype=release -Db_staticpic=true \
    -Denable_tools=false -Denable_tests=false
ninja -C dav1d -j "$jobs" install

export PKG_CONFIG_PATH="$prefix/lib/pkgconfig"
cd ffmpeg-9.1.tar.xz.src
./configure --prefix="$prefix" --disable-static --enable-shared --disable-autodetect \
    --disable-programs --disable-doc --disable-swscale --disable-avfilter \
    --disable-avdevice --disable-network --disable-everything \
    --enable-swresample --enable-libdav1d --enable-zlib \
    --enable-decoder=h264,hevc,av1,libdav1d,pcm_s16le,opus,aac,flac,png \
    --enable-protocol=file --enable-demuxer=image2 --enable-parser=png \
    --enable-muxer=matroska,mp4,opus,flac,wav
make -j "$jobs" install

#!/bin/bash
# Cross-compiles transcribe.cpp v0.6.0 (MIT) for Android arm64-v8a (API 26)
# and packages libtranscribe.so + libggml*.so into dist/transcribe-native-0.6.0-android-arm64.tar.gz
# for upload to the `build-deps` GitHub release.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="v0.6.0"
ABI="arm64-v8a"
API_LEVEL=26

: "${ANDROID_HOME:=$HOME/Library/Android/sdk}"
if [ -z "${ANDROID_NDK_HOME:-}" ]; then
  ANDROID_NDK_HOME="$(ls -d "$ANDROID_HOME"/ndk/* 2>/dev/null | sort -V | tail -1 || true)"
fi
if [ -z "${ANDROID_NDK_HOME:-}" ] || [ ! -f "$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake" ]; then
  echo "error: ANDROID_NDK_HOME not found (set ANDROID_NDK_HOME or install Android NDK)" >&2
  exit 1
fi
if ! command -v cmake >/dev/null 2>&1; then
  echo "error: cmake not found in PATH" >&2
  exit 1
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

echo "▸ Cloning transcribe.cpp $VERSION"
git clone --depth 1 --branch "$VERSION" https://github.com/handy-computer/transcribe.cpp.git "$WORK/src"

echo "▸ Configuring CMake ($ABI, API $API_LEVEL)"
cmake -S "$WORK/src" -B "$WORK/build" \
  -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake" \
  -DANDROID_ABI="$ABI" \
  -DANDROID_PLATFORM="android-$API_LEVEL" \
  -DANDROID_STL=c++_static \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_SHARED_LINKER_FLAGS="-Wl,-z,max-page-size=16384" \
  -DTRANSCRIBE_BUILD_SHARED=ON \
  -DTRANSCRIBE_BUILD_TESTS=OFF \
  -DTRANSCRIBE_BUILD_EXAMPLES=OFF \
  -DTRANSCRIBE_BUILD_TOOLS=OFF \
  -DTRANSCRIBE_USE_OPENMP=OFF

echo "▸ Building libtranscribe.so"
cmake --build "$WORK/build" -j"$(sysctl -n hw.ncpu 2>/dev/null || nproc || echo 4)"

OUT_DIR="$ROOT/dist"
STAGE="$WORK/transcribe-native-android-$ABI"
mkdir -p "$OUT_DIR" "$STAGE"
find "$WORK/build" -name '*.so' -exec cp -L {} "$STAGE/" \;
STRIP="$(find "$ANDROID_NDK_HOME/toolchains/llvm/prebuilt" -name 'llvm-strip' | head -n 1 || true)"
if [ -n "$STRIP" ] && [ -x "$STRIP" ]; then
  echo "▸ Stripping debug symbols with $STRIP"
  "$STRIP" --strip-unneeded "$STAGE"/*.so
fi
cp "$WORK/src/LICENSE" "$STAGE/LICENSE"
tar -C "$WORK" -czf "$OUT_DIR/transcribe-native-0.6.0-android-arm64.tar.gz" "transcribe-native-android-$ABI"
shasum -a 256 "$OUT_DIR/transcribe-native-0.6.0-android-arm64.tar.gz"
echo "✓ Built $OUT_DIR/transcribe-native-0.6.0-android-arm64.tar.gz"

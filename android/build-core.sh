#!/bin/bash
# Builds the Rust core for Android into the app module:
#
#   app/src/main/jniLibs/<abi>/libyuyue_core.so    the core, for 64-bit and 32-bit ARM phones
#   app/src/main/java/uniffi/yuyue_core/           the Kotlin side of the bindings (UniFFI)
#
# Usage: android/build-core.sh [--debug] [--arm64]   --arm64 builds only the 64-bit library
# Needs ANDROID_NDK_HOME (or ANDROID_HOME with the NDK installed) and `cargo install cargo-ndk`.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CORE="$ROOT/core"
APP="$ROOT/android/app/src/main"

PROFILE=release
ABIS=(arm64-v8a armeabi-v7a)
for arg in "$@"; do
  case "$arg" in
    --debug) PROFILE=dev ;;
    --arm64) ABIS=(arm64-v8a) ;;
    *) echo "unknown option: $arg" >&2; exit 2 ;;
  esac
done

# shellcheck disable=SC1091
[ -f "$HOME/.cargo/env" ] && . "$HOME/.cargo/env"
: "${ANDROID_HOME:=$HOME/Library/Android/sdk}"
if [ -z "${ANDROID_NDK_HOME:-}" ]; then
  ANDROID_NDK_HOME="$(ls -d "$ANDROID_HOME"/ndk/* | sort -V | tail -1)"
fi
export ANDROID_NDK_HOME

TARGETS=()
for abi in "${ABIS[@]}"; do TARGETS+=(-t "$abi"); done
echo "▸ core for ${ABIS[*]} ($PROFILE)"
# Clear stale .so files (including old hashed libzhconv-*.so artifacts) before rebuilding.
for abi in "${ABIS[@]}"; do rm -rf "$APP/jniLibs/$abi"; done
# Android 8 (API 26) is the oldest the app supports.
(cd "$CORE" && cargo ndk --platform 26 "${TARGETS[@]}" -o "$APP/jniLibs" build -p yuyue-core --lib --profile "$PROFILE" --quiet)
# Only libyuyue_core.so is linked at runtime; strip any stray build-artifact dylibs (e.g. libzhconv-*.so).
for abi in "${ABIS[@]}"; do find "$APP/jniLibs/$abi" -maxdepth 1 -name 'libzhconv-*.so' -delete 2>/dev/null || true; done

# Bundle transcribe.cpp v0.6.0 arm64-v8a runtime libraries if staged locally or downloadable from build-deps.
if printf '%s\n' "${ABIS[@]}" | grep -qx "arm64-v8a"; then
  TC_SHA="e4da100411cc69b6d3292f2c33cf25195e5c0a232a5764eee39405901dca0293"
  TC_TAR="${YUYUE_TRANSCRIBE_ANDROID_TAR:-$ROOT/dist/transcribe-native-0.6.0-android-arm64.tar.gz}"
  TC_TMP=""
  if [ ! -f "$TC_TAR" ]; then
    TC_TMP="$(mktemp -d)"
    TC_DL="$TC_TMP/transcribe-android.tar.gz"
    TC_URL="https://github.com/inokoru/yuyue/releases/download/build-deps/transcribe-native-0.6.0-android-arm64.tar.gz"
    if curl -fsSL --connect-timeout 15 --retry 2 -o "$TC_DL" "$TC_URL" 2>/dev/null; then
      GOT_SHA=""
      if command -v shasum >/dev/null 2>&1; then
        GOT_SHA="$(shasum -a 256 "$TC_DL" | awk '{print $1}')"
      elif command -v sha256sum >/dev/null 2>&1; then
        GOT_SHA="$(sha256sum "$TC_DL" | awk '{print $1}')"
      else
        echo "error: neither shasum nor sha256sum found in PATH" >&2
        rm -rf "$TC_TMP"
        exit 1
      fi
      if [ "$GOT_SHA" = "$TC_SHA" ]; then
        TC_TAR="$TC_DL"
      else
        echo "warning: checksum mismatch for $TC_URL (got $GOT_SHA); ignoring corrupted download" >&2
      fi
    fi
  fi
  if [ -f "$TC_TAR" ]; then
    echo "▸ transcribe.cpp arm64-v8a libs"
    mkdir -p "$APP/jniLibs/arm64-v8a"
    TC_EXTRACT="$(mktemp -d)"
    tar -xzf "$TC_TAR" -C "$TC_EXTRACT"
    find "$TC_EXTRACT" -name '*.so' -exec cp -f {} "$APP/jniLibs/arm64-v8a/" \;
    rm -rf "$TC_EXTRACT"
  elif [ "$PROFILE" = "release" ] && [ "${YUYUE_ALLOW_MISSING_TRANSCRIBE:-0}" != "1" ]; then
    [ -z "$TC_TMP" ] || rm -rf "$TC_TMP"
    echo "error: transcribe-native-0.6.0-android-arm64.tar.gz is required for release builds (run scripts/build-transcribe-android.sh or set YUYUE_ALLOW_MISSING_TRANSCRIBE=1)" >&2
    exit 1
  else
    echo "note: transcribe-native-0.6.0-android-arm64.tar.gz not found; Cohere runtime disabled on Android (run scripts/build-transcribe-android.sh to build it)" >&2
  fi
  [ -z "$TC_TMP" ] || rm -rf "$TC_TMP"

  # Bundle NeuTTS Mini 1 v2.0.0 arm64-v8a runtime library + neutts-data if staged locally or downloadable from build-deps.
  NT_SHA="d375eb040104ebb6e23213b2bcc645fbfafe30f4c60743f5f83439bf63b3441f"
  NT_TAR="${YUYUE_NEUTTS_ANDROID_TAR:-$ROOT/dist/neutts-native-2.0.0-android-arm64.tar.gz}"
  NT_TMP=""
  if [ ! -f "$NT_TAR" ]; then
    NT_TMP="$(mktemp -d)"
    NT_DL="$NT_TMP/neutts-android.tar.gz"
    NT_URL="https://github.com/inokoru/yuyue/releases/download/build-deps/neutts-native-2.0.0-android-arm64.tar.gz"
    if curl -fsSL --connect-timeout 15 --retry 2 -o "$NT_DL" "$NT_URL" 2>/dev/null; then
      GOT_NT_SHA=""
      if command -v shasum >/dev/null 2>&1; then
        GOT_NT_SHA="$(shasum -a 256 "$NT_DL" | awk '{print $1}')"
      elif command -v sha256sum >/dev/null 2>&1; then
        GOT_NT_SHA="$(sha256sum "$NT_DL" | awk '{print $1}')"
      fi
      if [ "$GOT_NT_SHA" = "$NT_SHA" ]; then
        NT_TAR="$NT_DL"
      else
        echo "warning: checksum mismatch for $NT_URL (got $GOT_NT_SHA); ignoring corrupted download" >&2
      fi
    fi
  fi
  if [ -f "$NT_TAR" ]; then
    echo "▸ NeuTTS 2.0.0 arm64-v8a lib & data"
    mkdir -p "$APP/jniLibs/arm64-v8a"
    NT_EXTRACT="$(mktemp -d)"
    tar -xzf "$NT_TAR" -C "$NT_EXTRACT"
    find "$NT_EXTRACT" -name 'libneutts.so' -exec cp -f {} "$APP/jniLibs/arm64-v8a/" \;
    NT_DATA_SRC="$(find "$NT_EXTRACT" -type d -name 'neutts-data' | head -n 1 || true)"
    if [ -n "$NT_DATA_SRC" ] && [ -d "$NT_DATA_SRC" ]; then
      rm -rf "$APP/assets/neutts-data"
      mkdir -p "$APP/assets"
      cp -R "$NT_DATA_SRC" "$APP/assets/neutts-data"
    fi
    rm -rf "$NT_EXTRACT"
  else
    echo "note: neutts-native-2.0.0-android-arm64.tar.gz not found; NeuTTS runtime disabled on Android (run scripts/build-neutts-android.sh to build it)" >&2
  fi
  [ -z "$NT_TMP" ] || rm -rf "$NT_TMP"
fi

echo "▸ Kotlin bindings"
OUT_DIR=$([ "$PROFILE" = dev ] && echo debug || echo release)
LIB="$CORE/target/aarch64-linux-android/$OUT_DIR/libyuyue_core.so"
rm -rf "$APP/java/uniffi"
(cd "$CORE" && cargo run -p uniffi-bindgen --quiet -- generate "$LIB" --language kotlin --out-dir "$APP/java" --no-format)
echo "✓ $APP/jniLibs, $APP/java/uniffi"

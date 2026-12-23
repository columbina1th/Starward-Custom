#!/usr/bin/env bash
set -e
ROOT="$(cd "$(dirname "$0")" && pwd)"
export JAVA_HOME="$ROOT/android-toolchain/jdk17"
export PATH="$JAVA_HOME/bin:$PATH"
export ANDROID_HOME="$ROOT/android-toolchain/android-sdk"
export ANDROID_SDK_ROOT="$ANDROID_HOME"
cd "$ROOT/app"
"$ROOT/android-toolchain/gradle-8.9/bin/gradle" assembleRelease --no-daemon --console=plain
echo "APK:"
ls -lh app/build/outputs/apk/release/

#!/usr/bin/env bash
# Builds server/demostage-server.jar (the part of DemoStage that runs on the phone).
# Needs a JDK and the Android SDK (ANDROID_HOME with a platform and build-tools installed).
# GitHub Actions runs this on every change under server/ and commits the jar, so a Windows
# build only needs the committed jar.
set -euo pipefail
cd "$(dirname "$0")"
SDK="${ANDROID_HOME:-${ANDROID_SDK_ROOT:?set ANDROID_HOME}}"
PLATFORM=$(ls -d "$SDK"/platforms/android-* | sort -V | tail -1)
BUILD_TOOLS=$(ls -d "$SDK"/build-tools/* | sort -V | tail -1)
echo "Using $PLATFORM and $BUILD_TOOLS"
rm -rf out && mkdir -p out/classes out/dex
javac --release 8 -Xlint:-options -cp "$PLATFORM/android.jar" -d out/classes $(find src -name '*.java')
"$BUILD_TOOLS/d8" --release --min-api 21 --lib "$PLATFORM/android.jar" --output out/dex $(find out/classes -name '*.class')
(cd out/dex && rm -f ../demostage-server.jar && zip -q -X ../demostage-server.jar classes.dex)
cp out/demostage-server.jar demostage-server.jar
rm -rf out
ls -l demostage-server.jar

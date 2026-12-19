#!/bin/bash
# Builds libgit2 for the Android app into G3MStudio.Android/obj/libgit2/<abi>/.
# The commit is the one LibGit2Sharp 0.32.0 binds (its native file is libgit2-5853918.so). No TLS or SSH: HTTPS goes through .NET (Mobile/GitHttp.cs).
# Needs ANDROID_NDK_HOME, cmake and ninja (the SDK's cmake package has both).
set -euo pipefail
COMMIT=5853918c4c6a7b12f8becf4bd11ff4362ebb9020
HERE=$(cd "$(dirname "$0")/.." && pwd)
WORK=${LIBGIT2_WORK:-$HERE/obj/libgit2-src}
mkdir -p "$WORK"
if [ ! -d "$WORK/libgit2-$COMMIT" ]; then
  curl -sSL "https://codeload.github.com/libgit2/libgit2/tar.gz/$COMMIT" | tar xz -C "$WORK" --exclude='*/tests/*'
fi
STRIP=$(ls "$ANDROID_NDK_HOME"/toolchains/llvm/prebuilt/*/bin/llvm-strip* | head -1)
for ABI in arm64-v8a x86_64; do
  B="$WORK/build-$ABI"
  cmake -S "$WORK/libgit2-$COMMIT" -B "$B" -G Ninja -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake" \
    -DANDROID_ABI=$ABI -DANDROID_PLATFORM=26 -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DBUILD_TESTS=OFF -DBUILD_CLI=OFF -DBUILD_EXAMPLES=OFF \
    -DUSE_HTTPS=OFF -DUSE_SSH=OFF -DUSE_BUNDLED_ZLIB=ON -DREGEX_BACKEND=builtin -DUSE_HTTP_PARSER=builtin -DUSE_NTLMCLIENT=OFF -DUSE_GSSAPI=OFF \
    -DLIBGIT2_FILENAME=git2-5853918 -DCMAKE_C_FLAGS="-Dinline=__inline__" -DCMAKE_SHARED_LINKER_FLAGS="-Wl,-z,max-page-size=16384"
  cmake --build "$B"
  mkdir -p "$HERE/obj/libgit2/$ABI"
  "$STRIP" --strip-unneeded -o "$HERE/obj/libgit2/$ABI/libgit2-5853918.so" "$B/libgit2-5853918.so"
done

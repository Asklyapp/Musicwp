#!/bin/sh
# Builds AutomixCore.dll (ARM, for the Windows phone) from the engine in this repo, with the llvm-mingw cross compiler.
#   sh WinPhone/Native/build.sh <llvm-mingw dir> [armv7|aarch64|x86_64|i686]     (run from the repo root)
set -e
TC="$1"; ARCH="${2:-armv7}"
CXX="$TC/bin/$ARCH-w64-mingw32-clang++"
OUT=WinPhone/Native/out/$ARCH; mkdir -p $OUT
FLAGS="-std=gnu++17 -O2 -DNDEBUG -w -IThirdParty/rubberband -IThirdParty/signalsmith -ILocalTunes/AutomixCore -ILocalTunes/AutomixCore/bc -ILocalTunes/AutomixCore/madmom"
$CXX $FLAGS -c ThirdParty/rubberband/single/RubberBandSingle.cpp -o $OUT/rb.o
$CXX $FLAGS -shared -static -o $OUT/AutomixCore.dll \
  WinPhone/Native/automix_wp.cpp LocalTunes/AutomixCore/automix_analyze.cpp LocalTunes/AutomixCore/automix_stems.cpp \
  LocalTunes/AutomixCore/bc/*.cpp LocalTunes/AutomixCore/madmom/mm_beats.cpp $OUT/rb.o
ls -la $OUT/AutomixCore.dll

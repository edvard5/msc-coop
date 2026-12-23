#!/usr/bin/env bash
# Builds msccoop_voice.dll (x64): Opus 1.5.2 + RNNoise 0.2 + the C API in voice/. Uses the llvm-mingw toolchain.
set -e
cd "$(dirname "$0")"
CC="${CC:-/c/Users/poten/Documents/sa-coop/toolchain/llvm-mingw/bin/x86_64-w64-mingw32-clang.exe}"
SRC="$(ls opus/src/*.c opus/celt/*.c opus/silk/*.c opus/silk/float/*.c rnnoise/src/*.c voice/*.c | grep -v -E 'opus_demo|repacketizer_demo|opus_compare|celt/opus_custom_demo|mlp_train|_demo|dump_|write_weights|compile_' )"
mkdir -p out
"$CC" -shared -O2 -static -w -o out/msccoop_voice.dll \
  -DOPUS_BUILD -DVAR_ARRAYS -DHAVE_LRINT -DHAVE_LRINTF '-DPACKAGE_VERSION="1.5.2"' \
  -Iopus/include -Iopus/celt -Iopus/silk -Iopus/silk/float -Iopus/src -Irnnoise/include -Irnnoise/src \
  $SRC -lm
ls -la out/msccoop_voice.dll

#!/usr/bin/env bash
# usage: tools/build.sh 0.1.0   -> dist/v0.1.0/{msc-coop.zip, MSCCoop-Launcher.exe}
set -euo pipefail
V="${1:?version, e.g. 0.1.0}"
cd "$(dirname "$0")/.."
OUT="dist/v$V"; rm -rf "$OUT" stage; mkdir -p "$OUT" "stage/mysummercar_Data/Managed"
dotnet build src/MSCCoop.Loader -c Release -nologo -v q -p:CoopVersion="$V" | grep -E "error|Error\(s\)"
dotnet build src/MSCCoop -c Release -nologo -v q -p:CoopVersion="$V" | grep -E "error|Error\(s\)"
dotnet build launcher -c Release -nologo -v q -p:CoopVersion="$V" | grep -E "error|Error\(s\)"
cp src/MSCCoop.Loader/bin/Release/net35/MSCCoop.Loader.exe stage/mysummercar_Data/Managed/MSCCoop.Loader.dll
cp src/MSCCoop/bin/Release/net35/MSCCoop.dll stage/mysummercar_Data/Managed/
cp third_party/doorstop/x64/winhttp.dll stage/
mkdir -p stage/mysummercar_Data/Plugins stage/MSCCoop_licenses
[ -f native/out/msccoop_voice.dll ] || native/build.sh
cp native/out/msccoop_voice.dll stage/mysummercar_Data/Plugins/
cp native/opus/COPYING stage/MSCCoop_licenses/Opus.txt; cp native/rnnoise/COPYING stage/MSCCoop_licenses/RNNoise.txt; cp LICENSE stage/MSCCoop_licenses/MSCCoop.txt
(cd stage && python -c "
import zipfile,os
with zipfile.ZipFile('../$OUT/msc-coop.zip','w',zipfile.ZIP_DEFLATED) as z:
    for r,_,fs in os.walk('.'):
        for f in fs:
            p=os.path.join(r,f); z.write(p, os.path.relpath(p,'.').replace(os.sep,'/'))
")
cp launcher/bin/Release/net48/MSCCoop-Launcher.exe "$OUT/"
rm -rf stage
ls -la "$OUT"; unzip -l "$OUT/msc-coop.zip"

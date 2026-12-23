#!/usr/bin/env bash
# For developers only - players just use the finished zip in dist/.
# Usage: build.sh <unpacked BepInEx 6 IL2CPP x64> <BepInEx/interop folder> <sample.vrm>
set -euo pipefail
bep=$(realpath "$1"); interop=$(realpath "$2"); sample=$(realpath "$3"); cd "$(dirname "$0")"
dotnet run -c Release --project src/Tests
dotnet build -c Release src/Plugin -v q -p:BepInExDir="$bep" -p:InteropDir="$interop"
out=build/zip; rm -rf build; mkdir -p "$out" dist
cp -r "$bep"/. "$out"; rm -f "$out/changelog.txt"; cp -r package/BepInEx package/VRoidAvatars "$out"
p="$out/BepInEx/plugins/VRoidFinalFantasy"; mkdir -p "$p"
cp src/Plugin/bin/Release/net6.0/{VRoidFinalFantasy,VRoidFF.Core,StbImageSharp}.dll package/THIRD-PARTY.txt "$p"
i=0; for c in "Everyone Else" Warrior Thief Monk "Red Mage" "White Mage" "Black Mage" Knight Ninja Master "Red Wizard" "White Wizard" "Black Wizard"; do
  mkdir -p "$out/VRoidAvatars/$(printf %02d $i) $c"; i=$((i+1)); done
mkdir -p "$out/VRoidAvatars/Animations"; cp "$sample" "$out/VRoidAvatars/00 Everyone Else/Sample Avatar.vrm"
find "$out/VRoidAvatars" "$p" -name '*.txt' -exec sed -i 's/\r*$/\r/' {} +
rm -f dist/*.zip; (cd "$out" && zip -qr9 ../../dist/VRoidFinalFantasy.zip .)
# Small download for people who already have the mod: keeps their avatars and settings.
(cd "$out" && zip -qr9 ../../dist/VRoidFinalFantasy-Update.zip BepInEx/plugins "VRoidAvatars/READ ME FIRST.txt")
ls -la dist

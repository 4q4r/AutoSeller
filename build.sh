#!/bin/bash

# Build script for the AutoSeller ASF plugin.
#
# Usage:
#   ./build.sh            # build for the ASF version currently checked out in the submodule
#   ./build.sh <tag>      # check the submodule out to <tag> first (e.g. ./build.sh 6.3.7.0)
#
# Produces out/AutoSeller.zip containing AutoSeller/AutoSeller.dll — the layout ASF expects
# for the plugin directory. AutoSeller is English-only, so there are no satellite
# resource assemblies to copy.

set -e

cd "$(dirname "$0")"
export PATH

# download submodule if needed, optionally move it to a requested tag
if [[ ! -d ArchiSteamFarm/ArchiSteamFarm ]]; then
	git submodule update --init
fi

if [[ $# -gt 1 ]]; then
	echo "Too many arguments. Exiting."
	exit 1
elif [[ $# -eq 1 ]]; then
	## update submodule to required tag as specified in '$1'
	git submodule foreach "git fetch origin; git checkout $1;"
else
	## otherwise keep the submodule as-is (the pinned version this plugin is built against)
	:
fi

## print what version we are building for
git submodule foreach "git describe --tags;"

if [[ -d ./out ]]; then
	rm -rf ./out
fi

## release generic version
dotnet publish AutoSeller -c "Release" -f net10.0 -o "out/generic" "/p:LinkDuringPublish=false"
mkdir -p ./out/AutoSeller
cp ./out/generic/AutoSeller.dll ./out/AutoSeller
## future-proof: copy any satellite resource assemblies if they ever exist
(
	cd ./out/generic
	cp --parents ./*/AutoSeller.resources.dll ../AutoSeller 2>/dev/null || :
)

7z a -tzip -mx7 ./out/AutoSeller.zip ./out/AutoSeller
rm -rf ./out/AutoSeller

echo "Done. Artifact: out/AutoSeller.zip"

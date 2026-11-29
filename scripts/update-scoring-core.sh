#!/usr/bin/env bash
# Moves tsx to a released version of the shared scoring core (stocks-scoring-core; Shared Scoring LLD 12, task T2).
#   scripts/update-scoring-core.sh vX.Y.Z
# Downloads the three InnoAndLogic.Scoring.* packages from the GitHub release into src/packages/ (only the .nupkg
# files are committed; symbols stay on the release), removes the older ones, sets the three PackageVersion entries
# in src/Directory.Packages.props and restores. Nothing is changed unless all three entries exist and every package
# downloads.
set -euo pipefail

if [ "$#" -ne 1 ]; then
    echo "usage: $0 vX.Y.Z" >&2
    exit 2
fi
tag="$1"
if ! [[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "the version must look like v1.2.3, not '$tag'" >&2
    exit 2
fi
version="${tag#v}"

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
packages="$repo_root/src/packages"
props="$repo_root/src/Directory.Packages.props"
ids=(InnoAndLogic.Scoring.Rules InnoAndLogic.Scoring.Data InnoAndLogic.Scoring.TestCases)
base_url="https://github.com/aaronlovi/stocks-scoring-core/releases/download/$tag"

version_pattern() { echo "<PackageVersion Include=\"$1\" Version=\"[^\"]*\" />"; }

# Checked first, so a missing entry changes nothing.
for id in "${ids[@]}"; do
    if ! grep -q "$(version_pattern "$id")" "$props"; then
        echo "no PackageVersion entry for $id in $props" >&2
        exit 1
    fi
done

download=$(mktemp -d)
trap 'rm -rf "$download"' EXIT
for id in "${ids[@]}"; do
    file="$id.$version.nupkg"
    echo "Downloading $file"
    curl -fsSL -o "$download/$file" "$base_url/$file"
done

mkdir -p "$packages"
for id in "${ids[@]}"; do
    rm -f "$packages/$id".*.nupkg "$packages/$id".*.snupkg
    mv "$download/$id.$version.nupkg" "$packages/"
done

for id in "${ids[@]}"; do
    sed -i "s|$(version_pattern "$id")|<PackageVersion Include=\"$id\" Version=\"$version\" />|" "$props"
done

dotnet restore "$repo_root/src/tsx-aggregator.sln"

echo
echo "tsx now uses stocks-scoring-core $version:"
ls -1 "$packages"
echo "Next: dotnet build and dotnet test in src/, the footprint check if the rules changed (LLD 11.4),"
echo "then commit src/packages/, src/Directory.Packages.props and any code changes together."

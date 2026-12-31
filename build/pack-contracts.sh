#!/usr/bin/env bash
# Packs the two projects a plugin builds against and drops them in the local feed.
#
# The feed is a plain folder of .nupkg files, registered once as a NuGet source (see AGENTS.md).
# A plugin then takes a PackageReference instead of a ProjectReference into a sibling checkout,
# which is what let the plugin repo break every time this one changed branch.
#
# Re-packing the same version is the normal case while contracts are moving, and NuGet will not
# notice it on its own: a version it has already extracted into the global packages folder is
# never re-read. So the matching cache entries go first — without that, a plugin builds against
# whatever it restored the first time and the errors make no sense.
#
# A version nuget.org already lists is never packed: a second, different copy of it would be taken
# or not depending on source order. Bump <ContractsVersion> in Directory.Build.props instead.
# --offline (or KHOST_PACK_OFFLINE=1) skips that check, for a machine with no network.
set -euo pipefail

offline="${KHOST_PACK_OFFLINE:-}"
for arg in "$@"; do
    case "$arg" in
        --offline) offline=1 ;;
        -h|--help) sed -n '2,15p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "Unknown argument: $arg (only --offline is accepted)" >&2; exit 2 ;;
    esac
done

FEED="${KHOST_LOCAL_FEED:-$HOME/.nuget/khost-local}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

VERSION="$(sed -n 's/.*<ContractsVersion>\(.*\)<\/ContractsVersion>.*/\1/p' "$ROOT/Directory.Build.props" | tr -d '\r')"
if [ -z "$VERSION" ]; then
    echo "Could not read ContractsVersion from Directory.Build.props" >&2
    exit 1
fi

PACKAGES=(KHost.Abstractions KHost.Common)

# Refuse a version nuget.org lists. The flat-container index answers 404 for an id never pushed.
if [ -z "$offline" ]; then
    for package in "${PACKAGES[@]}"; do
        lower="$(echo "$package" | tr '[:upper:]' '[:lower:]')"
        reply="$(curl -sS --max-time 20 -w '\n%{http_code}' \
            "https://api.nuget.org/v3-flatcontainer/$lower/index.json" || true)"
        reply="$(printf '%s' "$reply" | tr -d '\r')"
        status="${reply##*$'\n'}"
        body="${reply%$'\n'*}"
        case "$status" in
            200)
                if printf '%s' "$body" | tr -d ' \n\t' | grep -qiF "\"$VERSION\""; then
                    echo "$package $VERSION is already on nuget.org, and a published version is never replaced." >&2
                    echo "Packing it here would make a second, different $VERSION. Bump <ContractsVersion> in Directory.Build.props" >&2
                    echo "(a minor for an addition, see AGENTS.md), or pass --offline to pack this version anyway." >&2
                    exit 1
                fi
                ;;
            404) ;; # never pushed
            *)
                echo "Could not ask nuget.org whether $package $VERSION is published (HTTP '$status')." >&2
                echo "Pass --offline (or set KHOST_PACK_OFFLINE=1) to pack without that check." >&2
                exit 1
                ;;
        esac
    done
else
    echo "Offline: not checking nuget.org for $VERSION." >&2
fi

mkdir -p "$FEED"

for package in "${PACKAGES[@]}"; do
    lower="$(echo "$package" | tr '[:upper:]' '[:lower:]')"
    rm -rf "${NUGET_PACKAGES:-$HOME/.nuget/packages}/$lower/$VERSION"
    rm -f "$FEED/$package.$VERSION.nupkg"

    dotnet pack "$ROOT/src/$package/$package.csproj" \
        --configuration Release \
        --output "$FEED" \
        -p:ContinuousIntegrationBuild=true
done

echo
echo "Packed $VERSION into $FEED:"
ls -1 "$FEED" | sed 's/^/  /'

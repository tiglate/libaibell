#!/usr/bin/env bash

set -euo pipefail

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
solution="$repo_root/libaibell.slnx"
configuration="${CONFIGURATION:-Debug}"
action="${1:-}"

usage() {
    echo "Usage: ./make.sh {build|test|coverage|format|clean|docs} [arguments]"
    echo "Set CONFIGURATION=Release to override the default Debug configuration."
    echo "coverage measures the codecs on Linux x64 with CONFIGURATION=Debug and checks tests/coverage-baseline.json."
    echo "docs builds the documentation site into docs/_site with docfx; add --serve to browse it on http://localhost:8080."
}

case "$action" in
    build)
        shift
        dotnet build "$solution" --configuration "$configuration" --maxcpucount:1 "$@"
        ;;
    test)
        shift
        dotnet test "$solution" --configuration "$configuration" --maxcpucount:1 "$@"
        ;;
    coverage)
        shift
        if [[ "$(uname -s)" != "Linux" || "$(uname -m)" != "x86_64" || "$configuration" != "Debug" ]]; then
            echo "The coverage baseline uses Linux x64 and CONFIGURATION=Debug." >&2
            exit 2
        fi
        cd "$repo_root"
        dotnet tool restore
        dotnet build "$solution" --configuration Debug --maxcpucount:1 "$@"
        env DOTNET_COVERAGE_TELEMETRY_OPTOUT=1 \
            dotnet tool run dotnet-coverage -- collect --settings tests/coverage.settings.xml \
            --output-format cobertura --output artifacts/coverage/codecs.cobertura.xml --nologo \
            "$repo_root/make.sh" test --no-build --no-restore
        dotnet run --project tools/CoverageGate --configuration Debug -- artifacts/coverage/codecs.cobertura.xml
        ;;
    format)
        shift
        dotnet format whitespace "$solution" "$@"
        ;;
    clean)
        shift
        dotnet clean "$solution" --configuration "$configuration" --maxcpucount:1 "$@"
        artifacts_dir="$repo_root/artifacts"
        case "$artifacts_dir" in
            "$repo_root/artifacts") rm -rf -- "$artifacts_dir" ;;
            *) echo "Refusing to clean unexpected path: $artifacts_dir" >&2; exit 1 ;;
        esac
        ;;
    docs)
        shift
        cd "$repo_root"
        dotnet tool restore
        dotnet tool run docfx -- docs/docfx.json "$@"
        ;;
    *)
        usage
        exit 2
        ;;
esac

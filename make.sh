#!/usr/bin/env bash

set -euo pipefail

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
solution="$repo_root/libaibell.slnx"
configuration="${CONFIGURATION:-Debug}"
action="${1:-}"

usage() {
    echo "Usage: ./make.sh {build|test|format|clean} [arguments]"
    echo "Set CONFIGURATION=Release to override the default Debug configuration."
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
    *)
        usage
        exit 2
        ;;
esac

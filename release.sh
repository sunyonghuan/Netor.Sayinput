#!/usr/bin/env sh
# Netor.Sayinput 发布入口，真实实现在 scripts/release.ps1
set -e
DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
exec pwsh -NoProfile -File "$DIR/scripts/release.ps1" "$@"

#!/bin/bash
# The mod starts this by itself when the game runs in CrossOver. It runs the voice program directly on macOS.
# Usage: run-mac.sh <port> <token> <models> <checker or -> <threads> <python> [--hello]
here="$(cd "$(dirname "$0")" && pwd)"
checker=()
[ "$4" != "-" ] && checker=(--checker "$4")
# A clean environment: CrossOver's own library settings must not reach Python. The token goes in by file
# descriptor, so it does not appear in the list of running programs for longer than this script lives.
exec env -i HOME="$HOME" PATH="/usr/bin:/bin" LANG="en_US.UTF-8" \
    "$6" -I "$here/worker.py" --models "$3" "${checker[@]}" \
    --threads "$5" --device cpu --rest 1 --connect "$1" ${7:+"$7"} <<< "$2" > /dev/null 2> "$here/mac.log"

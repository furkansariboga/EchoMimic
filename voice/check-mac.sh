#!/bin/bash
# Tries the voice program on a Mac without the game: learns the Mac's own reading voice, makes two lines and plays them.
# Usage, in the Mac's own Terminal: bash "<mod folder>/voice/check-mac.sh"
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
shared=("${here%%/drive_c/*}"/drive_c/users/*/AppData/Local/EchoMimic)
python=("${shared[0]}"/runtime-mac-*/bin/python3.12)
if [ ! -x "${python[0]}" ] || [ ! -d "${shared[0]}/models/chatterbox-v3" ]; then
    echo "The voice program is not set up yet. Host a game once and wait until the line in the corner says that the voices are ready." >&2
    exit 1
fi
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
say -o "$work/voice.wav" --data-format=LEI16@24000 "Hello everybody. I found a big vase in the next room, but it is too heavy for me. Can somebody come over here and help me carry it back to the truck? Please be careful, I think there is a monster behind the door."
"${python[0]}" -I "$here/check.py" "${shared[0]}/models" "$work/voice.wav" "$work"
for line in "$work"/line*.wav; do afplay "$line"; done
echo "You should have heard two short lines, one in Turkish and one in English."

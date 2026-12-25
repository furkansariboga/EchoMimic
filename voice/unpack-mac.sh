#!/bin/bash
# The mod starts this by itself the first time you host on a Mac. It unpacks the voice program that came with the mod.
# Usage: unpack-mac.sh <archive> <folder>. The folder gets its real name only when the program works. Nothing is deleted here.
archive="$1" folder="$2"
export PATH="/usr/bin:/bin"
exec > "$folder.log" 2>&1
echo "macOS $(sw_vers -productVersion), 14 or newer is needed"
# A folder of its own for every try, so that a second start of the game does not disturb the first.
part="$(mktemp -d "$(dirname "$folder")/unpacking-XXXXXX")" || { touch "$folder.failed"; exit 1; }
if tar -xzf "$archive" -C "$part"; then
    # Only a note for the log: macOS may refuse files that carry this mark.
    xattr -lr "$part" 2>/dev/null | grep -m1 quarantine
    # The first start is slow because macOS checks every new library. Do that now, not during a match.
    if env -i HOME="$HOME" PATH="$PATH" "$part/bin/python3.12" -I -c "import numpy, onnxruntime, tokenizers, faster_whisper"; then
        if [ -d "$folder" ] || mv "$part" "$folder"; then exit 0; fi
    fi
fi
touch "$folder.failed"

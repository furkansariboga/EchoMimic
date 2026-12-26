# Changelog

## 0.4.0

- The voice models run inside the game. The separate voice program (Python) is gone, nothing is unpacked, and the package is much smaller.
- Listening uses whisper.cpp with a smaller model. The download is 1.7 GB instead of 2.
- An answer goes first: while the mimic listens to a player, the making of new lines waits.
- When the Visual C++ runtime is missing on the PC, the mod says so.
- The models now run on the processor only. The optional setup for NVIDIA cards is gone.
- After an update you can delete the folders `runtime-…`, `voice-env` and `models/whisper-small` in `%LOCALAPPDATA%\EchoMimic`. They belong to older versions.

## 0.3.0

- Mimics are rarer. The first level of a run always has one (`FirstLevel`). On later levels the game draws it with the same chance as any other big monster. `LevelChance` is gone.
- The first time a mimic sees two players next to each other, it runs away. After that it also attacks when players are together.
- It comes back with the look and the voice of one of the two it ran from.
- A mimic that a player hits drops its disguise at once.
- Medium and heavy objects and weapons knock the mimic down for a moment, in disguise and as a monster. Light objects do not.
- A microphone that picks up the mimic from the loudspeakers adds nothing to a player's voice or phrases, and the mimic does not answer itself.
- Fixed: when the game took a transformed monster away, its body, movement and sound stayed behind.
- A mimic whose body hangs on an edge, such as the side of the truck's ramp, hops free instead of walking on the spot.
- Rarely (`TruckChance`, 10 %) a disguised mimic waits at the truck at the end of a level.
- A dead mimic leaves two orbs: that of a medium monster and that of a small one, instead of one big one.
- New settings `SpawnRate` and `MonsterDamage`. The host's values count for the whole room.

## 0.2.0

- Eight new monsters: Glove, Gyre, Brood, Sump, Knell, Peel, Tallow and Nestling.
- A mimic that crouches stands up before it changes, so no part of it is missing.
- EchoMimic is published on GitHub only. The README has the steps to install it by hand.

## 0.1.1

- The monsters go on imitating after the change: they call after you, look for you and call for help in the stolen voice.
- Attacks turn and step towards their target. Walking around a monster no longer saves you, running does.
- More natural Turkish and English voices: Chatterbox Multilingual version 3.
- No more glowing red eyes on the face of the copied player.
- Lure and Choir: the feet no longer slide while they walk.
- Mod managers could not install the package: the voice program is now one file, and the game unpacks it the first time you host.
- The licence is now the GNU GPL, version 3 or later.
- One package for Windows and Mac. A Mac that hosts sets up the voices by itself, too.
- The speech models are also downloaded when you play alone.

## 0.1.0

- First release: the disguised teammate, copied voices in English and Turkish, answers, and five monsters (Harrow, Stilts, Snapjaw, Lure, Choir).

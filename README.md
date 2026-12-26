# EchoMimic

A mod for R.E.P.O. A new enemy walks around as one of your teammates: same colours, cosmetics, flashlight and name. It talks in that player's voice.
It understands simple questions, carries things, and lures one player away from the others.
Then the teammate opens up into one of several monsters and hunts you.

![Choir, a heap of everyone it has copied](https://raw.githubusercontent.com/furkansariboga/EchoMimic/main/media/choir.jpg)

[Watch the trailer](https://github.com/furkansariboga/EchoMimic/releases/latest/download/EchoMimic-trailer.mp4) (75 seconds, recorded in the game with the first five monsters; the voices are copies of speakers from the FLEURS data set, Google, CC BY 4.0)

**Status: early version (0.3.0).** It was tested on one computer in the real game, with stand-in players and recorded voices.
Not tested yet: a match between several computers, a live microphone, and a Mac. Please report what goes wrong.

## The monsters

Each mimic becomes one of these by chance. All thirteen are original work.

| Monster | What it does |
|---|---|
| **Harrow** | Opens up into a gunner and fires bursts from 3 to 10 metres. |
| **Stilts** | Rises on long legs and stabs from above. |
| **Snapjaw** | Splits into one large mouth and bites. |
| **Lure** | Climbs out of the open head and keeps the empty teammate on its tail as bait. |
| **Choir** | A heap of everyone it has copied, walking on six hands. |
| **Glove** | The teammate was a finger puppet. A huge hand walks on its fingertips below it. |
| **Gyre** | The spine grows into a wheel that rolls around the teammate's head. |
| **Brood** | A hollow shell, carried by small creatures that rebuild the teammate wrongly. |
| **Sump** | The teammate leaks and sinks, and something without legs stands up out of the pool. |
| **Knell** | A bell of bone and skin on three thin legs. The teammate hangs inside and is the clapper. |
| **Peel** | The smile goes all the way round and down, until the body is one long spring. |
| **Tallow** | Burns down like a candle, very slowly, and still talks. |
| **Nestling** | Opens like a nesting doll. There is one more inside, and one more. |

![Harrow stands up in front of a player](https://raw.githubusercontent.com/furkansariboga/EchoMimic/main/media/harrow.jpg)

![Knell, a bell with the teammate inside](https://raw.githubusercontent.com/furkansariboga/EchoMimic/main/media/knell.jpg)

![Tallow, burnt down like a candle](https://raw.githubusercontent.com/furkansariboga/EchoMimic/main/media/tallow.jpg)

![Gyre, a wheel around the teammate's head](https://raw.githubusercontent.com/furkansariboga/EchoMimic/main/media/gyre.jpg)

![Nestling, one inside the other](https://raw.githubusercontent.com/furkansariboga/EchoMimic/main/media/nestling.jpg)

![Lure climbs out of a teammate, rendered outside the game](https://raw.githubusercontent.com/furkansariboga/EchoMimic/main/media/lure.jpg)

## How it works

- **Body.** When the game starts, the mod builds the mimic's body from one of the game's own enemies as it is installed on your PC:
  collider, health, stun and path finding. Its look, sounds and behaviour are taken out. No game files are included here.
- **Disguise.** Until it changes, every PC shows a copy of a player in its place.
- **Whose look.** It copies a player who is far away or dead. If that player comes close, it walks off and takes another
  look when nobody can see it.
- **Groups.** The first time a mimic sees two players next to each other, it runs away. After that it comes back and no longer minds the others:
  it also attacks when you are together. It comes back with the look and the voice of one of the two it ran from.
- **Finding out.** Hit somebody you do not trust with a weapon, a shot or a thrown object. A mimic drops its disguise at once, without the usual warning.
  Something of medium or heavy weight also knocks it down for a moment, in disguise and as a monster.
  What a hit does to a real friend is up to the game: the mod does not change it.
- **At the truck.** Rarely (`TruckChance`, 10 %) a disguised mimic waits at the truck when everything is collected, as if it wanted to go home, too.
- **Orbs.** A dead mimic was a monster and a robot, so it leaves two of the game's orbs: that of a medium monster and that of a small one.
- **Acting.** While disguised it keeps a player company, carries light valuables, jumps, rarely crouches, now and then crawls under a table, hides from monsters and
  switches its flashlight. It asks one player to come along, waits for them, or goes ahead and calls. It transforms
  after 20 seconds next to a player (`TransformAfter`), or sooner when somebody comes alone to its call for help. These are fixed rules, with no language model.
- **Voice.** Each player's game sends the host a sample of about 10 seconds of that player's own speech, and later a
  better one made of the cleanest phrases of the first 45 seconds. The host runs a small voice model with no internet
  connection and prepares written lines in that voice. A speech recognizer checks every line, and an unclear one is replaced by another line for the same situation.
  When the graphics card has no free memory at first, the host looks again every minute.
  With an NVIDIA card that has 1.4 GB of free memory the slowest part runs on the card, otherwise everything runs on the CPU.
- **Real phrases.** Now and then a short phrase or a laugh from the match is kept with the situation it was said in, and
  the mimic repeats it later in a similar moment. Unclear phrases and phrases about mimics or robots are dropped.
- **Language.** The host recognizes the language each player speaks. The mimic talks to every player in their own language,
  Turkish or English, in the copied voice.
- **Calling unseen.** Now and then it hides behind a wall or a door, or beyond the fog, with its light off, and calls in the
  copied voice. If somebody sees it, it slips further away. It attacks when one player comes to the voice alone,
  or anybody after it has run from a group once.
- **Wrong way.** When two players are far apart, it tells each of them, in the other one's voice, to meet somewhere the
  other one is not: at the truck, or in the farthest room.
- **Joining in.** When players near it talk to each other, it drops a short remark now and then and leaves their questions
  alone, unless the speaker looks at it. When somebody laughs, it laughs too, or says the joke was good if it has no real laugh
  of the copied player.
- **Last words.** Before it transforms it stands still for about five to eight seconds while its voice sinks and crackles.
  That is the time to run.
- **Monsters.** Each mimic becomes one of the forms in the `forms` folder by chance (`OnlyForm` picks one). It hunts whom it sees, also somebody who hides
  under a table after it has seen them. Its attacks follow somebody who walks; run at once and you get away. When it finds nobody for a while, it leaves and comes back later as a teammate.
- **Still your friend's voice.** The monster has nothing to hide any more, so it talks even more: it calls after whoever it chases ("Don't run, it's me!"),
  and while nobody is in sight it calls for help to draw somebody near. Its voice is a little wrong, but not always.
- **Answers.** When a player near the mimic stops talking, the speech recognizer writes down what they said. Patterns in the
  line files find the subject ("where are you", "wait", "are you real"), and the mimic picks a written answer for it.
  It also does what it is asked: come, wait, jump, crouch, light off. The written lines contain no names. The mimic does not talk over people nearby, and does not repeat a line within five minutes (answers: one minute).
- **What it says.** Lines are grouped by situation in `lines/tr.json` and `lines/en.json`: greeting, following, alone,
  calling, misleading, joining in, monster nearby, scared, hurt, carrying loot, something broke, being stared at, low health, answering, about to transform,
  and as a monster: chasing, searching, attacking, calling for help.
  You can edit the files.

## Install

EchoMimic is published here on GitHub only. **You want the easy way?** Take [BorrowMimic](https://thunderstore.io/c/repo/p/asilfurkan/BorrowMimic/) from Thunderstore:
the same monsters and the same fake teammate, but it repeats what your friends really said instead of copying their voices. It installs with one click and downloads nothing.
Use one of the two mods, not both.

**Everybody in the room** needs EchoMimic, in the same version.

With a mod manager (r2modman or Thunderstore Mod Manager):

1. Choose the game R.E.P.O. and a profile. In *Online*, install **BepInExPack** (by BepInEx) and [**REPOLib**](https://thunderstore.io/c/repo/p/Zehs/REPOLib/) (by Zehs).
2. Download `asilfurkan-EchoMimic-0.3.0.zip` from the [releases page](https://github.com/furkansariboga/EchoMimic/releases/latest). Do not unpack it.
3. *Settings > Import local mod*, select the zip, then *Import local mod* again.
4. Press *Start modded*. The first time, a question in the main menu asks whether the mimic may imitate your voice.

Without a mod manager:

1. Install [BepInExPack](https://thunderstore.io/c/repo/p/BepInEx/BepInExPack/) and [REPOLib](https://thunderstore.io/c/repo/p/Zehs/REPOLib/) as their pages describe.
2. Unpack the zip. Make a folder `BepInEx/plugins/EchoMimic` in the game's folder and copy everything from the zip's `plugins` folder into it, so that
   `BepInEx/plugins/EchoMimic/EchoMimic.dll` exists.
3. Start the game.

To update, do the same with the new zip. To remove the mod, uninstall it (or delete that folder) and delete `%LOCALAPPDATA%\EchoMimic`.

**The first time you host, the mod downloads the speech models by itself: 2 GB from huggingface.co.** A small line in the corner shows
how far it is. You can play meanwhile; until it is done, the mimic only repeats short real phrases. A download that is cut off goes on by itself.
Players who only join download nothing. The models are data files, checked against fixed checksums, and are kept in `%LOCALAPPDATA%\EchoMimic`.
Every program the mod runs is inside the package: the two `runtime-…` files hold the voice program (Python and its libraries) for Windows and for Macs, and the host's game unpacks the right one into the same folder. `DownloadModels = false` turns the download off.

The host needs Windows 10 or 11 (64-bit) or a Mac (see below), 3 GB of free disk space and about 2.5 GB of free memory while playing.

**NVIDIA graphics card (optional).** The voice program uses the processor. To let the card help, download `EchoMimic-full-0.3.0.zip` from the
[releases page](https://github.com/furkansariboga/EchoMimic/releases/latest), unpack it and double-click `voice/Set up voice.cmd`. It installs its own copy into
`%LOCALAPPDATA%\EchoMimic` (about 4 GB), which the mod then prefers. Delete that folder to remove it.

Settings are in `BepInEx/config/asilfurkan.EchoMimic.cfg`. The host's values count for the whole room. The most important ones:

| Setting | Default | What it does |
|---|---|---|
| `FirstLevel` | on | The first level of a run always has a mimic. |
| `SpawnRate` | 100 % | How often a mimic comes otherwise, compared with any other big monster. It does not matter which of the thirteen it will become. |
| `TruckChance` | 10 % | How often a disguised mimic waits at the truck at the end of a level. |
| `MonsterDamage` | 100 % | Damage of the monster to players. |
| `Health` | 350 | Health of the mimic. |
| `TransformAfter` | 20 s | How long it stays next to players in disguise before it transforms. |

`ShareMyVoice` and `VoiceVolume` are not shared: each player has their own.

## Mac (Apple silicon, CrossOver)

A Mac can join and host. Needs CrossOver 26 and, to host, macOS 14 or newer.

1. Install EchoMimic with r2modman inside the CrossOver bottle, with the steps for Windows above. It is the same zip.
2. In CrossOver select the bottle, open *Wine Configuration*, tab *Libraries*, type `winhttp`, press *Add*, then *Apply*. Without this the game starts without any mods.
3. *System Settings > Privacy & Security > Microphone*: allow CrossOver.
4. Start the game. The first time you host, it sets up the voices by itself, as on Windows.

When hosting does not work, look at `BepInEx/LogOutput.log` and `voice/mac.log`. To try the voices without the game, type `bash ` in the Mac's Terminal,
drag `voice/check-mac.sh` from the folder of the installed mod into the window and press Enter. It speaks two lines and ends with `PASSED`.
The voice program runs on macOS itself, uses only the processor and rests between lines so a MacBook Air stays cooler.

The Mac part has not been tried on a real Mac yet.

## Privacy

Your voice is personal. Tell the people you play with that this mod imitates them.

- Only your own microphone is used, and only while the game itself would transmit it.
- A voice sample, short phrases you say during the match, what you say close to a mimic (up to 5 seconds at a time), and lines in your copied voice are sent to your room.
- They stay in memory. They are not written to disk. Everybody drops your voice when you leave the room or turn sharing off.
- They travel through the game's own network connection, and nowhere else.
- Before you have answered the question in the main menu, your microphone is not used. `ShareMyVoice = false` keeps your voice out, also in the middle of a match.
- Players who join later receive the lines that were made before.
- The copied lines carry no audio watermark. Do not use this to deceive people outside the game.

## Build

    dotnet build src -c Release -o dist/build -p:RepoLibDll=<path to REPOLib.dll>

Needs the .NET 8 SDK. Set `REPO_GAME_DIR` if the game is not in the default Steam folder.

## Credits and licences

EchoMimic is free software under the [GNU GPL, version 3](https://github.com/furkansariboga/EchoMimic/blob/main/LICENSE) or later, with a permission to use it together with the game
([additional terms](https://github.com/furkansariboga/EchoMimic/blob/main/ADDITIONAL-TERMS.md)). You may read, change and share it. Whoever shares a changed version must publish its source under the
same licence, keep the author's name and use another name for it.

This repository contains no game files, no files from other mods and no recordings.

- The monsters in `forms` (models, movements, textures and sounds) are original work, generated by our own scripts.
- [Chatterbox Multilingual](https://github.com/resemble-ai/chatterbox) by Resemble AI (MIT), version 3, ONNX version by [Masterx](https://huggingface.co/Masterx/chatterbox-multilingual-v3-ONNX).
- The disguise is made at run time from the game that is installed on your PC.
- [faster-whisper](https://github.com/SYSTRAN/faster-whisper) (MIT) with OpenAI's Whisper small model.
- What the voice program contains is listed in [voice/licences](https://github.com/furkansariboga/EchoMimic/tree/main/voice/licences).
- The code, models, textures and sounds were made with the help of AI tools.
- REPOLib by Zehs, BepInEx, HarmonyX.

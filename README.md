# NSF2NES

Converts NSF music files into self-booting NES ROMs with a simple on-screen player
(title/artist/copyright, track number, timer, play/stop).

The C# converter parses the NSF, picks a target mapper, generates `ca65` sources and
a linker config, and builds the `.nes` with `cc65`. The player itself is 6502 assembly
in `nes_player/`.

## Usage

```
nsf2nes "Mega Man 3.nsf" [more.nsf ...]      # output next to input (drag-and-drop works)
nsf2nes "Mega Man 3.nsf" -o output.nes
nsf2nes <input folder> <output folder>
nsf2nes "Mega Man 3.nsf" --image logo.png    # optional 128x128 menu artwork
```

From source: `dotnet run --project nsf_converter/NSF2NES.Cli -- <args>`.

Controls: Left/Right — previous/next track, Start — play/stop.

## Setup

Download the cc65 Windows snapshot (https://sourceforge.net/projects/cc65/files/) and
extract it so that `cc65/bin/ca65.exe` sits at the repo root. The folder is gitignored.

## Supported mappers

| Expansion chip    | Target mapper | Status            |
|-------------------|---------------|-------------------|
| None (2A03)       | 31            | ✅ dynamic bankswitch |
| Sunsoft 5B        | 69 (FME-7)    | ✅ static bankswitch, no `--image` |
| VRC6 / VRC7 / MMC5 / N163 | 24 / 85 / 5 / 19 | not implemented |
| FDS               | —             | out of scope      |

## Layout

```
nes_player/      6502 player: core/ (shared), mappers/ (per-mapper HAL), res/ (font, image)
nsf_converter/   .NET solution: Core, Cli, Gui, Png2Chr, tests
docs/            algorithm notes
NSF/             local test NSFs (gitignored)
cc65/            toolchain (gitignored)
```

Generated files (`song.inc`, `mapper*.cfg`, `res/image.*`) are build artifacts and
gitignored. Design details live in code comments.

## Known limitations

- Track switching on *Monster in my Pocket* is still unreliable.
- Mapper 31: a song that rewrites bank register 7 during Play won't work (the player lives there).
- Mapper 69: NSFs with Init/Play in `$E000-$FFFF` are rejected.
- Expansion-chip ROMs on real hardware need a cart with that chip (EverDrive, PowerPak).
- NSFe metadata (per-track titles, playlists) is ignored.

## Roadmap

- On-screen track list.
- Remaining expansion-chip mappers, dynamic bankswitch on them.
- NSFe metadata, audio visualizer.

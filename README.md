# NSF2NES

Converts NSF music files into self-booting NES ROMs with a simple on-screen player
(title/artist/copyright, per-track titles, track number, timer, play/stop).

The C# converter parses the NSF, picks a target mapper, generates `ca65` sources and
a linker config, and builds the `.nes` with `cc65`. The player itself is 6502 assembly
in `nes_player/`.

## Motivation

The stock firmware of the original EverDrive N8 cartridge can't play NSF files.
This project turns them into regular `.nes` ROMs, so you can listen to NSF music on
that older hardware.

## Download

Get the Windows zip from [Releases](https://github.com/nikita600/NSF2NES/releases)
(`win-x64`; `win-x86` only for 32-bit Windows) and extract it to a writable folder.
Nothing else to install. Run `nsf2nes.exe`.

## Usage

`nsf2nes.exe` without arguments opens the window: one NSF at a time, with live image
and player-screen previews, an optional font atlas, editable title/artist/copyright and per-track titles.

With arguments it works as a command-line tool:

```
nsf2nes "song.nsf" [more.nsf ...]      # output next to input (drag-and-drop works)
nsf2nes "song.nsf" -o output.nes
nsf2nes <input folder> <output folder>
nsf2nes "song.nsf" --image logo.png    # 128x128 menu artwork (default: a cartridge, see --cover)
nsf2nes "song.nsf" --cover famicom     # default artwork without --image: nes | famicom | dendy
nsf2nes "song.nsf" --image logo.png --image-gray   # grayscale artwork, keeps more detail
nsf2nes "song.nsf" --image logo.png --image-tint 1 # same detail in a ramp of the dominant hue (2-3: more hues)
nsf2nes "song.nsf" --image logo.png --image-dither fs --image-dither-strength 0.8
                                       # dither: none | fs | ordered (default ordered with --image-gray)
nsf2nes "song.nsf" --track-titles titles.txt  # text file, line N = title of track N
nsf2nes "song.nsf" --font font.png     # custom player font from a PNG atlas
nsf2nes "song.nsf" --ram-base 0600 --zp-base F0  # player RAM / zero-page address, hex (default: auto)
```

A font atlas is a 145x37 PNG (or an integer upscale): a 1px red grid with 16x4 cells
of 8x8 pixels, characters from space to `_` in ASCII order, white on opaque black.
Keep the space cell empty. Start from
[nes_player/res/font_atlas.png](nes_player/res/font_atlas.png), the built-in font.

The player keeps its state in a RAM block and 4 zero-page bytes. By default the
converter traces every track and picks RAM the song doesn't use (the stack page
bottom if $0200-$07FF is all taken). Set the addresses by hand (CLI flags or the
GUI's "Player RAM"/"Zero page" fields) if the trace misses some of the song's RAM;
overlaps the trace does see are reported as warnings.

Interactive terminals don't wait for the app to finish; use `start /wait nsf2nes ...`
in cmd or `nsf2nes ... | Out-Host` in PowerShell. Batch files wait as usual.

## Controls

| Button | Action                                 |
|--------|----------------------------------------|
| Left   | Previous track                         |
| Right  | Next track                             |
| Start  | Play / stop                            |
| Select | Oscilloscope screen (Mapper 31 only)   |

## Building

Download the cc65 Windows snapshot (https://sourceforge.net/projects/cc65/files/) and
extract it so that `cc65/bin/ca65.exe` sits at the repo root. The folder is gitignored.

Run from source:

```
dotnet run --project nsf_converter/NSF2NES.Gui             # window
dotnet run --project nsf_converter/NSF2NES.Gui -- <args>   # command line
```

Make the x64 and x86 release zips in `publish/`. The x86 one also needs the 32-bit
snapshot (`cc65-snapshot-win32.zip`) extracted so that `cc65-x86/bin/ca65.exe` exists:

```
.\release.bat 1.0.0
```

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
nsf_converter/   .NET solution: Core, Cli (library), Gui (the app), Png2Chr, tests
docs/            algorithm notes
NSF/             local test NSFs (gitignored)
cc65/            toolchain (gitignored)
```

Generated files (`song.inc`, `mapper*.cfg`, `res/image.*`) are build artifacts and
gitignored. Design details live in code comments.

## Known limitations

- Track switching is still unreliable on some NSFs.
- Automatic RAM placement only knows RAM the 3-minute-per-track trace touched.
- Mapper 31: a song that rewrites bank register 7 during Play won't work (the player lives there).
- Mapper 69: NSFs with Init/Play in `$E000-$FFFF` are rejected.
- Expansion-chip ROMs on real hardware need a cart with that chip (EverDrive, PowerPak).
- Track titles: up to 31 ASCII characters each, 4KB in total; NSFe metadata (titles, playlists) is not imported.
- The oscilloscope draws stylized waveforms from APU register writes, which the converter
  captures by patching the NSF's code. Envelope volume decay, length counters and DMC
  sample content are not tracked. If the code can't be patched safely, Select does nothing.

## Roadmap

- On-screen track list.
- Remaining expansion-chip mappers, dynamic bankswitch on them.
- NSFe metadata.
- Oscilloscope for expansion-chip channels.

## License

[MIT](LICENSE). Music from NSF files, including music embedded in generated ROMs,
belongs to its respective owners.

# NSF2NES

Convert NSF / NSFe music files into standalone, self-booting NES ROMs — a playable
"jukebox" cartridge with an on-screen track list, not just a raw memory dump.

The tool ports the original NSF sound driver code and data onto a real NES memory
map and wraps it with a small on-cartridge player written in 6502 assembly: track
selection, title/artist/copyright display, and playback control via the controller.

## How it works

Conversion has two halves:

1. **NSF2NES (C#)** — parses the NSF/NSFe file, decides which physical mapper the
   target ROM needs (based on the expansion-audio chip flags and bankswitch table
   in the NSF header), generates a `ca65` assembly file that embeds the NSF binary
   blob and its metadata, and invokes the `cc65` toolchain (`ca65` + `ld65`) to
   assemble and link the final `.nes` image.
2. **Player (ca65 / 6502 assembly)** — a small shared driver (NMI-driven playback
   loop, controller input, menu/UI, font rendering) plus a per-mapper hardware
   abstraction layer (HAL) that knows how to program that specific mapper's bank
   registers.

The C# side never hand-assembles machine code itself — it only generates `.s`
sources and data tables, then lets `ca65`/`ld65` do the real assembling and linking.
This keeps the address/bank layout entirely under the assembler's control instead
of being hardcoded on the C# side.

## Target mapper selection

The NSF format's bankswitching convention (writes to `$5FF8`–`$5FFF`) is a
*software* convention defined by the NSF spec, not real NES hardware. It happens
to be exactly what iNES **Mapper 31** implements in hardware/emulators, which is
why plain NSFs (2A03-only, no expansion audio) map onto it with zero translation.

Expansion-audio chips use their own, unrelated bankswitch register schemes, so
each NSF is converted to a ROM using the mapper that matches its expansion chip:

| Expansion chip     | NSF header bit | Target mapper      | Runtime bankswitch (V1) |
|---------------------|:--------------:|---------------------|--------------------------|
| None (2A03 only)    | –              | 31 (NSF)            | Full for registers 0-6\* — native `$5FF8`-`$5FFF` |
| Konami VRC6         | 0              | 24 (VRC6a)          | Static (Init-time) only |
| Konami VRC7         | 1              | 85 (VRC7)           | Static (Init-time) only |
| Nintendo MMC5       | 3              | 5 (MMC5)            | Static (Init-time) only |
| Namco 163           | 4              | 19 (N163)           | Static (Init-time) only |
| Sunsoft 5B          | 5              | 69 (FME-7 / S5B)    | Static (Init-time) only |
| FDS (Disk System)   | 2              | — (out of scope)    | Not supported            |

"Static" means the driver reproduces the bank layout the NSF header specifies for
Init time, which covers the large majority of real-world NSFs. Tracks that call
their *own* bankswitch code again during playback (uncommon outside large,
multi-song disks) are not guaranteed to play correctly yet on expansion-chip
targets — see [Known limitations](#known-limitations).

\* Register 7 is the one exception even on Mapper 31: it's permanently
reserved for the player's own code (see "Mapper 31: driver code must live at
$F000" below), so a track that dynamically rewrites *that specific* register
during playback would evict the player and crash. Registers 0-6 have no such
restriction.

### Mapper 31: driver code must live at $F000

On power-on, Mapper 31 only guarantees one of its eight 4KB slots: $F000-$FFFF
is wired to the last PRG bank before any code runs. The other seven slots
($8000-$EFFF) are undefined hardware state until something writes their
bank-select registers ($5FF8-$5FFE) — see `mappers/mapper31.s`.

That means our own reset/NMI/IRQ handlers cannot simply follow the NSF data in
the linker output: if the CPU vectors point into a slot that hasn't been
explicitly banked yet, RESET fetches a valid pointer (the vector table is
itself in the guaranteed $F000 slot) but lands on whatever garbage happens to
be mapped into the target slot — the CPU appears to boot but never executes
our code. `mappers/mapper31.cfg` pins the `CODE` segment to start at `$F000`
for exactly this reason, capping the NSF data segment at 28KB ($8000-$EFFF)
until real per-song bankswitching exists.

This means register 7 ($5FFF, slot $F000-$FFFF) is *always* the player's own
page — `SongIncGenerator` overrides it unconditionally, discarding whatever
value the NSF's own header specifies for that slot (verified against a real
NSF that does use bankswitching, *Mission Impossible*, whose header asks for
page 0 there). This is safe as long as the song's ripped code never actually
reads meaningful data from $F000-$FFFF; V1 has no way to detect if it does.

Bank numbering for bankswitched NSFs counts 4096-byte pages from the start of
a *padded* data blob, not from the file's first real byte: `SongIncGenerator`
prepends `LoadAddress AND $0FFF` zero bytes before the `.incbin`, per the NSF
spec, so bank boundaries land where the header's table expects them to. This
matters even when there's no bankswitching, since it's what makes an
arbitrary (non-$8000) `LoadAddress` work at all.

## Repository layout

```
/nes_player               ca65 player sources
  /core                   shared driver: entry point, NMI player loop, input, menu UI, font
  /mappers                one HAL module (+ linker config) per target mapper (31, 24, 85, 5, 19, 69)
  /res                    UI/font tileset (CHR data)
  build.ps1               dev-time sanity build of the Mapper 31 scaffold
/nsf_converter             .NET solution
  /NSF2NES.Core            NSF/NSFe parsing, mapper selection, .s generation, cc65 invocation
  /NSF2NES.Cli             command-line entry point
  /NSF2NES.Core.Tests
/NSF                       local NSF test assets (gitignored, see below)
/cc65                       vendored cc65 toolchain (gitignored, see below)
```

Only the Mapper 31 (plain 2A03) path works end-to-end: `nsf2nes convert`
parses the NSF header, generates `nes_player/core/song.inc`
(`NSF2NES.Core/SongIncGenerator.cs`), and invokes `ca65`/`ld65`
(`NSF2NES.Core/Mapper31RomBuilder.cs`) to produce a `.nes` that's been
verified to actually play in Mesen, including switching tracks: Start/Select
on controller 1 advance/rewind through the NSF's songs (wrapping at
`NSF_TOTAL_SONGS`) by re-calling `NSF_INIT_ADDR` — see `nmi_handler` in
`core/main.s`. There's no on-screen UI yet (rendering stays off; no track
list, title, or number is shown), so this is audio-only for now. `song.inc`
is a build artifact now — gitignored, regenerated on every conversion, not
hand-maintained. The other mapper HAL modules (`mappers/mapper24_vrc6.s`
etc.) are still empty placeholders that exist only to fix the file layout;
`MapperSelector` picks the right mapper for them, but `NSF2NES.Cli` refuses
to build for anything other than Mapper 31 so far.

## Toolchain setup

The project uses a project-local copy of `cc65` instead of a system-wide
install, so a checkout builds the same way on any machine without touching
`PATH`:

1. Download the Windows snapshot build from the cc65 SourceForge project
   page (https://sourceforge.net/projects/cc65/files/).
2. Extract it so the executables end up at `cc65/bin/ca65.exe`,
   `cc65/bin/ld65.exe`, etc. — i.e. the `cc65` folder sits next to
   `nes_player/` and `nsf_converter/` at the repository root.
3. `/cc65/` is gitignored (it's a ~75 MB prebuilt third-party toolchain, not
   project source) — every clone repeats steps 1-2 once.

`nes_player/build.ps1` looks for `cc65/bin` next to the repo first and only
falls back to `ca65`/`ld65` on `PATH` if that folder isn't there.

## Usage

```
dotnet run --project nsf_converter/NSF2NES.Cli -- convert "Mega Man 3.nsf" [-o output.nes]
```

Works today for Mapper 31 (plain 2A03) NSFs that satisfy the constraints
below. The CLI shells out to the project-local `cc65/bin` (same lookup as
`nes_player/build.ps1`) — there is no bundled/embedded assembler.

## Known limitations

- The Mapper 31 target requires the NSF's data, plus load-address padding
  (`LoadAddress AND $0FFF`, see "Mapper 31: driver code must live at $F000"),
  to fit in 28KB. This is a real constraint: one of the three sample files in
  `/NSF`, *Monster in my Pocket*, has ~40KB of data and is rejected by
  `NSF2NES.Cli` with a clear error rather than a broken ROM. Supporting
  larger PRG data needs real dynamic bankswitching (V2). The other two sample
  files — including *Mission Impossible*, which both loads at a non-$8000
  address and genuinely bankswitches — convert and play correctly.
- Dynamic (mid-playback) bankswitching is only fully supported on the plain
  2A03 / Mapper 31 target, because that is the one case where the NSF's own
  `$5FF8`-`$5FFF` convention is wired directly into real bank-select hardware.
  On expansion-chip mappers, only the Init-time bank layout is reproduced;
  NSFs that bankswitch again during playback may misbehave. Fixing this in
  general requires patching the ripped driver's bankswitch opcodes to target
  the real mapper's registers — planned for V2.
- FDS (Famicom Disk System) audio is not supported. It is a disk-based system
  with its own BIOS, not a cartridge expansion chip, and doesn't fit the
  "patch a ROM" model the same way.
- Real NES hardware playback of expansion-chip ROMs requires a cartridge or
  flash cart that actually implements that chip (e.g. EverDrive N8/N8 Pro,
  PowerPak). Plain reproduction boards without the chip will not produce sound
  for those tracks. Emulator playback (Mesen, FCEUX, puNES) is unaffected.
- NSFe metadata (per-track titles, playlists) is not read yet; only the base
  NSF 1.0/2.0 header fields are used in V1.

## Roadmap

- **V1** — NSF 1.0/2.0 parsing ✅, mapper table above (Mapper 31 generation ✅,
  others not implemented), static bankswitch ✅, track switching (Start/Select,
  no UI) ✅, on-screen menu UI (track list, title/artist/copyright, current
  track number) — not started.
- **V2** — dynamic bankswitch translation for expansion-chip targets, larger
  PRG data / real dynamic bankswitching on Mapper 31, NSFe metadata/playlists,
  simple audio visualizer.

## Test assets

The `/NSF` directory holds NSF files used for local testing. These are ripped
game music and are not owned by this project, so they are gitignored and never
committed — see `.gitignore`.

## License

TBD.

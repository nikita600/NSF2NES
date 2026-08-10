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

| Expansion chip     | NSF header bit | Target mapper      | Runtime bankswitch |
|---------------------|:--------------:|---------------------|--------------------------|
| None (2A03 only)    | –              | 31 (NSF)            | Full, dynamic, for registers 0-6\* — native `$5FF8`-`$5FFF`, PRG-ROM sized per NSF |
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

On power-on, Mapper 31 only guarantees one of its eight 4KB slots: register 7
($5FFF, slot $F000-$FFFF) is initialized to the literal value `$FF` before
any of our own code runs — *not* "whichever bank happens to be last in this
particular ROM." $5FF8-$5FFE (slots $8000-$EFFF) are undefined hardware
state until something writes them. This is a real, load-bearing hardware
detail, not an implementation convenience: our RESET vector is fetched from
$FFFC-$FFFD, physically inside slot 7, before RESET has had a chance to run
a single instruction — so whatever bank the hardware's `$FF` default happens
to resolve to, physically, *is* what the CPU boots into. If it isn't the
player's own bank, RESET reads garbage and the CPU either locks up or starts
executing whatever bytes happen to be there (verified directly: an earlier,
un-power-of-two build of this ROM booted at `PC=$FFFF` into an illegal
opcode read from unrelated NSF data, then crashed into a stray `BRK` on the
next jump).

For `$FF` (255, all-ones in binary) to resolve to the player's own bank
specifically, the *physical bank count* has to be a power of two: for any
power-of-two bank count `N`, `255 mod N` and `255 AND (N-1)` are both
`N - 1` (255's low bits are all 1s), so the hardware's default always lands
on the last bank regardless of which of those two strategies a given
implementation (real board or emulator) actually uses internally. For any
non-power-of-two bank count, the two strategies disagree and neither is
guaranteed to land on the last bank at all. See
`Mapper31CfgGenerator.BankLayout` for this reasoning in code — it's why bank
counts round up to the next power of two, not just to a 16KB (iNES
PRG-ROM-unit) multiple.

`mappers/mapper31.cfg` is generated per NSF (`NSF2NES.Core/Mapper31CfgGenerator.cs`,
invoked from `Mapper31RomBuilder`), not hand-written, so it can size the ROM to
the NSF being converted. It defines two PRG memory areas, written to the
output file in this order: `PRG`, sized to however many 4KB banks the NSF's
(padded) data needs, holding the raw `NSFDATA` blob only; and `LAST`, always
exactly one 4KB bank anchored at the real run address `$F000`, holding `CODE`
+ `VECTORS`. Declaration order controls file order in `ld65`, so `LAST` always
lands as the literal last bytes of the ROM — i.e. the physically last bank —
regardless of how big `PRG` is. `PRG`'s declared `start` ($8000) is otherwise
fictitious/unused (`NSFDATA` exports no symbols ld65 needs to resolve an
address for), which is what lets it safely exceed the 16-bit address space;
`LAST` is the one area whose addresses are real; see the comments at the top
of the generated `.cfg` and `Mapper31CfgGenerator.BankLayout` for the bank
math (rounds up to a power of two, floored at the original 32KB scaffold
size).

This means register 7 ($5FFF, slot $F000-$FFFF) is the player's own page
*at rest* — `SongIncGenerator` bakes the ROM's actual last bank index into
`nsf_bankswitch_init`'s eighth byte, discarding whatever value the NSF's own
header specifies for that slot there. But some real NSFs keep their own
Init/Play code physically in that slot (confirmed against *Monster in my
Pocket*, whose header asks for page 9 there and whose `NSF_INIT_ADDR` itself
resolves to `$FFA1` — squarely inside it), so unconditionally squatting on
register 7 while calling into the song would jump into the player's own code
instead of the song's. `core/main.s` handles this with a small trampoline
(`call_nsf_init`/`call_nsf_play`, in a `RAMCODE` segment) that runs from RAM,
not from ROM: `call_nsf_init` swaps register 7 to `NSF_REG7_SONG` (the
header's real value, or the natural identity page for non-bankswitched NSFs)
immediately before `JSR`-ing into `NSF_INIT_ADDR`, then swaps it back to
`NSF_DRIVER_REG7` immediately after. Running this from RAM, rather than from
the `CODE` segment in slot 7 itself, is what makes the swap-back safe: RAM is
unaffected by PRG bankswitching, so the trampoline (and its `RTS` return
address) stays reachable throughout, even while slot 7 is showing the song's
page instead of the player's.

`call_nsf_init` also re-runs `mapper31_init` (mappers/mapper31.s) first,
every time - not just once at power-on. Registers 0-6 are free to drift away
from `nsf_bankswitch_init` as a track plays (that's the same native
passthrough dynamic bankswitching registers 0-6 always had), and Init is
defined to run against the header's *declared* starting layout, not whatever
the previous track's `Play` calls left behind. Skipping this reset fed a
newly-selected track's `Init` whatever stale banks the *previous* track had
drifted to, which intermittently broke playback on a track switch - how
badly depended on exactly where in the previous track's bank rotation the
switch happened to land, which is why it looked "random."

A tempting further step - zeroing general CPU RAM before every Init too,
the way `reset_handler`'s boot-time clear does, on the theory that a song's
own code might assume RAM starts zeroed rather than carrying over the
previous track's `Play`-time state - was tried and reverted: it left
`Monster in my Pocket` completely unresponsive to Start/Select (the switch
never returned control to the main loop). Some NSF `Init` routines
distinguish a genuine cold boot from a same-file re-Init, and forcing every
switch to look identical to power-on isn't safe to assume in general. Track
switching still has the original, narrower issue this section describes;
see "Known limitations".

Playback is NMI-driven (`nmi_handler` calls `call_nsf_play` once per vblank -
see "How it works"), not polled: an earlier version of this fix kept NMI
permanently disabled and polled `$2002` for vblank from the main loop
instead, specifically to sidestep the hazard above (an NMI firing while
slot 7 shows the song's page would vector through whatever's there, not the
player's handler) - but some NSF sound engines were written expecting a
hardware-precise, once-per-vblank call, and driving `Play` from a software
poll loop instead measurably dragged the tempo on a real bankswitching NSF.
NMI is safe to re-enable because `call_nsf_play` is self-contained (it can't
be preempted by *another* NMI, since the hardware won't re-fire the same
line while already inside a handler) - the actual hazard was always specific
to `call_nsf_init`, which runs from the main loop, *not* NMI, whenever a
track switch happens. `init_current_song` disables NMI around that call and
re-enables it afterward for exactly this reason.

Two more things `nmi_handler` has to get right, both learned from the same
NSF: it saves and restores A/X/Y (`PHA`/`TXA PHA`/`TYA PHA` on entry, mirror
on exit) before/after `call_nsf_play`, since 6502 hardware only auto-saves
PC and the status flags across an interrupt - without this, an NMI landing
mid-instruction-sequence in whatever it interrupted would leave that code's
registers clobbered once it resumed. And controller reading plus
Left/Right/Start edge-detection live in `nmi_handler` too, not in the
main loop - an earlier version had the main loop free-running (not
vblank-gated) and reading the controller thousands of times a frame itself,
which occasionally fired `next_track`/`prev_track` more than once for a
single physical button press (a track restarting repeatedly while held).
Doing it once per vblank, atomically, inside NMI - which is how the main
loop worked before Play moved there - avoids both problems. The main loop
now only reacts to the `track_changed` flag Left/Right/Start set (see
`core/input.s`) - the status line and elapsed-time counter are redrawn
entirely from inside `nmi_handler` itself instead, right at its top,
*before* `call_nsf_play` runs. That ordering is what makes it safe: reaching
that point at all is itself proof a fresh vblank just started, so nothing
has touched the ~2273-cycle budget yet and the redraw's few hundred cycles
are guaranteed to fit - reached any later (e.g. after `call_nsf_play`, whose
own cost is unbounded), that guarantee is gone, and PPUDATA writes risk
landing mid-scanline during active rendering instead. Track switches can't
use this same trick despite being small on-screen (`draw_track_number`)
because they're paired with `NSF_INIT_ADDR`, whose running time is *also*
unbounded - that pairing is why track switches still go through the main
loop, gated on a real fresh-vblank wait (see `set_vram_addr`, `core/ppu.s`,
and `handle_track_switch`, `core/song.s`) rather than running from NMI.

`call_nsf_play` only does the same pre-swap when `NSF_PLAY_ADDR` *itself*
needs it (`NSF_PLAY_NEEDS_REG7_SWAP`, computed in `SongIncGenerator.cs` from
whether `PlayAddress` falls in `$F000-$FFFF`) - for *Monster in my Pocket*,
it doesn't ($809E). Unconditionally forcing register 7 back to its Init-time
value before every `Play` call, the same way `call_nsf_init` does for Init,
was an earlier version of this fix and a real bug: Mapper 31 already lets a
song dynamically re-bankswitch registers 0-6 between `Play` calls with zero
help from the player (see "Target mapper selection" above), and forcing
register 7 back every frame fought that same freedom whenever a song relied
on it, audibly dragging the tempo on *Monster in my Pocket* since its own
code progresses through banked data across `Play` calls. `call_nsf_play`
always restores `NSF_DRIVER_REG7` *after* the call regardless (so the
player's own code has its bank back), it just doesn't force
`NSF_REG7_SONG` *before* the call unless Play's own entry point requires it.

`NSF_REG7_SONG`/`NSF_DRIVER_REG7` are compile-time constants baked directly
into `call_nsf_init`/`call_nsf_play` as immediate operands (`lda #NSF_REG7_SONG`),
deliberately *not* a zero-page variable the trampoline reads at runtime — the
first version of this fix stored `NSF_REG7_SONG` in zero page and reset it on
every Init call, which produced audibly uneven playback on *Monster in my
Pocket*: the ripped song code has no reserved zero-page range of its own and
was overwriting that same address as part of its own unrelated state,
occasionally feeding a garbage bank into `$5FFF` on the next `Play` call.
Zero page in general is shared, uncontrolled territory between the player and
whatever game the NSF was ripped from — `core/main.s`'s own bookkeeping
(`current_song`, `track_changed`, etc.) carries the same theoretical risk,
just not one that happens to be audible the way a corrupted bankswitch
register is.

The residual risk this doesn't cover is narrower than it used to be, and only
applies when `NSF_PLAY_NEEDS_REG7_SWAP` is set (Play's own entry point is
itself in the driver slot): if the song's own code *also* rewrites register 7
further during that same `Play` call, expecting the new value to persist
into the *next* `Play` call, the trampoline has no way to observe that write
and forces it back to `NSF_REG7_SONG` regardless - Mapper 31's bank-select
registers are write-only, so it can't be read back either. This is
uncommon in practice: it would require a song whose Play routine both starts
*and* needs to keep dynamically re-bankswitching from within the one slot the
player also depends on for its own code residency.

Bank numbering for bankswitched NSFs counts 4096-byte pages from the start of
a *padded* data blob, not from the file's first real byte: `SongIncGenerator`
prepends `LoadAddress AND $0FFF` zero bytes before the `.incbin`, per the NSF
spec, so bank boundaries land where the header's table expects them to. This
matters even when there's no bankswitching, since it's what makes an
arbitrary (non-$8000) `LoadAddress` work at all.

### Mapper 69: a fixed 32KB static layout

Real Sunsoft 5B / FME-7 hardware exposes four 8KB PRG windows via a
command/parameter port pair (`$8000-$9FFF` selects a command, `$A000-$BFFF`
writes its parameter — see `mappers/mapper69_s5b.s`): three switchable
(`$6000-$7FFF`, `$8000-$9FFF`, `$A000-$BFFF`, `$C000-$DFFF` — commands
8/9/A/B), and one, `$E000-$FFFF`, that isn't switchable *at all* — real
hardware hardwires it, unconditionally, to the physically last bank of
PRG-ROM. There's no register that can ever point it anywhere else, unlike
Mapper 31's register 7.

This driver reproduces only the NSF header's Init-time bank layout (the
"Static" row in the table above), which needs exactly three of those four
windows (commands 9/A/B, mapped from six of the header's eight bankswitch
bytes — `Mapper69SongIncGenerator.cs`), so `mappers/mapper69.cfg` is
hand-written and fixed at exactly 32KB (24KB of NSF data in three 8KB
windows, plus this driver's own fixed 8KB bank) — unlike `mapper31.cfg`,
there's no per-NSF `BankLayout` to compute. The two header bytes destined for
`$E000`/`$F000` are never reproduced: that slot is always this driver's own
`CODE`/`VECTORS`. Because there's no register to swap it away for a call the
way Mapper 31's RAM trampoline swaps register 7, `Mapper69SongIncGenerator.cs`
instead refuses to convert (throws `NotSupportedException`) any NSF whose
`NSF_INIT_ADDR`/`NSF_PLAY_ADDR` itself resolves inside `$E000-$FFFF` — that
case genuinely cannot be reproduced on this target, not just left
imprecise. `call_nsf_init`/`call_nsf_play` (`mappers/mapper69_main.s`) are
consequently plain `JSR`s running from ROM, with no RAM trampoline needed at
all: nothing on this target ever bankswitches the driver's own bank away.

The Sunsoft 5B's own YM2149-compatible sound chip is addressed separately
from PRG banking, at `$C000` (register select) and `$E000` (register data) —
both write-only, intercepted by the mapper ASIC ahead of the PRG-ROM read
path at those same addresses, so the ripped NSF driver code can write there
directly with no translation needed, the same way Mapper 31 natively passes
through `$5FF8-$5FFF`. `core/{apu,ppu,decimal,input,song}.s` are reused
unchanged from the Mapper 31 target — none of them are Mapper 31-specific;
only the entry point (`mappers/mapper69_main.s`, replacing `core/main.s`)
and the register HAL (`mappers/mapper69_s5b.s`, replacing `mapper31.s`)
differ. `core/ppu.s`'s `upload_image` (the `--image` PNG feature) is Mapper
31-specific and isn't called on this target — see `mapper69_main.s`'s own
header comment for how it still satisfies `ppu.s`'s unconditional imports of
a few `--image`-only symbols with harmless dummies, rather than forking
`ppu.s` itself. `--image` isn't supported on Mapper 69 yet.

Verified against *Gimmick!* (the one Sunsoft 5B NSF in the local test set —
see "Test assets"): boots correctly in Mesen (mapper/PRG/CHR detected
right, song/artist/copyright render, STOP/TRACK 01/106/TIME 00:00 shows the
expected boot state) and plays/switches tracks the same way Mapper 31 does.
Like Mapper 31's own `current_song`/`track_changed` bookkeeping (see above),
this target's zero-page variables are equally exposed to being overwritten
by the ripped NSF's own code, which has no reserved zero-page range of its
own - a real commercial engine doing this over a long play session is an
already-accepted, not Mapper-69-specific, risk.

## Repository layout

```
/nes_player               ca65 player sources
  /core                   shared driver: entry point, NMI-driven player loop, input, menu UI, font
  /mappers                one HAL module (+ linker config) per target mapper (31, 24, 85, 5, 19, 69)
  /res                    UI/font tileset and optional --image menu art (CHR data)
  build.ps1               dev-time sanity build of the Mapper 31 scaffold
/nsf_converter             .NET solution
  /NSF2NES.Core            NSF/NSFe parsing, mapper selection, .s generation, cc65 invocation
  /NSF2NES.Cli             command-line entry point
  /NSF2NES.Core.Tests
  /NSF2NES.Png2Chr         PNG -> NES CHR/nametable/palette converter library (png2chr), used by ImageIncGenerator
  /NSF2NES.Png2Chr.Cli     standalone png2chr command-line entry point
/NSF                       local NSF test assets (gitignored, see below)
/cc65                       vendored cc65 toolchain (gitignored, see below)
```

The Mapper 31 (plain 2A03) and Mapper 69 (Sunsoft 5B / FME-7) paths work
end-to-end: `nsf2nes convert` parses the NSF header, generates the mapper's
`.inc`/`.cfg` fixtures, and invokes `ca65`/`ld65` to produce a `.nes`.

Mapper 31: generates `nes_player/core/song.inc` (`NSF2NES.Core/SongIncGenerator.cs`)
and a matching `nes_player/mappers/mapper31.cfg`
(`NSF2NES.Core/Mapper31CfgGenerator.cs`), invoked from
`NSF2NES.Core/Mapper31RomBuilder.cs`. Small, non-bankswitched builds have
been verified to actually play in Mesen, including switching tracks:
Left/Right on controller 1 advance/rewind through the NSF's songs (wrapping
at `NSF_TOTAL_SONGS`) and start the new one playing (re-calling
`NSF_INIT_ADDR`); Start toggles play/stop — while playing it stops (mutes
the APU, no `NSF_INIT_ADDR` call), while stopped it restarts the current
track from the beginning (`NSF_INIT_ADDR` again) — see
`nmi_handler`/`init_current_song`/`call_nsf_init` in
`core/main.s`/`core/song.s` and `check_start_button` in `core/input.s`.
Nothing plays until the first Left/Right/Start press after boot, and
stopping never resumes from where it left off — only restarts. It shows the
song/artist/copyright, current track number, an elapsed-time-on-track
counter (`mm:ss`, resets on track switch — see `song.s`'s
`draw_timer`/`init_current_song` and `main.s`'s `nmi_handler`), and a
STOP/PLAY status line (`song.s`'s `draw_status`) on screen; there's no
selectable track *list* yet. `song.inc`, `mappers/mapper31.cfg`,
`res/image.inc`, and `res/image.s` are all build artifacts now — gitignored,
regenerated on every conversion (`mapper31.cfg` by
`NSF2NES.Core/Mapper31CfgGenerator.cs`, sized to the NSF being converted —
see "Mapper 31: driver code must live at $F000"; the two `res/image.*` files
by `NSF2NES.Core/ImageIncGenerator.cs`, see "Menu artwork (`--image`)"
below), not hand-maintained.

Mapper 69 (Sunsoft 5B / FME-7): reuses `core/{apu,ppu,decimal,input,song}.s`
unchanged (none of them are Mapper 31-specific) behind its own entry point,
`mappers/mapper69_main.s`, and its own register HAL,
`mappers/mapper69_s5b.s` (`mapper69_init`) — see "Mapper 69: a fixed 32KB
static layout" below for why its design differs from Mapper 31's. Generates
`nes_player/mappers/mapper69_song.inc` (`NSF2NES.Core/Mapper69SongIncGenerator.cs`)
against the hand-written, fixed `nes_player/mappers/mapper69.cfg` (no
per-NSF sizing needed, unlike `mapper31.cfg`), invoked from
`NSF2NES.Core/Mapper69RomBuilder.cs`. Verified against *Gimmick!*
(`Sunsoft5B`, `Mapper69Sunsoft5B`) — boots correctly in Mesen (mapper/PRG/CHR
detected right, song/artist/copyright render, STOP/TRACK/TIME show the
expected boot state) and plays/switches tracks the same way Mapper 31 does,
sharing all of `input.s`/`song.s` unchanged. No `--image` support yet (see
`mapper69_main.s`'s own header comment).

The other mapper HAL modules (`mappers/mapper24_vrc6.s`,
`mapper85_vrc7.s`, `mapper5_mmc5.s`, `mapper19_n163.s`) are still empty
placeholders that exist only to fix the file layout; `MapperSelector` picks
the right mapper for them, but `NSF2NES.Cli` refuses to build for anything
other than Mapper 31/69 so far.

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
nsf2nes "Mega Man 3.nsf" [more.nsf ...]      # convert next to the input(s) - drag-and-drop onto the exe works too
nsf2nes "Mega Man 3.nsf" -o output.nes       # convert with an explicit output path
nsf2nes <input folder> <output folder>       # convert every .nsf in a folder
nsf2nes "Mega Man 3.nsf" --image logo.png    # ...with optional menu artwork, any of the forms above
```

or, from source: `dotnet run --project nsf_converter/NSF2NES.Cli -- <args>`.

Works today for Mapper 31 (plain 2A03) NSFs that satisfy the constraints
below. The CLI shells out to the project-local `cc65/bin` (same lookup as
`nes_player/build.ps1`) — there is no bundled/embedded assembler.

### Menu artwork (`--image`)

`--image <picture.png>` bakes a 128x128 PNG into the ROM as background+sprite
tiles, centered on the on-screen menu (rows 8-23, columns 8-23 of the 32x30
nametable — see `core/ppu.s`'s `IMAGE_ROW`/`IMAGE_COL`). Text lives entirely
outside those rows with a 1-tile screen-edge margin (`core/song.s`:
song/artist/copyright top-left in rows 1/3/5, TRACK/TIME bottom-center in
rows 26/28), so there's no text/image collision regardless of NSF header
field length.

Conversion goes through `NSF2NES.Png2Chr` (the png2chr PNG-to-CHR tool,
`nsf_converter/NSF2NES.Png2Chr`, ported into this solution as a library) via
`NSF2NES.Core/ImageIncGenerator.cs`, forced to a 16x16 tile / 128x128px
canvas so it fits without cropping or scaling surprises, using png2chr's
normal two-layer conversion — background tiles plus a sprite layer painted
on top wherever the background alone can't hit the target color (see
`nsf_converter/NSF2NES.Png2Chr/README.md` "Как это работает"). Background
tiles land in pattern-table tiles 64+ (right after the font's 64 tiles,
`res/font.s`) and give up background palette 0 to the font's black/white
(`core/ppu.s` `setup_palette`), leaving 3 background palettes for the image
(up to 192 unique tiles - the full pattern-table ceiling after the font);
sprite tiles land in the PPU's other pattern table ($1000, nothing else in
this player uses it) with the full 4-palette sprite budget (up to 16 unique
tiles), since sprite palette RAM ($3F10-$3F1F) is entirely separate from the
background's ($3F00-$3F0F) and isn't shared with the font. Total color
budget: 1 shared backdrop + 3 background palettes + 4 sprite palettes x 3
colors each = up to 22 colors, close to png2chr's usual 25-color (13 bg + 12
sprite) full-screen ceiling.

This CHR/nametable/palette/OAM data (up to ~4KB) doesn't fit alongside the
player's own code in the fixed 4KB driver bank (see "Mapper 31: driver code
must live at $F000"), so it gets its own dedicated ROM bank instead
(`IMAGEBANK`/`IMAGEDATA`, `NSF2NES.Core/Mapper31CfgGenerator.cs` `Generate`
`hasImage` — the second-to-last physical bank, right before the driver's
own). `core/ppu.s`'s `upload_image` reaches it at boot by temporarily
pointing Mapper 31 bank-select register 6 ($5FFE, CPU slot $E000-$EFFF) at
it (`NSF_IMAGE_BANK`, generated per-build by `NSF2NES.Core/SongIncGenerator.cs`)
and restoring it immediately after — safe because nothing else in this
player uses that register/slot, and this all happens before the NSF's own
Init/Play code (which does use registers 0-6) has run even once.

`--image` is optional; omitting it produces the same ROM as before this flag
existed (`upload_image`/`enable_rendering`, `core/ppu.s`, fall back to their
original background-only behavior at assembly time, and no bank is reserved
for image data at all).

## Known limitations

- The Mapper 31 target's PRG-ROM is sized per NSF (see "Mapper 31: driver
  code must live at $F000"), so there's no fixed data-size ceiling in
  practice — it scales up to the 256 x 4KB-bank (1MB) range a single
  bankswitch register byte can address, far beyond any real-world NSF.
  *Monster in my Pocket* (~40KB of data, previously rejected at the old fixed
  28KB limit) now converts correctly, alongside the other sample files
  including *Mission Impossible*, which both loads at a non-$8000 address and
  genuinely bankswitches. *Monster in my Pocket* is also the case that
  exercises the RAM trampoline (see "Mapper 31: driver code must live at
  $F000") — its `NSF_INIT_ADDR` itself resolves to $FFA1, inside the
  register-7 slot.
- The RAM trampoline handles a song needing its own page correctly mapped
  *during* an Init/Play call, but not a song that rewrites register 7 itself
  mid-`Play` and expects that to persist — the trampoline unconditionally
  restores the player's own page right after each call returns, and Mapper
  31's bank-select registers can't be read back to detect such a write. See
  "Mapper 31: driver code must live at $F000" for why this is expected to be
  a narrow case in practice.
- Track switching (Left/Right) on *Monster in my Pocket* specifically is
  still unreliable - it can leave playback broken after a switch, and the
  frequency/exact symptom has varied across attempted fixes (bankswitch
  register reset before Init and RAM clearing before Init both helped some
  observed symptoms and not others - see git history on `core/main.s`).
  Root cause not yet isolated; still open.
- Dynamic (mid-playback) bankswitching is only fully supported on the plain
  2A03 / Mapper 31 target, because that is the one case where the NSF's own
  `$5FF8`-`$5FFF` convention is wired directly into real bank-select hardware.
  On expansion-chip mappers, only the Init-time bank layout is reproduced;
  NSFs that bankswitch again during playback may misbehave. Fixing this in
  general requires patching the ripped driver's bankswitch opcodes to target
  the real mapper's registers — planned for V2.
- Mapper 69's static layout only ever addresses six of the header's eight
  bankswitch bytes; the two destined for `$E000`/`$F000` are never
  reproduced (see "Mapper 69: a fixed 32KB static layout"), and an NSF whose
  `NSF_INIT_ADDR`/`NSF_PLAY_ADDR` itself resolves inside that range is
  refused outright rather than converted incorrectly. No `--image` support
  yet on this target either.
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

- **V1** — NSF 1.0/2.0 parsing ✅, mapper table above (Mapper 31 ✅, Mapper 69
  ✅, others not implemented), static bankswitch ✅, dynamic bankswitch / larger
  PRG data on Mapper 31 ✅, track switching (Left/Right) and play/stop
  toggle + restart (Start) ✅, on-screen "Now Playing" display
  (title/artist/copyright, current track number, play/stop status) ✅,
  selectable on-screen track list — not started.
- **V2** — dynamic bankswitch translation for expansion-chip targets,
  NSFe metadata/playlists, simple audio visualizer.

## Test assets

The `/NSF` directory holds NSF files used for local testing. These are ripped
game music and are not owned by this project, so they are gitignored and never
committed — see `.gitignore`.

## License

TBD.

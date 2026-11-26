# Code review findings (2026-11-26)

Open issues found in a full pass over the codebase. Ordered by priority. Tests were green (70/70) at the time.

## Critical: player correctness

1. **Slot 7 during Play.** `call_nsf_play` (`nes_player/core/main.s`) swaps register 7 to the song page only when the Play *entry point* is >= $F000 (`NSF_PLAY_NEEDS_REG7_SWAP`, `SongIncGenerator.cs`). A Play routine entered below $F000 can still call code or read tables in $F000-$FFFF, and that range holds the driver at the time. The comment claims the song's own reg 7 value is preserved, but `sta $5FFF` with the driver page after every Play overwrites it. The tracer models slot 7 as the song page, so it does not test what the hardware runs.
   Fix: always swap. Keep the song's last reg 7 value in player RAM and restore it before each Play.

2. **Nested NMI.** The comments say "NMI can't preempt itself". That is false: NMI is edge-triggered. If Play plus the redraw takes longer than a frame, a second NMI fires while slot 7 holds the song page. The CPU then fetches the NMI vector from the song bank and crashes. Fix: add an in-NMI flag that makes a nested call return at once.

3. **Re-Init does not follow the NSF spec.** On a track switch (`init_current_song`, `core/song.s`), RAM ($0000-$07FF, $6000-$7FFF) is not cleared and $4000-$4013 are not reset. RAM is cleared only at reset. This is the likely cause of "track switching unreliable". Also, `apu_unmute` writes $0F to $4015 *after* Init, which overwrites what Init set there, including the DMC bit.

4. **Player state in zero page, where the song also writes.** `current_song`, `player_state`, the timer and the other player variables sit in ZP (`main.s`), and a comment admits at least one NSF writes there. Mapper 69 keeps the same variables in BSS. If the song touches $0200-$02FF, the patcher only turns APU capture off, and the song silently overwrites the RAMCODE trampoline. Fix: check `RamTouched` against all player-owned RAM. Then fail loudly or move the player state into free RAM.

5. **Speed and region ignored.** `NtscSpeed`, `PalSpeed` and `RegionFlags` are parsed but never used. Play always runs at 60 Hz and Init always gets X=0 (NTSC).

## High: APU patcher

- **Incomplete trace still patches.** Tracer warnings (unsupported opcode such as the unofficial LAX/SAX/DCP, or the instruction cap) only go into `Notes` (`ApuWritePatcher.Plan`). With an incomplete `RamTouched`, Verify stops at the same point and finds nothing. Any trace warning should disable capture.
- **Shim placement is a heuristic.** Shims go into RAM the song left untouched during a 3-minute trace, with an 8-byte margin. If the song later uses that RAM, the patched `JSR` jumps into garbage. Prefer a reserved player page.

## High: C# architecture

- **Builds write into the source tree.** `song.inc`, `nsf_data.bin`, `*.cfg`, `obj/` and `nes_player.nes` all go into `nes_player/`, so two concurrent builds (GUI + CLI) overwrite each other's files. Fix: use a temp directory per build and pass `-I` to ca65.
- **`ConvertOne` is duplicated** in the CLI and the GUI. Move it into Core as one conversion API.
- **The Mapper 31 and Mapper 69 builders are near-copies.** So are `mapper69_main.s` and `main.s`. Mapper 69 also carries placeholder hacks: `APU_SHADOW = $4000`, `screen_ctrl` in ROM, and unused `attr_*` ZP variables. Move the shared reset/NMI code into core and keep a thin per-mapper layer.
- **Exception handling is selective.** `ImageIncGenerator` does not wrap `ArgumentException` from Png2Chr. That aborts a CLI batch, and in the GUI the exception escapes `async void` and crashes the app.
- **No header validation:** LoadAddress < $8000, TotalSongs = 0, StartingSong out of range. The NSF2 data-length field is ignored too, so trailing metadata gets embedded into the ROM.
- **`PlayerScreen.cs` hardcodes layout constants** (rows, columns, palette) that mirror the asm and will drift from it.
- **CLI always waits for a key press**, even in a terminal. Wait only on error or for drag-and-drop. The CLI also has no text-align option, although the GUI has one.

## Medium: comments and docs (against CLAUDE.md)

- Comments are heavy and full of history ("tried and reverted twice", "an earlier version"; 21 such mentions). `main.s` is about 50% comments, `ppu.s` about 40%. Trim them and leave the history to git.
- Some comments contradict the code: the `main.s` header (NMI redraw) and `call_nsf_play` (see 1).
- 18 references to README sections that no longer exist ("Target mapper selection", "How it works", "Mapper 31: driver code must live at $F000", "Toolchain setup").
- A committed `nes_player/scripts/__pycache__/*.pyc`, and no `__pycache__/` entry in `.gitignore`.
- 2-line TODO stubs `mapper5/19/24/85.s`: delete them.

## Medium: tests

Missing:
- `Cpu6502`: flags, ADC/SBC, the `JMP ($xxFF)` page bug.
- `NsfTracer`.
- Png2Chr as a whole.
- `ImageIncGenerator`.
- An end-to-end ca65/ld65 build.

Highest value: run the built ROM in a headless emulator and compare its APU writes with the tracer's. That would catch 1 and 3.

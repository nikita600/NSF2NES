; Mapper 69 (Sunsoft 5B / FME-7) hardware abstraction layer.
;
; Command/parameter port protocol: writing a command number 0-15 to
; $8000-$9FFF selects an internal register, then writing to $A000-$BFFF sets
; that register's value (https://www.nesdev.org/wiki/Sunsoft_FME-7). Commands
; 9/A/B select 8KB PRG-ROM banks for CPU $8000-$9FFF/$A000-$BFFF/$C000-$DFFF
; respectively (bank number in bits 0-5) - the fourth PRG window,
; $E000-$FFFF, is not one of these: real FME-7/5B hardware hardwires it,
; unconditionally, to the physically last bank of PRG-ROM, with no register
; that can ever point it anywhere else - see mappers/mapper69.cfg and
; mapper69_main.s (which is why, unlike Mapper 31's register 7, there is no
; swap-in-for-the-call trampoline needed or even possible here).
;
; Command 8 selects $6000-$7FFF (bit 7 = RAM enable, bit 6 = RAM/ROM select),
; command $C sets nametable mirroring, and $D/$E/$F control the scanline IRQ
; counter - none of which the NSF format's own bankswitch convention
; ($5FF8-$5FFF) has any equivalent for, unlike Mapper 31's native passthrough
; (README.md "Target mapper selection").
;
; The Sunsoft 5B's own YM2149-compatible sound chip is addressed separately,
; at $C000 (register select) and $E000 (register data) - both write-only,
; intercepted by the mapper ASIC ahead of the PRG-ROM read path at those same
; addresses (https://www.nesdev.org/wiki/Sunsoft_5B_audio), so they coexist
; with the PRG banking above with no conflict. The ripped NSF driver code
; writes there directly; nothing in this file needs to touch them.

.export mapper69_init, map_titles, unmap_titles
.importzp NSF69_BANK9, NSF69_BANKA, NSF69_BANKB ; mapper69_song.inc, exported
                                                  ; via mapper69_main.s - see there

FME7_COMMAND   = $8000
FME7_PARAMETER = $A000

.segment "CODE"

; Always called once from reset_handler, and again before every
; NSF_INIT_ADDR call (call_nsf_init, mapper69_main.s) - registers 9/A/B are
; free to drift from their Init-time values as a track's own code
; dynamically bankswitches during Play (that's the intended native
; passthrough - see mapper69_song.inc's own header comment), so a track
; switch must not inherit whatever the previous track's Play calls left
; selected; Init is defined to run against the header's declared starting
; layout, same reasoning as Mapper 31's mapper31_init re-run (core/main.s).
;
; Programs, in order:
;  - Command 8 ($6000-$7FFF): on-board work RAM enabled (bit 7 set) and
;    selected over ROM (bit 6 set) - $C0 - in case the song's own engine code
;    expects it there, even though this player itself never reads or writes
;    that window.
;  - Commands 9/A/B: the three PRG banks the NSF header's Init-time table
;    declares for $8000-$9FFF/$A000-$BFFF/$C000-$DFFF, computed per-NSF by
;    Mapper69SongIncGenerator.cs (NSF69_BANK9/A/B - page/2, since the whole
;    NSFDATA blob is embedded in its own natural page order).
;  - Command $C: vertical mirroring - arbitrary, this player's own on-screen
;    menu is the only thing that ever cares about nametable layout; the NSF's
;    own audio code has no notion of nametables at all.
;  - Command $D: IRQ counter explicitly disabled (both bits 0) - hardware
;    state is undefined at power-on; irq_handler (mapper69_main.s) is a
;    harmless RTI either way, but there's no reason to rely on that.
.proc mapper69_init
    lda #$08
    sta FME7_COMMAND
    lda #$C0
    sta FME7_PARAMETER

    lda #$09
    sta FME7_COMMAND
    lda #NSF69_BANK9
    sta FME7_PARAMETER

    lda #$0A
    sta FME7_COMMAND
    lda #NSF69_BANKA
    sta FME7_PARAMETER

    lda #$0B
    sta FME7_COMMAND
    lda #NSF69_BANKB
    sta FME7_PARAMETER

    lda #$0C
    sta FME7_COMMAND
    lda #$00
    sta FME7_PARAMETER

    lda #$0D
    sta FME7_COMMAND
    lda #$00
    sta FME7_PARAMETER
    rts
.endproc

; Track titles sit in the fixed driver bank on this target: nothing to map.
map_titles:
unmap_titles:
    rts

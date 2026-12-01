; NSF2NES player - entry point for the Mapper 69 (Sunsoft 5B / FME-7)
; expansion-audio target. See README.md "Target mapper selection" and
; core/main.s (the Mapper 31 entry point this parallels).
;
; Reuses core/{apu,ppu,decimal,input,song}.s unchanged - none of them are
; Mapper 31-specific (see core/main.s's own file header for the split by
; domain). This file itself only differs from core/main.s in the ways
; Mapper 69's hardware actually differs from Mapper 31's:
;
;  - No --image PNG support yet: core/ppu.s's upload_image is Mapper
;    31-specific (bankswitches through register 6, $5FFE), and isn't called
;    here. res/image.inc is still generated with IMAGE_TILE_COUNT = 0
;    (Mapper69RomBuilder.cs), which is what keeps ppu.s's enable_rendering/
;    PPUCTRL_NMI_OFF branches - shared, generic code - taking their "no
;    image" path. But ppu.s also unconditionally .importzp/.imports a
;    handful of Mapper 31-only symbols at file scope (NSF_IMAGE_BANK,
;    nsf_bankswitch_init, image_row, attr_*) for upload_image's own dead
;    branch - ld65 requires every declared import in a linked .o to resolve
;    regardless of which .if branch got assembled out, so this file exports
;    harmless dummies for all of them below (see the BSS segment)
;    rather than forking ppu.s itself.
;  - No RAM trampoline (core/main.s's RAMCODE, call_nsf_init/call_nsf_play):
;    Mapper 31 needs one because its register 7 ($F000-$FFFF) is a real,
;    swappable register that a song's own Init/Play code might itself live
;    behind. Mapper 69's equivalent slot, $E000-$FFFF, is hardwired by real
;    FME-7/5B hardware to always show the physically last PRG-ROM bank (this
;    driver's own CODE/VECTORS) - there is no register that could ever swap
;    it away, so there's nothing to trampoline around. Mapper69SongIncGenerator.cs
;    refuses to convert any NSF whose NSF_INIT_ADDR/NSF_PLAY_ADDR itself
;    falls inside that range, so call_nsf_init/call_nsf_play here are plain
;    JSRs running from ROM.
;  - mapper69_init (mapper69_s5b.s), not mapper31_init, programs the bank
;    layout - FME-7's command/parameter ports, not $5FF8-$5FFF - using
;    NSF69_BANK9/A/B (mapper69_song.inc, Mapper69SongIncGenerator.cs)
;    instead of Mapper 31's nsf_bankswitch_init byte table.
;  - PRG-ROM is sized per-NSF (mappers/mapper69.cfg,
;    Mapper69CfgGenerator.cs), same idea as mapper31.cfg but 8KB-granular
;    and with no power-of-two requirement - see README.md "Mapper 69: a
;    fixed 32KB static layout" for why real FME-7/5B hardware doesn't need
;    one here.

.include "mapper69.inc"
.include "mapper69_song.inc"
.include "../core/ppu_regs.inc"

.import disable_rendering, wait_vblank, enable_rendering
.importzp PPUCTRL_NMI_OFF
.import upload_font, setup_palette, clear_nametable
.import init_apu
.import print_song_info, start_song, handle_track_switch, draw_timer, draw_status
.import read_controller, check_start_button
.import check_left_button, check_right_button

; See core/main.s for why these need exportzp (one-byte immediate operands
; elsewhere, e.g. input.s), not a plain cross-file export.
.exportzp NSF_STARTING_SONG, NSF_TOTAL_SONGS
.exportzp NSF69_BANK9, NSF69_BANKA, NSF69_BANKB ; mapper69_s5b.s
.export song_name_str, artist_str, copyright_str
.exportzp NSF_TRACK_TITLES
.export track_title_lo, track_title_hi
.exportzp SONG_NAME_COL, ARTIST_COL, COPYRIGHT_COL

; No APU capture on this target yet.
; Pointing apu.s's shadow at the APU itself turns its shadow writes into a
; harmless repeat of the same $4015 write.
APU_SHADOW = $4000
.export APU_SHADOW

PLAYER_STOPPED = 0
PLAYER_PLAYING = 1
.exportzp PLAYER_STOPPED, PLAYER_PLAYING

; See core/main.s (TRACK_COL) for why this is computed here rather than in
; song.s: it depends on NSF_TOTAL_SONGS, a same-file "=" constant only
; visible here, where mapper69_song.inc is .include'd.
.if NSF_TOTAL_SONGS >= 100
TRACK_DIGITS = 3
.else
TRACK_DIGITS = 2
.endif
TRACK_TEXT_WIDTH = 6 + TRACK_DIGITS + 1 + TRACK_DIGITS ; "TRACK " + cur + "/" + total
TRACK_COL = 16 - (TRACK_TEXT_WIDTH / 2)
.exportzp TRACK_COL

.segment "HEADER"
    .byte "NES", $1A       ; iNES magic
    .byte NSF_PRG_ROM_UNITS ; PRG-ROM size in 16KB units, sized per NSF at
                             ; conversion time (mapper69_song.inc) - see
                             ; NSF2NES.Core/Mapper69CfgGenerator.cs
    .byte 0                 ; CHR-ROM: 0 units = CHR RAM
    .byte $51                ; flags6: mapper low nibble = 5 (mapper 69),
                             ; vertical mirroring (real FME-7/5B hardware
                             ; ignores this bit - actual mirroring is set at
                             ; runtime via command $C, mapper69_init - but
                             ; it's set to match here for documentation)
    .byte $40                ; flags7: mapper high nibble = 4 (mapper 69)
    .byte 0, 0, 0, 0, 0, 0, 0, 0 ; padding

.segment "VECTORS"
    .addr nmi_handler
    .addr reset_handler
    .addr irq_handler

; Zero page: only the pointers indirect addressing needs, scratch set before
; each use - see core/main.s's ZEROPAGE comment. Placed on bytes the song
; never reads (mappers/mapper69.cfg, NSF2NES.Core/PlayerRam.cs).
.segment "ZEROPAGE"
str_ptr_lo:        .res 1
str_ptr_hi:        .res 1
nt_lo:             .res 1
nt_hi:             .res 1
.exportzp str_ptr_lo, str_ptr_hi, nt_lo, nt_hi

; Everything else is in the player RAM block (mappers/mapper69.cfg), placed
; where the song doesn't touch RAM. Zero page is not safe for state that
; must survive Init/Play calls: a real 5B NSF writes $00E0, where
; current_song once lived, from many places in both Init and Play.
.segment "BSS"
dec100:            .res 1
dec10:             .res 1
dec1:              .res 1

; Stages NSF_INIT_ADDR's call convention (song number / region / 0) for
; call_nsf_init below - see core/main.s's own nsf_init_a/x/y.
nsf_init_a:        .res 1
nsf_init_x:        .res 1
nsf_init_y:        .res 1

controller_read_a: .res 1

; Dummy exports - see this file's own header comment above for why these
; exist: core/ppu.s unconditionally imports all of them at file scope for
; upload_image's Mapper 31-only (--image) code, which is dead on this target
; (IMAGE_TILE_COUNT = 0, res/image.inc) but still needs every import
; resolved at link time regardless. None of these are ever actually read or
; written by any surviving code on this target.
image_row:         .res 1
attr_block_row:    .res 1
attr_block_col:    .res 1
attr_screen_row:   .res 1
attr_screen_col:   .res 1
attr_lo:           .res 1
attr_quadrant:     .res 1
attr_byte:         .res 1
NSF_IMAGE_BANK = 0
NSF_IMAGE_SPR_BANK = 0
.exportzp NSF_IMAGE_BANK, NSF_IMAGE_SPR_BANK

.export dec100, dec10, dec1
.export nsf_init_a, nsf_init_x, nsf_init_y
.export controller_read_a
.export image_row
.export attr_block_row, attr_block_col, attr_screen_row, attr_screen_col
.export attr_lo, attr_quadrant, attr_byte

current_song:      .res 1
track_changed:     .res 1
controller_state:  .res 1
controller_prev:   .res 1
timer_frames:      .res 1
timer_seconds:     .res 1
timer_minutes:     .res 1
timer_changed:     .res 1
player_state:      .res 1
status_changed:    .res 1

.export current_song, track_changed, controller_state, controller_prev
.export timer_frames, timer_seconds, timer_minutes, timer_changed
.export player_state, status_changed

.segment "CODE"

; No oscilloscope screen on this target: ppu.s/song.s read the selected
; screen's PPUCTRL bits from here, always 0 (main screen).
.export screen_ctrl
screen_ctrl: .byte 0

; Dummy - see the BSS segment comment above. core/ppu.s imports this
; unconditionally too (upload_image's dead branch reads nsf_bankswitch_init+6
; to restore Mapper 31's register 6 after showing the image bank - not
; applicable here, Mapper 69 has no $5FF8-$5FFF registers at all).
.export nsf_bankswitch_init
nsf_bankswitch_init: .res 8, 0

; Boots into a static "Now Playing" screen, same as Mapper 31's
; reset_handler (core/main.s) - see there for the full boot-sequence
; rationale (player_state/PLAYER_STOPPED, NMI-driven Play, etc.), all of
; which applies unchanged here. Differs only in: no copy_ramcode (no
; RAMCODE - see this file's header comment), mapper69_init instead of
; mapper31_init, and no upload_image call (no --image support yet).
.proc reset_handler
    sei
    cld
    ldx #$FF
    txs

    jsr disable_rendering

    jsr wait_vblank
    jsr wait_vblank

    lda #$00
    tax
clear_ram:
    sta $0000,x
    sta $0100,x
    sta $0200,x
    sta $0300,x
    sta $0400,x
    sta $0500,x
    sta $0600,x
    sta $0700,x
    inx
    bne clear_ram

    jsr mapper69_init

    jsr init_apu

    jsr upload_font
    jsr setup_palette
    jsr clear_nametable
    jsr print_song_info

    jsr start_song

    jsr enable_rendering

    jmp main_loop
.endproc

; See core/main.s's main_loop - identical.
.proc main_loop
loop:
    lda track_changed
    beq loop
    jsr handle_track_switch
    jmp loop
.endproc

; See core/main.s's nmi_handler - identical except it calls this target's own
; call_nsf_play (below) instead of Mapper 31's RAMCODE version.
.proc nmi_handler
    pha
    txa
    pha
    tya
    pha

    lda #$00
    sta OAMADDR

    lda status_changed
    beq check_timer_redraw
    lda #$00
    sta status_changed
    jsr draw_status
    jsr enable_rendering
check_timer_redraw:
    lda timer_changed
    beq redraw_done
    lda #$00
    sta timer_changed
    jsr draw_timer
    jsr enable_rendering
redraw_done:

    ; NMI off while Play runs, so it can't be re-entered when Play overruns
    ; the frame - see core/main.s.
    lda #PPUCTRL_NMI_OFF
    sta PPUCTRL

    lda player_state
    cmp #PLAYER_PLAYING
    bne skip_play
    jsr call_nsf_play
skip_play:
    jsr read_controller
    jsr check_start_button
    jsr check_left_button
    jsr check_right_button

    lda controller_state
    sta controller_prev

    lda player_state
    cmp #PLAYER_PLAYING
    bne timer_tick_done

    inc timer_frames
    lda timer_frames
    cmp #60
    bne timer_tick_done
    lda #$00
    sta timer_frames
    inc timer_seconds
    lda timer_seconds
    cmp #60
    bne timer_second_ticked
    lda #$00
    sta timer_seconds
    inc timer_minutes
timer_second_ticked:
    lda #$01
    sta timer_changed
timer_tick_done:

    ; PPUSTATUS read: drop a vblank missed while busy, see core/main.s.
    bit PPUSTATUS
    lda #(PPUCTRL_NMI_OFF | PPUCTRL_NMI)
    sta PPUCTRL

    pla
    tay
    pla
    tax
    pla

    rti
.endproc

.proc irq_handler
    rti
.endproc

; Calls NSF_INIT_ADDR with A/X/Y taken from nsf_init_a/x/y (init_current_song,
; song.s). No register-7-style swap-and-restore here, unlike Mapper 31's
; RAMCODE version - see this file's own header comment for why Mapper 69
; doesn't need or support one. Runs from ROM (this driver's own fixed
; $E000-$FFFF bank), not RAM: nothing here ever bankswitches that bank away,
; so - unlike Mapper 31 - staying reachable via JSR/RTS mid-call is never a
; concern.
;
; Re-runs mapper69_init first, every time - see its own comment (mapper69_s5b.s)
; for why.
.export call_nsf_init
.proc call_nsf_init
    jsr mapper69_init
    lda nsf_init_a
    ldx nsf_init_x
    ldy nsf_init_y
    jmp NSF_INIT_ADDR
.endproc

; Calls NSF_PLAY_ADDR (no arguments, per the NSF spec's Play calling
; convention). Same "runs safely from ROM" reasoning as call_nsf_init above.
.export call_nsf_play
call_nsf_play = NSF_PLAY_ADDR

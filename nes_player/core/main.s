; NSF2NES player - entry point for the Mapper 31 (plain 2A03, no expansion
; audio) target.
;
; Boots straight into NSF_STARTING_SONG and plays it via NMI-driven calls to
; NSF_PLAY_ADDR. Start/Select on controller 1 switch to the next/previous
; track (wrapping at NSF_TOTAL_SONGS) by re-calling NSF_INIT_ADDR - there is
; no on-screen UI yet (rendering stays off), this is audio-only. See
; README.md "How it works".

.include "../mappers/mapper31.inc"
.include "song.inc"

BTN_SELECT = $20
BTN_START  = $10

.segment "HEADER"
    .byte "NES", $1A       ; iNES magic
    .byte 2                 ; PRG-ROM: 2 x 16KB = 32KB (dev scaffold size;
                             ; NSF2NES sizes this per NSF file at conversion time)
    .byte 0                 ; CHR-ROM: 0 units = CHR RAM
    .byte $F1                ; flags6: mapper low nibble = 15 (mapper 31), vertical mirroring
    .byte $10                ; flags7: mapper high nibble = 1 (mapper 31)
    .byte 0, 0, 0, 0, 0, 0, 0, 0 ; padding

.segment "VECTORS"
    .addr nmi_handler
    .addr reset_handler
    .addr irq_handler

.segment "ZEROPAGE"
current_song:     .res 1
controller_state:  .res 1
controller_prev:   .res 1

.segment "CODE"

.proc reset_handler
    sei
    cld
    ldx #$FF
    txs

    lda #$00
    sta $2000               ; NMI off
    sta $2001               ; rendering off

    ; Wait for two vblanks so the PPU has stabilized.
:   bit $2002
    bpl :-
:   bit $2002
    bpl :-

    ; Clear CPU RAM ($0000-$07FF), including the zero page above.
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

    jsr mapper31_init

    lda #$0F
    sta $4015                ; enable pulse 1/2, triangle, noise
    lda #$40
    sta $4017                ; disable APU frame IRQ

    lda #NSF_STARTING_SONG
    sta current_song
    jsr init_current_song

    lda #$80
    sta $2000                ; NMI on - NSF_PLAY_ADDR now runs once per frame

forever:
    jmp forever
.endproc

.proc nmi_handler
    jsr NSF_PLAY_ADDR
    jsr read_controller

    lda controller_state
    and #BTN_START
    beq check_select
    lda controller_prev
    and #BTN_START
    bne check_select
    jsr next_track

check_select:
    lda controller_state
    and #BTN_SELECT
    beq done_input
    lda controller_prev
    and #BTN_SELECT
    bne done_input
    jsr prev_track

done_input:
    lda controller_state
    sta controller_prev

    rti
.endproc

.proc irq_handler
    rti
.endproc

; Standard controller 1 read (A, B, Select, Start, Up, Down, Left, Right,
; MSB first) into controller_state.
.proc read_controller
    lda #$01
    sta $4016
    lda #$00
    sta $4016
    ldx #8
loop:
    lda $4016
    lsr a
    rol controller_state
    dex
    bne loop
    rts
.endproc

.proc next_track
    ldy current_song
    iny
    cpy #(NSF_TOTAL_SONGS + 1)
    bne store
    ldy #1
store:
    sty current_song
    jmp init_current_song
.endproc

.proc prev_track
    ldy current_song
    dey
    bne store
    ldy #NSF_TOTAL_SONGS
store:
    sty current_song
    jmp init_current_song
.endproc

; Calls NSF_INIT_ADDR for current_song (converting it to the zero-based
; song number the NSF Init routine expects).
.proc init_current_song
    lda current_song
    sec
    sbc #1
    ldx #$00                  ; region: 0 = NTSC
    ldy #$00
    jsr NSF_INIT_ADDR
    rts
.endproc

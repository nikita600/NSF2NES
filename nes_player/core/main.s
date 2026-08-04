; NSF2NES player - entry point for the Mapper 31 (plain 2A03, no expansion
; audio) target.
;
; This build calls a real NSF's Init/Play routines once per frame - it is a
; hand-wired milestone build (song.inc below is a checked-in test fixture,
; not generated) proving the reset/NMI/mapper31 driver logic works before
; NSF2NES.Cli automates it. See README.md "How it works".

.include "../mappers/mapper31.inc"
.include "song.inc"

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

    ; Clear CPU RAM ($0000-$07FF).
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

    lda #(NSF_STARTING_SONG - 1) ; NSF Init wants the song number zero-based
    ldx #$00                      ; region: 0 = NTSC
    ldy #$00
    jsr NSF_INIT_ADDR

    lda #$80
    sta $2000                ; NMI on - NSF_PLAY_ADDR now runs once per frame

forever:
    jmp forever
.endproc

.proc nmi_handler
    jsr NSF_PLAY_ADDR
    rti
.endproc

.proc irq_handler
    rti
.endproc

; NSF2NES player - entry point for the Mapper 31 (plain 2A03, no expansion
; audio) target.
;
; This is a development scaffold: iNES header, CPU vectors, and RESET/NMI/IRQ
; handler stubs. It boots and sits in an infinite loop - it does not call
; into an NSF yet. See mappers/mapper31.s and README.md for the overall plan.

.include "../mappers/mapper31.inc"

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

    ; TODO: PPU warm-up (two vblank waits), PPU/APU init, mapper31_init,
    ; then call the NSF Init routine for the starting song.
:   bit $2002
    bpl :-

forever:
    jmp forever
.endproc

.proc nmi_handler
    ; TODO: call the NSF Play routine once per frame, then update the menu/UI.
    rti
.endproc

.proc irq_handler
    rti
.endproc

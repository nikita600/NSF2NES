; Decimal-conversion domain: byte-to-ASCII-digits formatting for the track
; counter (see song.s draw_track_number). ascii_to_tile/PPUDATA come from
; ppu.s.

.include "ppu_regs.inc"

.importzp dec100, dec10, dec1
.import ascii_to_tile

.export print_decimal

.segment "CODE"

; Converts A (0-255) to decimal and prints it at the PPU address already set
; via ppu_goto - the hundreds digit is skipped when zero, matching how
; draw_track_number's "current/total" pair should look (no leading zero).
.proc print_decimal
    jsr byte_to_decimal
    lda dec100
    cmp #'0'
    beq no_hundreds
    jsr ascii_to_tile
    sta PPUDATA
no_hundreds:
    lda dec10
    jsr ascii_to_tile
    sta PPUDATA
    lda dec1
    jsr ascii_to_tile
    sta PPUDATA
    rts
.endproc

; Converts A (0-255) into three ASCII decimal digits (dec100/dec10/dec1).
.proc byte_to_decimal
    ldx #0
hundreds:
    cmp #100
    bcc hundreds_done
    sbc #100
    inx
    jmp hundreds
hundreds_done:
    stx dec100

    ldx #0
tens:
    cmp #10
    bcc tens_done
    sbc #10
    inx
    jmp tens
tens_done:
    stx dec10
    sta dec1

    lda dec100
    ora #'0'
    sta dec100
    lda dec10
    ora #'0'
    sta dec10
    lda dec1
    ora #'0'
    sta dec1
    rts
.endproc

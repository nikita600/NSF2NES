; PPU domain: screen/rendering primitives shared by main.s (boot sequence)
; and song.s (song info / track number display). See main.s for the overall
; boot sequence and README.md "How it works".

.include "../res/font.inc"

.importzp str_ptr_lo, str_ptr_hi, nt_lo, nt_hi

.export disable_rendering, wait_vblank, enable_rendering, reset_scroll
.export ppu_goto, print_string, ascii_to_tile
.export upload_font, setup_palette, clear_nametable

.segment "CODE"

; Turns off NMI and rendering. Needed before reset_handler's vblank wait
; runs - NMI must be off since nmi_handler isn't ready to run yet (RAMCODE
; isn't copied, current_song isn't set), and rendering must be off before
; any PPU setup touches $2006/$2007.
.proc disable_rendering
    lda #$00
    sta $2000
    sta $2001
    rts
.endproc

; Polls $2002 until the vblank flag (bit 7) is set.
.proc wait_vblank
:   bit $2002
    bpl :-
    rts
.endproc

.proc enable_rendering
    lda #$0A
    sta $2001                ; rendering on - background only, no sprites (OAM
                               ; is never initialized, so leaving sprites
                               ; enabled draws garbage from power-on OAM state)
    lda #$80
    sta $2000                ; NMI on - NSF_PLAY_ADDR now runs once per frame
                               ; via nmi_handler (main.s) - see its file
                               ; header comment.
    rts
.endproc

; $2005 (scroll) and $2006 (VRAM address) share the same internal PPU
; latches: whatever address ppu_goto last set becomes the scroll position
; once rendering starts, unless this runs afterwards to reset it to (0,0).
; Must be called after all $2006/$2007 use and before enabling rendering.
.proc reset_scroll
    lda #$00
    sta $2005
    sta $2005
    rts
.endproc

; Sets the PPU address (via $2006) to nametable row A, column X.
.proc ppu_goto
    sta nt_lo
    lda #$00
    sta nt_hi
    ldy #5                     ; nt = row * 32
:   asl nt_lo
    rol nt_hi
    dey
    bne :-

    txa
    clc
    adc nt_lo
    sta nt_lo
    lda nt_hi
    adc #$00
    sta nt_hi

    lda nt_hi                  ; nt += $2000 (base's low byte is 0)
    clc
    adc #$20
    sta $2006
    lda nt_lo
    sta $2006
    rts
.endproc

; Prints the null-terminated string at (str_ptr_lo/hi) starting at the PPU
; address already set via ppu_goto. Must run with rendering off or during
; vblank.
.proc print_string
    ldy #0
loop:
    lda (str_ptr_lo),y
    beq done
    jsr ascii_to_tile
    sta $2007
    iny
    bne loop
done:
    rts
.endproc

; Converts a raw ASCII byte in A to a font_chr tile index: lowercase folds
; to uppercase, anything outside the font's $20-$5A range becomes a blank
; (tile 0, space).
.proc ascii_to_tile
    cmp #'a'
    bcc no_fold
    cmp #('z' + 1)
    bcs no_fold
    sec
    sbc #$20
no_fold:
    cmp #$20
    bcc unsupported
    cmp #($5A + 1)
    bcs unsupported
    sec
    sbc #$20
    rts
unsupported:
    lda #0
    rts
.endproc

; Copies the font (see res/font.s, res/font.inc) into PPU pattern table 0
; ($0000-$0FFF) - CHR is RAM (see the iNES header's CHR-ROM size of 0), so
; it must be uploaded by the CPU before anything is visible.
.proc upload_font
    lda #$00
    sta $2006
    lda #$00
    sta $2006

    lda #<font_chr
    sta str_ptr_lo
    lda #>font_chr
    sta str_ptr_hi

    ldx #(FONT_SIZE / 256)
    ldy #0
page_loop:
    lda (str_ptr_lo),y
    sta $2007
    iny
    bne page_loop
    inc str_ptr_hi
    dex
    bne page_loop
    rts
.endproc

; Background palette 0: entry 0 (universal background) black, entry 1
; (the font's "on" pixels) white. Entries 2-3 and all other palettes are
; unused - the font is monochrome and nothing else is drawn.
.proc setup_palette
    lda #$3F
    sta $2006
    lda #$00
    sta $2006

    lda #$0F
    sta $2007
    lda #$30
    sta $2007
    lda #$30
    sta $2007
    lda #$30
    sta $2007
    rts
.endproc

; Fills nametable 0 and its attribute table ($2000-$23FF, 1024 bytes) with
; tile 0 (space - see res/font.s) / attribute 0 (palette 0), both of which
; are the desired blank state, so one plain fill covers both.
.proc clear_nametable
    lda #$20
    sta $2006
    lda #$00
    sta $2006

    lda #$00
    ldx #4
    ldy #0
page_loop:
    sta $2007
    iny
    bne page_loop
    dex
    bne page_loop
    rts
.endproc

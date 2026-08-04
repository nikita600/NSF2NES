; NSF2NES player - entry point for the Mapper 31 (plain 2A03, no expansion
; audio) target.
;
; Boots into a static "Now Playing" screen (song name / artist / copyright /
; track number) and plays NSF_STARTING_SONG via NMI-driven calls to
; NSF_PLAY_ADDR. Start/Select on controller 1 switch to the next/previous
; track (wrapping at NSF_TOTAL_SONGS), re-calling NSF_INIT_ADDR and
; redrawing the track number - song name/artist/copyright never change,
; since the NSF header only has one of each for the whole file. See
; README.md "How it works".
;
; Known cosmetic issue: switching tracks causes a brief one-frame screen
; tear, since the redraw below runs in forced blank triggered from the main
; loop (not vblank-synced). Fixing that without reintroducing worse PPU
; corruption (writing from NMI overran the vblank budget - see git history)
; needs more care than a quick pass; leaving it for now.

.include "../mappers/mapper31.inc"
.include "../res/font.inc"
.include "song.inc"

BTN_SELECT = $20
BTN_START  = $10

TRACK_ROW = 17
TEXT_COL  = 2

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
track_changed:     .res 1
controller_state:  .res 1
controller_prev:   .res 1
str_ptr_lo:        .res 1
str_ptr_hi:        .res 1
nt_lo:             .res 1
nt_hi:             .res 1
dec100:            .res 1
dec10:             .res 1
dec1:              .res 1

.segment "CODE"

track_label: .byte "TRACK ", 0

.proc reset_handler
    sei
    cld
    ldx #$FF
    txs

    lda #$00
    sta $2000               ; NMI off
    sta $2001               ; rendering off

    ; Wait for two vblanks so the PPU has stabilized. These $2002 reads also
    ; reset the $2006/$2005 address-latch toggle - every $2006 write below,
    ; here and in NMI, is a consistent hi/lo pair, so it never needs
    ; resetting again after this.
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

    jsr upload_font
    jsr setup_palette
    jsr clear_nametable

    lda #10
    ldx #TEXT_COL
    jsr ppu_goto
    lda #<song_name_str
    sta str_ptr_lo
    lda #>song_name_str
    sta str_ptr_hi
    jsr print_string

    lda #12
    ldx #TEXT_COL
    jsr ppu_goto
    lda #<artist_str
    sta str_ptr_lo
    lda #>artist_str
    sta str_ptr_hi
    jsr print_string

    lda #14
    ldx #TEXT_COL
    jsr ppu_goto
    lda #<copyright_str
    sta str_ptr_lo
    lda #>copyright_str
    sta str_ptr_hi
    jsr print_string

    lda #NSF_STARTING_SONG
    sta current_song
    jsr init_current_song
    jsr reset_scroll

    lda #$0A
    sta $2001                ; rendering on - background only, no sprites (OAM
                               ; is never initialized, so leaving sprites
                               ; enabled draws garbage from power-on OAM state)
    lda #$80
    sta $2000                ; NMI on - NSF_PLAY_ADDR now runs once per frame

; NSF_INIT_ADDR (game code, unknown/uncontrolled running time) and the PPU
; writes in init_current_song must not run inside the NMI handler once
; rendering is on: they could easily miss the ~2273-cycle vblank window and
; corrupt the picture by writing mid-scanline. So NMI only ever sets
; track_changed (see next_track/prev_track); the actual track switch happens
; here, in forced blank, where there's no timing budget to miss.
forever:
    lda track_changed
    beq forever
    lda #$00
    sta track_changed
    lda #$00
    sta $2001                ; forced blank for the duration of the switch
    jsr init_current_song
    jsr reset_scroll
    lda #$0A
    sta $2001                ; rendering back on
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

; Both procs below only touch current_song and track_changed - cheap and
; fast, safe to call from inside the NMI handler. See "forever" in
; reset_handler for why the actual switch (NSF_INIT_ADDR + redraw) is not
; done here.
.proc next_track
    ldy current_song
    iny
    cpy #(NSF_TOTAL_SONGS + 1)
    bne store
    ldy #1
store:
    sty current_song
    lda #1
    sta track_changed
    rts
.endproc

.proc prev_track
    ldy current_song
    dey
    bne store
    ldy #NSF_TOTAL_SONGS
store:
    sty current_song
    lda #1
    sta track_changed
    rts
.endproc

; Calls NSF_INIT_ADDR for current_song (converting it to the zero-based
; song number the NSF Init routine expects) and redraws the track number.
.proc init_current_song
    lda current_song
    sec
    sbc #1
    ldx #$00                  ; region: 0 = NTSC
    ldy #$00
    jsr NSF_INIT_ADDR
    jmp draw_track_number
.endproc

.proc draw_track_number
    lda #TRACK_ROW
    ldx #TEXT_COL
    jsr ppu_goto

    lda #<track_label
    sta str_ptr_lo
    lda #>track_label
    sta str_ptr_hi
    jsr print_string

    lda current_song
    jsr byte_to_decimal
    lda dec100
    cmp #'0'
    beq no_hundreds
    jsr ascii_to_tile
    sta $2007
no_hundreds:
    lda dec10
    jsr ascii_to_tile
    sta $2007
    lda dec1
    jsr ascii_to_tile
    sta $2007

    lda #'/'
    jsr ascii_to_tile
    sta $2007

    lda #NSF_TOTAL_SONGS
    jsr byte_to_decimal
    lda dec100
    cmp #'0'
    beq no_hundreds2
    jsr ascii_to_tile
    sta $2007
no_hundreds2:
    lda dec10
    jsr ascii_to_tile
    sta $2007
    lda dec1
    jsr ascii_to_tile
    sta $2007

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

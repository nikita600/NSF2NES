; PPU domain: screen/rendering primitives shared by main.s (boot sequence)
; and song.s (song info / track number display). See main.s for the overall
; boot sequence and README.md "How it works".

.include "../res/font.inc"
.include "../res/image.inc"
.include "ppu_regs.inc"

.importzp str_ptr_lo, str_ptr_hi, nt_lo, nt_hi
.import image_row
.import attr_block_row, attr_block_col, attr_screen_row, attr_screen_col
.import attr_lo, attr_quadrant, attr_byte
.importzp NSF_IMAGE_BANK, NSF_IMAGE_SPR_BANK
.import nsf_bankswitch_init
.import screen_ctrl

.export disable_rendering, wait_vblank, enable_rendering, show_rendering
.export ppu_goto, print_string, ascii_to_tile
.export upload_font, setup_palette, clear_nametable, upload_image
.export set_ppu_ctrl
.exportzp PPUCTRL_NMI_OFF

; Screen position (in tiles) of the optional --image PNG (see
; NSF2NES.Core/ImageIncGenerator.cs) - 16x16 tiles (128x128px), nudged 1 row
; above dead-center (exact math center is (32-16)/2=8 columns, (30-16)/2=7
; rows) so there's 7 rows above the image and 7 below instead of 8/6.
;
; IMAGE_ROW may be odd. NES attribute (palette) blocks are 2x2 tiles on a
; grid rooted at the nametable origin, so png2chr is told to lay its palette
; blocks on that same screen grid (Options.BlockOffsetY = IMAGE_ROW & 1):
; image_attr then has IMAGE_ATTR_ROWS block rows starting at screen row
; IMAGE_ATTR_ROW0. With IMAGE_ROW=7 that is 9 rows covering screen rows
; 6-23; rows 6 and 23 hold no image tiles, only blank backdrop.
;
; IMAGE_COL must independently match ImageIncGenerator.cs's ImageCol (sprite
; OAM coordinates are computed there in C#, not derived at assembly time) -
; the two drifting apart shifts the sprite layer sideways relative to the
; background tiles it's meant to sit on top of. IMAGE_ROW has the same
; C#/asm-must-match requirement, for the same reason (BuildOam's screenY).
;
; song.s's song/artist/copyright text lives in rows 1/3/5 (top) and
; TRACK/TIME in rows 26/28 (bottom-center) - both comfortably outside this
; image's rows 7-22, so there's no text/image collision risk at all
; (unlike the old right-center placement, which shared rows with the text
; block and depended on header fields staying short).
IMAGE_ROW = 7
IMAGE_COL = 8
IMAGE_ATTR_ROW0 = IMAGE_ROW & $FE
IMAGE_ATTR_ROWS = (IMAGE_ROW + 16 + 1) / 2 - IMAGE_ROW / 2

; Mask table for upload_image's attribute read-modify-write loop below,
; indexed by quadrant (0=top-left, 1=top-right, 2=bottom-left, 3=bottom-right
; of a hardware attribute byte's 4 2x2-tile blocks) - clears just that
; block's 2-bit palette field (bits 0-1/2-3/4-5/6-7 respectively) so the
; other 3 blocks' fields, which may belong to unrelated on-screen content,
; survive the write untouched.
attr_mask_table: .byte %11111100, %11110011, %11001111, %00111111

; The non-NMI bits of PPUCTRL, used whenever a caller needs NMI off but must
; preserve bit 3 (sprite pattern table select, $1000 when the --image PNG has
; a sprite layer - see enable_rendering below): callers that need NMI
; temporarily off (handle_track_switch, song.s; main_loop's timer-tick
; branch, main.s) used to just pass a bare $00 to set_ppu_ctrl, which - back
; when this player only ever used pattern table 0 for everything - had no
; visible effect on bit 3/4 either way. Once sprites started using table 1,
; that same bare-$00 write flipped sprite fetches to the WRONG table (0) for
; however long NMI stayed off, which - if that window overlapped active
; rendering rather than vblank - showed as sprite corruption for the rest of
; that frame. PPUCTRL_NMI_OFF is the fix: same bits enable_rendering would
; restore, just with bit 7 (NMI) forced off instead of on.
.if IMAGE_TILE_COUNT = 0
PPUCTRL_NMI_OFF = $00
.else
PPUCTRL_NMI_OFF = $08
.endif

; Sets PPUCTRL ($2000) to A. Callers that want NMI off but otherwise-normal
; rendering bits should pass PPUCTRL_NMI_OFF, not a bare $00 - see the
; comment on it above for why.
.proc set_ppu_ctrl
    sta PPUCTRL
    rts
.endproc

; Turns off NMI and rendering. Needed before reset_handler's vblank wait
; runs - NMI must be off since nmi_handler isn't ready to run yet (RAMCODE
; isn't copied, current_song isn't set), and rendering must be off before
; any PPU setup touches PPUADDR/PPUDATA.
.proc disable_rendering
    lda #$00
    jsr set_ppu_ctrl
    sta PPUMASK
    rts
.endproc

; Waits for the next vblank *onset* (PPUSTATUS bit 7 going from clear to
; set), not just "vblank happens to be active right now": if bit 7 is
; already set when this starts, a plain "wait until set" returns
; immediately, with however little of the vblank window happens to be left
; - not enough margin for a caller that needs close to the full ~2273-cycle
; budget. init_current_song (song.s) calls this before its own PPU writes
; for exactly that reason - the two-phase wait (clear, then set) guarantees
; a freshly-started vblank instead of a possibly-already-half-spent one.
;
; This costs up to a full frame of NMI-off stall in the worst case (bit 7
; already set means waiting out the rest of THIS vblank, all of active
; rendering, and into the NEXT one) - main_loop's check_status/check_timer
; branches (main.s) pay it once a second for the elapsed-time redraw alone,
; audible as a brief stutter (NMI off, so call_nsf_play doesn't run for
; however long the wait lasts). A "if bit 7's already set, skip the wait"
; shortcut was tried there and reverted: it assumed being reached right
; after the NMI that set the redraw flag meant bit 7 being set implied
; *enough* vblank was still left, but call_nsf_play's own cost (nmi_handler,
; main.s) is unbounded - on a frame where it ate most of the budget before
; nmi_handler got around to setting the flag, only a handful of cycles
; could be left by the time this runs, nowhere near enough to draw into,
; and the shortcut had no way to tell the difference. That showed up as an
; intermittent scroll tear with no fixed pattern. There is no cheap way to
; know how much of the current vblank is actually left short of a real
; cycle count, which the 6502 can't do either - the two-phase wait below is
; the only version of this that's actually safe.
.proc wait_vblank
:   bit PPUSTATUS
    bmi :-
:   bit PPUSTATUS
    bpl :-
    rts
.endproc

; Not a .proc: the sprite bits below need to check IMAGE_TILE_COUNT (from the
; generated res/image.inc, see upload_image further down) via .if, which - as
; documented on call_nsf_play (core/main.s) and upload_image below - ca65 can
; only evaluate against a same-file "=" constant from OUTSIDE a .proc's
; nested scope.
enable_rendering:
; screen_ctrl (scope.s, a dummy 0 on Mapper 69) adds the PPUCTRL bits of
; the currently selected screen; the oscilloscope screen also hides sprites.
    jsr show_rendering
.if IMAGE_TILE_COUNT = 0
    lda #$80
    ora screen_ctrl
    jsr set_ppu_ctrl          ; NMI on - NSF_PLAY_ADDR now runs once per frame
                               ; via nmi_handler (main.s) - see its file
                               ; header comment.
.else
    lda #$88
    ora screen_ctrl
    jsr set_ppu_ctrl          ; NMI on (bit 7, as above) + sprite pattern
                               ; table select = $1000 (bit 3) - the image's
                               ; sprite tiles live there (upload_image),
                               ; entirely separate from the background
                               ; pattern table ($0000: font + bg image tiles).
.endif
    rts

; The PPUMASK half of enable_rendering: rendering back on for the selected
; screen, PPUCTRL (and so NMI) untouched. init_current_song (song.s) uses it
; alone to show the screen again while NMI must stay off.
show_rendering:
.if IMAGE_TILE_COUNT = 0
    lda #$0A                  ; background only, no sprites (OAM is never
                               ; initialized, so leaving sprites enabled
                               ; draws garbage from power-on OAM state)
.else
    lda screen_ctrl
    beq :+
    lda #$0A                  ; oscilloscope screen: background only
    bne :++
:   lda #$1A                  ; background AND sprites: the --image PNG's
                               ; sprite layer (upload_image below) loaded real
                               ; OAM data, so it's now safe to show sprites
                               ; (nothing else in this player uses them).
:
.endif
    sta PPUMASK
    rts

; Sets the PPU VRAM address (via PPUADDR) to A (high byte) : X (low byte),
; then writes PPUSCROLL=(0,0). Per NESDev
; (https://www.nesdev.org/wiki/PPU_scrolling), PPUADDR shares its internal
; write latch ("t") with PPUSCROLL: a PPUADDR write leaves t holding a raw
; VRAM address - which decodes, under PPUSCROLL's coarse-X/Y and fine-X/Y
; bit-field interpretation of that same register, to "scrolled to wherever
; we just pointed PPUDATA" instead of (0,0) - and it stays that way until
; something reasserts it. Rendering's own periodic t->v resyncs (dot 257 /
; dots 280-304, while enabled) would then pick that up, which is what a
; stray PPUADDR write with nothing reasserted after it turns into a visible
; scroll jump once rendering resumes. Reasserting (0,0) here, right after
; PPUADDR, is what prevents that.
;
; Does NOT also write PPUCTRL: an earlier version did, to cover PPUCTRL's
; own nametable-select bits (also part of "t") the same way - redundant
; here, since those bits are already correct without it (every PPUADDR
; write in this file targets nametable 0, so t's nametable-select bits are
; already 0 as a side effect of the raw address itself; PPUSCROLL's writes
; above don't touch them). That PPUCTRL write was also actively dangerous:
; a version of this codebase briefly called set_vram_addr (via
; draw_track_number) from inside nmi_handler, and unconditionally writing
; PPUCTRL=$00 there cleared bit 7 (NMI enable) mid-NMI - after that rti, NMI
; never fired again, freezing the whole player on the first track switch.
;
; Calling this from inside nmi_handler is safe now that it doesn't touch
; PPUCTRL at all - draw_status/draw_timer (song.s) do it, via ppu_goto, from
; the very top of nmi_handler (main.s), before call_nsf_play - but ONLY from
; there. Anywhere later in nmi_handler, or from draw_track_number (still
; run from main_loop, song.s's handle_track_switch), calling this is exactly
; as dangerous as ever: nmi_handler's ~2273-cycle vblank budget is shared
; with call_nsf_play, whose own cost is unbounded (arbitrary ripped audio
; code) - a call reached AFTER call_nsf_play has no guarantee any of that
; budget is still left, and this proc's PPUDATA writes corrupt the picture
; if they land mid-scanline while actively rendering. The guarantee
; nmi_handler's redraw block relies on - being reached BEFORE call_nsf_play,
; so nothing has touched the budget yet - is exactly what draw_track_number
; can't get: it's reached after call_nsf_init, whose own cost is just as
; unbounded, so main.s's nmi_handler comment and handle_track_switch
; (song.s) still apply to it unchanged.
;
; (0,0) is hardcoded, deliberately not read back from a cached "last
; requested" value in zero page: a cache living in zero page across a
; call_nsf_init/call_nsf_play call isn't safe here - the ripped NSF's own
; code has no reserved zero-page range of its own and can, and sometimes
; does, write to whatever low addresses this player uses for its own
; bookkeeping (see nsf_init_a/x/y in main.s for the same issue). An earlier
; version of this cached the value instead; NSF_INIT_ADDR clobbering that
; cache between being written and being replayed here is what caused a
; track-switch scroll jump before that.
;
; Also forces PPUMASK off first: this is the one gateway every PPUADDR/
; PPUDATA write in this file goes through (callers always set the address
; here, then write PPUDATA in a loop right after), and those writes corrupt
; the picture if they land mid-scanline while actively rendering. Making
; that safe here, once, means callers (draw_track_number in particular)
; don't have to blank the whole track switch, just the brief moment they
; actually touch VRAM - see handle_track_switch (song.s). NOT applied to
; set_ppu_ctrl: enable_rendering calls set_ppu_ctrl to turn NMI on right
; after turning PPUMASK on, and forcing PPUMASK off in there too would
; immediately undo that.
.proc set_vram_addr
    pha                        ; save the hi byte - about to clobber A
    lda #$00
    sta PPUMASK
    pla
    sta PPUADDR
    stx PPUADDR
    lda #$00
    sta PPUSCROLL
    sta PPUSCROLL
    rts
.endproc

; Sets the PPU address (via PPUADDR) to nametable row A, column X.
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

    lda nt_hi                  ; nt += nametable 0's base VRAM address $2000
                               ; (not to be confused with PPUCTRL, the
                               ; CPU-side register at the same number -
                               ; base's low byte is 0)
    clc
    adc #$20
    ldx nt_lo
    jsr set_vram_addr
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
    sta PPUDATA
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
    ldx #$00
    jsr set_vram_addr

    lda #<font_chr
    sta str_ptr_lo
    lda #>font_chr
    sta str_ptr_hi

    ldx #(FONT_SIZE / 256)
    ldy #0
page_loop:
    lda (str_ptr_lo),y
    sta PPUDATA
    iny
    bne page_loop
    inc str_ptr_hi
    dex
    bne page_loop
    rts
.endproc

; Uploads the optional --image PNG (NSF2NES.Cli, converted by
; NSF2NES.Core/ImageIncGenerator.cs via NSF2NES.Png2Chr) centered on the
; screen (IMAGE_ROW/IMAGE_COL above) - a no-op when no image was supplied for
; this build (IMAGE_TILE_COUNT = 0, set in the generated res/image.inc), so
; it's always safe to call unconditionally.
;
; Two layers, background then sprites, same upload pattern throughout as
; upload_font/setup_palette/clear_nametable:
;  - Background CHR: image_chr into pattern table tiles $40+ (right after the
;    font's 64 tiles) - padded to whole 256-byte pages (IMAGE_CHR_PAGES) so
;    the upload loop can page like upload_font instead of tracking a partial
;    final page.
;  - Background palette: image_pal, an 11-byte burst from $3F05 covering
;    background palettes 1-3 (palette 0 is the fixed gray text palette,
;    setup_palette, which the image can also use) - see NSF2NES.Core/ImageIncGenerator.cs (BuildBgPalette)
;    for why 11 bytes of real data land correctly despite the $3Fx0 mirror
;    bytes in between.
;  - Nametable + attributes: image_nt (16x16 tiles) and image_attr (the 4x4
;    attribute cells those tiles fall into) - see ImageIncGenerator.cs
;    (BuildAttributes) for the row/col -> attribute-byte math.
;  - Sprite CHR: image_spr_chr into pattern table 1 ($1000, see
;    enable_rendering above) - only present if png2chr's second pass actually
;    used any (IMAGE_SPR_CHR_PAGES, can be 0 even with a valid image).
;  - Sprite palette: image_spr_pal, the same burst trick as the background
;    palette but 15 bytes from $3F11 (see ImageIncGenerator.cs,
;    BuildSprPalette) - sprites don't share a palette with the font, so all 4
;    are available.
;  - OAM: image_oam, always the full 256 bytes (BuildOam) - see the OAM
;    upload below for why this one is unconditional within this branch.
; Not a .proc: ca65's .if can't see a file-scope "=" constant (IMAGE_TILE_COUNT,
; from res/image.inc above) from inside a .proc's nested scope ("Constant
; expression expected") - same restriction documented on call_nsf_play,
; core/main.s. Local labels below are plain globals instead of proc-scoped,
; but their names are unique in this file so that's safe.
upload_image:
.if IMAGE_TILE_COUNT = 0
    rts
.else
    ; image_chr/nt/attr/pal/spr_chr/spr_pal/oam (res/image.s) all live in
    ; their own dedicated ROM bank (IMAGEDATA/IMAGEBANK, see
    ; NSF2NES.Core/Mapper31CfgGenerator.cs Generate hasImage), not in this
    ; CODE bank - too much data for the 4KB driver bank to also hold
    ; alongside the player's own code. Reached through Mapper 31 bank-select
    ; register 6 ($5FFE, CPU slot $E000-$EFFF) - safe to repurpose
    ; temporarily here because nothing else in this player ever uses that
    ; register/slot, and upload_image runs strictly before start_song
    ; (reset_handler, main.s), i.e. before the NSF's own Init/Play code -
    ; which relies on registers 0-6 - has run even once. Restored below,
    ; right before returning, though even without that the very next thing
    ; reset_handler does (start_song -> ... -> call_nsf_init, main.s RAMCODE)
    ; re-runs mapper31_init first thing anyway, which would fix it up too.
    lda #NSF_IMAGE_BANK
    sta $5FFE

    lda #$04                  ; pattern table tile $40 = $0000 + 64*16 = $0400
    ldx #$00
    jsr set_vram_addr

    lda #<image_chr
    sta str_ptr_lo
    lda #>image_chr
    sta str_ptr_hi
    ldx #IMAGE_CHR_PAGES
    ldy #0
chr_page_loop:
    lda (str_ptr_lo),y
    sta PPUDATA
    iny
    bne chr_page_loop
    inc str_ptr_hi
    dex
    bne chr_page_loop

    lda #$3F
    ldx #$05
    jsr set_vram_addr
    ldy #0
pal_loop:
    lda image_pal,y
    sta PPUDATA
    iny
    cpy #11
    bne pal_loop

    lda #$00
    sta image_row
nt_row_loop:
    lda image_row
    clc
    adc #IMAGE_ROW
    ldx #IMAGE_COL
    jsr ppu_goto

    lda image_row
    asl a
    asl a
    asl a
    asl a                      ; row * 16 = offset into image_nt
    tay
    ldx #16
nt_col_loop:
    lda image_nt,y
    sta PPUDATA
    iny
    dex
    bne nt_col_loop

    inc image_row
    lda image_row
    cmp #16
    bne nt_row_loop

    ; Attribute table: NES background palette selection has 2x2-tile
    ; granularity on a grid rooted at the nametable origin, not at the
    ; image's own top-left corner (see IMAGE_ROW above for why that matters
    ; now that IMAGE_ROW is odd) - so unlike the old whole-byte-per-cell
    ; version of this loop, each of the image's 8x8 2x2-tile blocks
    ; (image_attr, one raw palette value 0-3 per block, row-major - see
    ; ImageIncGenerator.cs BuildAttributes) can land in a DIFFERENT hardware
    ; attribute byte than its neighbors, and that byte may be shared with
    ; content outside the image. Each block is therefore written with a
    ; read-modify-write: read the byte currently in VRAM, replace only the
    ; 2-bit field this block owns (attr_mask_table, above), and write the
    ; byte back - the other fields, wherever they belong to something other
    ; than this block, survive untouched.
    lda #$00
    sta attr_block_row
attr_block_row_loop:
    lda #$00
    sta attr_block_col
attr_block_col_loop:
    ; screen_row/col: this block's top-left tile position on the real
    ; screen - blocks are 2 tiles wide/tall, so block index * 2.
    lda attr_block_row
    asl a
    clc
    adc #IMAGE_ATTR_ROW0
    sta attr_screen_row

    lda attr_block_col
    asl a
    clc
    adc #IMAGE_COL
    sta attr_screen_col

    ; attr_lo: VRAM low byte of the hardware attribute byte this block falls
    ; in - attribute table is $23C0 + cell_row*8 + cell_col, cell_row/col =
    ; screen_row/col div 4 (never carries into the high byte: the highest
    ; cell_row/col this image can reach is 5, so $C0 + 5*8 + 5 = $ED).
    lda attr_screen_row
    lsr a
    lsr a                      ; cell_row = screen_row / 4
    asl a
    asl a
    asl a                      ; cell_row * 8
    clc
    adc #$C0
    sta attr_lo
    lda attr_screen_col
    lsr a
    lsr a                      ; cell_col = screen_col / 4
    clc
    adc attr_lo
    sta attr_lo

    ; attr_quadrant: which of the attribute byte's 4 2x2-tile blocks (0=TL,
    ; 1=TR, 2=BL, 3=BR - same order as attr_mask_table and
    ; ImageIncGenerator.cs's BuildAttributes) this block owns. Bit 1 of
    ; screen_row/col selects bottom/right; isolating it with AND #$02
    ; already yields 0 or 2 for the row (exactly row_bit*2, the weight this
    ; needs), so only the column half needs the extra LSR down to 0 or 1.
    lda attr_screen_row
    and #$02
    sta attr_quadrant
    lda attr_screen_col
    and #$02
    lsr a
    clc
    adc attr_quadrant
    sta attr_quadrant

    ; Read the current byte back from VRAM. PPUDATA reads (outside palette
    ; RAM) are buffered one behind - the first read after (re)pointing
    ; PPUADDR returns stale data left over from some earlier read, while
    ; priming the buffer with THIS address's byte for the read right after
    ; (see nesdev.org/wiki/PPU_registers, "The PPUDATA read buffer"). Both
    ; reads also auto-increment PPUADDR, so it has to be re-pointed below
    ; before the write.
    lda #$23
    ldx attr_lo
    jsr set_vram_addr
    lda PPUDATA                ; dummy read - primes the buffer
    lda PPUDATA                ; the real byte already in VRAM at attr_lo
    sta attr_byte

    ; Clear this block's 2-bit field in the byte just read.
    ldy attr_quadrant
    lda attr_mask_table,y
    and attr_byte
    sta attr_byte

    ; Y = index into image_attr (block_row*8 + block_col, image_attr is
    ; 8-wide) - computed before the palette value is loaded into A below, so
    ; it isn't disturbed by that.
    lda attr_block_row
    asl a
    asl a
    asl a
    clc
    adc attr_block_col
    tay

    ; X = shift_count = quadrant*2 (0/2/4/6 bits) - computed into X, not A,
    ; before loading the palette value: the asl/tax here would otherwise
    ; clobber A right after loading it.
    lda attr_quadrant
    asl a
    tax

    lda image_attr,y
    and #$03
    cpx #$00
    beq attr_shift_done
attr_shift_loop:
    asl a
    dex
    bne attr_shift_loop
attr_shift_done:
    ora attr_byte
    sta attr_byte

    lda #$23
    ldx attr_lo
    jsr set_vram_addr
    lda attr_byte
    sta PPUDATA

    inc attr_block_col
    lda attr_block_col
    cmp #8
    beq attr_block_col_done    ; out of bne range, same trick as below
    jmp attr_block_col_loop
attr_block_col_done:

    inc attr_block_row
    lda attr_block_row
    cmp #IMAGE_ATTR_ROWS       ; bne's +/-128 range can't reach all the way
    beq attr_block_row_done    ; back to attr_block_row_loop from here - jmp
    jmp attr_block_row_loop    ; instead, gated by this inverted branch
attr_block_row_done:

    ; Sprite layer: png2chr's second pass, painted on top wherever the
    ; background alone couldn't hit the target color (up to 3 more colors
    ; per 8x8 cell via sprite priority) - see NSF2NES.Png2Chr/README.md "How
    ; it works" and ImageIncGenerator.cs's type doc comment for the
    ; color-budget math. Its data lives in a second bank (IMAGESPRDATA, see
    ; Mapper31CfgGenerator.cs), swapped into the same slot.
    lda #NSF_IMAGE_SPR_BANK
    sta $5FFE
.if IMAGE_SPR_CHR_PAGES > 0
    lda #$10                  ; sprite pattern table 1 ($1000) - entirely
    ldx #$00                  ; separate from the background's $0000, so
    jsr set_vram_addr         ; sprite tiles need no offset (cf. image_chr's
                               ; +64 above)
    lda #<image_spr_chr
    sta str_ptr_lo
    lda #>image_spr_chr
    sta str_ptr_hi
    ldx #IMAGE_SPR_CHR_PAGES
    ldy #0
spr_chr_page_loop:
    lda (str_ptr_lo),y
    sta PPUDATA
    iny
    bne spr_chr_page_loop
    inc str_ptr_hi
    dex
    bne spr_chr_page_loop
.endif

    ; Sprite palettes $3F10-$3F1F: unlike the background side, sprites don't
    ; share palette 0 with the font - see ImageIncGenerator.cs
    ; (BuildSprPalette) for why the burst starts at $3F11 and is 15 bytes.
    lda #$3F
    ldx #$11
    jsr set_vram_addr
    ldy #0
spr_pal_loop:
    lda image_spr_pal,y
    sta PPUDATA
    iny
    cpy #15
    bne spr_pal_loop

    ; OAM: direct $2003/$2004 writes, not DMA - the image is static (loaded
    ; once at boot), so DMA's per-frame speed advantage doesn't apply here.
    ; image_oam (ImageIncGenerator.cs, BuildOam) is always a full 256 bytes,
    ; unused entries $FF (off-screen), so this always leaves OAM in a fully
    ; defined state - required since enable_rendering (above) now turns
    ; sprites on whenever this branch runs.
    lda #$00
    sta OAMADDR
    lda #<image_oam
    sta str_ptr_lo
    lda #>image_oam
    sta str_ptr_hi
    ldy #0
oam_loop:
    lda (str_ptr_lo),y
    sta OAMDATA
    iny
    bne oam_loop

    lda nsf_bankswitch_init+6 ; restore register 6 - see the comment above
    sta $5FFE                 ; NSF_IMAGE_BANK for why this is safe either way

    rts
.endif

; Background palette 0: the four NES grays (black backdrop, dark gray,
; light gray, white). The font draws in color 3 (white, see
; scripts/gen_font.py); the --image PNG may use this palette as a fixed one
; (ImageIncGenerator.cs TextPalette - must match these entries).
.proc setup_palette
    lda #$3F
    ldx #$00
    jsr set_vram_addr

    lda #$0F
    sta PPUDATA
    lda #$00
    sta PPUDATA
    lda #$10
    sta PPUDATA
    lda #$30
    sta PPUDATA
    rts
.endproc

; Fills nametable 0 and its attribute table ($2000-$23FF, 1024 bytes) with
; tile 0 (space - see res/font.s) / attribute 0 (palette 0), both of which
; are the desired blank state, so one plain fill covers both.
.proc clear_nametable
    lda #$20
    ldx #$00
    jsr set_vram_addr

    lda #$00
    ldx #4
    ldy #0
page_loop:
    sta PPUDATA
    iny
    bne page_loop
    dex
    bne page_loop
    rts
.endproc

; PPU domain: screen/rendering primitives shared by main.s (boot sequence)
; and song.s (song info / track number display). See main.s for the overall
; boot sequence and README.md "How it works".

.include "../res/font.inc"
.include "../res/image.inc"
.include "ppu_regs.inc"

.importzp str_ptr_lo, str_ptr_hi, nt_lo, nt_hi, image_row

.export disable_rendering, wait_vblank, enable_rendering
.export ppu_goto, print_string, ascii_to_tile
.export upload_font, setup_palette, clear_nametable, upload_image
.export set_ppu_ctrl
.exportzp PPUCTRL_NMI_OFF

; Screen position (in tiles) of the optional --image PNG (see
; NSF2NES.Core/ImageIncGenerator.cs) - right side, vertically centered on the
; 30-row screen (rows 12-19). Both must stay multiples of 4: the
; attribute-table writes in upload_image below are hardcoded to the two
; 4-tile-row/4-tile-col cells this produces ($23DD/$23E5) - a non-multiple
; would split the image across a third attribute cell shared with whatever's
; outside the image, which those two hardcoded writes don't account for.
; IMAGE_COL must independently match ImageIncGenerator.cs's ImageCol (sprite
; OAM coordinates are computed there in C#, not derived at assembly time) -
; the two drifting apart shifts the sprite layer sideways relative to the
; background tiles it's meant to sit on top of.
;
; This row range overlaps song.s's artist/copyright/track text rows (12, 14,
; 17 - TEXT_COL=2) in the same rows, just different columns (2-19 vs 20-27):
; safe as long as those NSF header fields don't run past column 19, but
; unlike the old top-right placement (rows 0-7) this is no longer collision-
; proof against arbitrarily long header text.
IMAGE_ROW = 12
IMAGE_COL = 20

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
.if IMAGE_TILE_COUNT = 0
    lda #$0A
    sta PPUMASK               ; rendering on - background only, no sprites (OAM
                               ; is never initialized, so leaving sprites
                               ; enabled draws garbage from power-on OAM state)
    lda #$80
    jsr set_ppu_ctrl          ; NMI on - NSF_PLAY_ADDR now runs once per frame
                               ; via nmi_handler (main.s) - see its file
                               ; header comment.
.else
    lda #$1A
    sta PPUMASK               ; rendering on - background AND sprites: the
                               ; --image PNG's sprite layer (upload_image
                               ; below) loaded real OAM data, so it's now safe
                               ; to show sprites (nothing else in this player
                               ; uses them).
    lda #$88
    jsr set_ppu_ctrl          ; NMI on (bit 7, as above) + sprite pattern
                               ; table select = $1000 (bit 3) - the image's
                               ; sprite tiles live there (upload_image),
                               ; entirely separate from the background
                               ; pattern table ($0000: font + bg image tiles).
.endif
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
; That's also why this proc must NEVER be called from inside nmi_handler at
; all (see set_ppu_ctrl above and README.md): draw_track_number runs from
; main_loop instead specifically because its running time isn't bounded by
; NMI's ~2273-cycle vblank budget, which call_nsf_play (also unbounded -
; it's arbitrary ripped audio code) may already be spending most of.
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
; NSF2NES.Core/ImageIncGenerator.cs via NSF2NES.Nes2Bpp) into the top-right
; corner of the screen (IMAGE_ROW/IMAGE_COL above) - a no-op when no image
; was supplied for this build (IMAGE_TILE_COUNT = 0, set in the generated
; res/image.inc), so it's always safe to call unconditionally.
;
; Two layers, background then sprites, same upload pattern throughout as
; upload_font/setup_palette/clear_nametable:
;  - Background CHR: image_chr into pattern table tiles $40+ (right after the
;    font's 64 tiles) - padded to whole 256-byte pages (IMAGE_CHR_PAGES) so
;    the upload loop can page like upload_font instead of tracking a partial
;    final page.
;  - Background palette: image_pal, an 11-byte burst from $3F05 covering
;    background palettes 1-3 (palette 0 stays the font's black/white,
;    setup_palette) - see NSF2NES.Core/ImageIncGenerator.cs (BuildBgPalette)
;    for why 11 bytes of real data land correctly despite the $3Fx0 mirror
;    bytes in between.
;  - Nametable + attributes: image_nt (8x8 tiles) and image_attr (the 2x2
;    attribute cells those tiles fall into) - see ImageIncGenerator.cs
;    (BuildAttributes) for the row/col -> attribute-byte math.
;  - Sprite CHR: image_spr_chr into pattern table 1 ($1000, see
;    enable_rendering above) - only present if nes2bpp's second pass actually
;    used any (IMAGE_SPR_CHR_PAGES, can be 0 even with a valid image).
;  - Sprite palette: image_spr_pal, the same burst trick as the background
;    palette but 15 bytes from $3F11 (see ImageIncGenerator.cs,
;    BuildSprPalette) - sprites don't give up a palette to the font, so all 4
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
    asl a                      ; row * 8 = offset into image_nt
    tay
    ldx #8
nt_col_loop:
    lda image_nt,y
    sta PPUDATA
    iny
    dex
    bne nt_col_loop

    inc image_row
    lda image_row
    cmp #8
    bne nt_row_loop

    lda #$23                   ; attribute cells for rows 12-15 (IMAGE_ROW=12
    ldx #$DD                   ; -> ay=3): $23C0 + 3*8 + col5 (IMAGE_COL=20
    jsr set_vram_addr          ; -> col/4=5) = $23DD
    lda image_attr + 0
    sta PPUDATA
    lda image_attr + 1
    sta PPUDATA

    lda #$23                   ; attribute cells for rows 16-19 (ay=4):
    ldx #$E5                   ; $23C0 + 4*8 + col5 = $23E5
    jsr set_vram_addr
    lda image_attr + 2
    sta PPUDATA
    lda image_attr + 3
    sta PPUDATA

    ; Sprite layer: nes2bpp's second pass, painted on top wherever the
    ; background alone couldn't hit the target color (up to 3 more colors
    ; per 8x8 cell via sprite priority) - see NSF2NES.Nes2Bpp/README.md "Как
    ; это работает" and ImageIncGenerator.cs's type doc comment for the
    ; color-budget math.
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
    ; give up palette 0 to the font - see ImageIncGenerator.cs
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

    rts
.endif

; Background palette 0: entry 0 (universal background) black, entry 1
; (the font's "on" pixels) white. Entries 2-3 and all other palettes are
; unused - the font is monochrome and nothing else is drawn.
.proc setup_palette
    lda #$3F
    ldx #$00
    jsr set_vram_addr

    lda #$0F
    sta PPUDATA
    lda #$30
    sta PPUDATA
    lda #$30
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

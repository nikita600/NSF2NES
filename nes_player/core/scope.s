; Oscilloscope screen, toggled with Select (main.s). Shows one strip per 2A03
; channel, drawn from the APU register shadow (APU_SHADOW, main.s) that the
; patched NSF code keeps current - see NSF2NES.Core/ApuCapture.
;
; The screen lives in nametable 1 ($2400, free thanks to vertical mirroring)
; and uses BG pattern table 1 ($1000), so switching is just two PPUCTRL bits
; (SCREEN_SCOPE) and the main screen is never touched. Table 1 holds the
; image's sprite tiles at $00-$3F, a copy of the font at $40-$7F and the
; waveform tiles (res/scope_chr.s) from $80.
;
; Strips are not real sample plots: each is a repeating 1- or 2-tile column
; picked from the channel's duty, volume and period (octave decides how many
; cycles fit in a tile). That keeps the per-frame cost to plain nametable
; writes: scope_update picks the tiles after Play (outside vblank), and
; scope_draw writes them at the top of the next NMI (~1300 cycles, inside
; the vblank budget even before Play runs - see nmi_handler).

.include "ppu_regs.inc"
.include "../res/font.inc"
.include "../res/image.inc"
.include "../res/scope_chr.inc"

.import APU_SHADOW, ascii_to_tile
.importzp str_ptr_lo, str_ptr_hi
.import song_name_str
.importzp SONG_NAME_COL

.export scope_init, scope_update, scope_draw
.export screen_ctrl
.exportzp SCREEN_SCOPE

; PPUCTRL bits that select the scope screen: nametable 1 + BG table $1000.
SCREEN_SCOPE = $11

FONT_TILE_OFFSET = $40          ; font copy in table 1
STRIP_COL   = 6
STRIP_WIDTH = 24                ; tiles; scope_write_row is unrolled for this
STRIP_ROW0  = 6
STRIP_PITCH = 4                 ; rows between strips (2 strip + 2 gap)
LABEL_COL   = 2
CHANNELS    = 5
HEADER_ROW  = 2

.assert IMAGE_SPR_CHR_PAGES <= 4, error, "image sprite tiles overlap the scope font copy"

; In RAMCODE's RAM page, not zero page: the NSF may use any zero page byte,
; but never this page (ApuWritePatcher disables capture, and with it this
; screen, if the trace sees it touched).
.segment "BSS"
; Current PPUCTRL screen bits: 0 = main screen, SCREEN_SCOPE = scope.
; Read by enable_rendering (ppu.s) on every call.
screen_ctrl:  .res 1
; Per channel: top A, top B, bottom A, bottom B tile.
scope_tiles:  .res CHANNELS * 4
scope_frame:  .res 1
tmp_period_lo: .res 1
tmp_period_hi: .res 1
tmp_zoom:     .res 1
tmp_base:     .res 1
; upload_pulse_tiles scratch (boot only).
gen_duty:     .res 1
gen_amp:      .res 1
gen_col:      .res 1
gen_hi:       .res 1
gen_lo:       .res 1
gen_high:     .res 1
gen_edge:     .res 1
gen_y0:       .res 1
gen_yend:     .res 1
gen_axis:     .res 1

.segment "CODE"

; Boot-time setup, rendering off: font copy and waveform tiles into table 1,
; nametable 1 cleared and labelled.
.proc scope_init
    ; Font copy: table 1 tile $40 = $1400.
    lda #$14
    sta PPUADDR
    lda #$00
    sta PPUADDR
    lda #<font_chr
    sta str_ptr_lo
    lda #>font_chr
    sta str_ptr_hi
    ldx #(FONT_SIZE / 256)
    ldy #0
font_loop:
    lda (str_ptr_lo),y
    sta PPUDATA
    iny
    bne font_loop
    inc str_ptr_hi
    dex
    bne font_loop

    ; Waveform tiles: table 1 tile $80 = $1800, pulse tiles first (rebuilt
    ; from masks), then the stored ones - same order as their tile numbers.
    lda #$18
    sta PPUADDR
    lda #$00
    sta PPUADDR
    jsr upload_pulse_tiles

    ; Stored tiles are plane 1 only; plane 0 is the same bits plus the
    ; dotted axis on row 0 of bottom tiles.
    lda #<scope_chr
    sta str_ptr_lo
    lda #>scope_chr
    sta str_ptr_hi
    ldx #0                      ; tile counter (starts even, like the tile number)
tile_loop:
    ldy #0
plane0_loop:
    lda (str_ptr_lo),y
    cpy #0
    bne :+
    pha
    txa
    lsr a                       ; odd tile = bottom half
    pla
    bcc :+
    ora #$AA                    ; dotted axis
:   sta PPUDATA
    iny
    cpy #8
    bne plane0_loop
    ldy #0
plane1_loop:
    lda (str_ptr_lo),y
    sta PPUDATA
    iny
    cpy #8
    bne plane1_loop
    lda str_ptr_lo
    clc
    adc #8
    sta str_ptr_lo
    bcc :+
    inc str_ptr_hi
:   inx
    cpx #SCOPE_STORED_COUNT
    bne tile_loop

    ; Nametable 1 + attributes: font space everywhere, palette 0.
    lda #$24
    sta PPUADDR
    lda #$00
    sta PPUADDR
    ldx #0
    ldy #3                      ; 3 full pages + 192 tiles = 960 tiles
    lda #FONT_TILE_OFFSET
clear_nt:
    sta PPUDATA
    inx
    bne clear_nt
    dey
    bne clear_nt
clear_nt_tail:
    sta PPUDATA
    inx
    cpx #192
    bne clear_nt_tail
    lda #$00
    ldx #64
clear_attr:
    sta PPUDATA
    dex
    bne clear_attr

    ; Header: song name, same column as on the main screen.
    lda #>($2400 + HEADER_ROW * 32 + SONG_NAME_COL)
    sta PPUADDR
    lda #<($2400 + HEADER_ROW * 32 + SONG_NAME_COL)
    sta PPUADDR
    lda #<song_name_str
    sta str_ptr_lo
    lda #>song_name_str
    sta str_ptr_hi
    jsr print_table1

    ; Channel labels, on each strip's top row.
    ldx #0
label_loop:
    lda label_addr_hi,x
    sta PPUADDR
    lda label_addr_lo,x
    sta PPUADDR
    lda label_ptr_lo,x
    sta str_ptr_lo
    lda label_ptr_hi,x
    sta str_ptr_hi
    txa
    pha
    jsr print_table1
    pla
    tax
    inx
    cpx #CHANNELS
    bne label_loop

    ldx #(CHANNELS * 4 - 1)
silence:
    jsr silent_channel_at_x
    dex
    dex
    dex
    dex
    bpl silence
    rts
.endproc

; Writes the 96 pulse tiles (duty 0-3 x amplitude 1-3 x col 0-3 x top/bottom)
; to PPUDATA, each row rebuilt as gen_scope.py describes:
;   (y = hi ? H : 0) | (y = lo ? ~H : 0) | (hi <= y <= lo ? edge : 0)
.proc upload_pulse_tiles
    lda #0
    sta gen_duty
duty_loop:
    lda #0
    sta gen_amp
amp_loop:
    ldx gen_amp
    lda scope_amp_hi,x
    sta gen_hi
    lda scope_amp_lo,x
    sta gen_lo
    lda #0
    sta gen_col
col_loop:
    lda gen_duty
    asl a
    asl a
    ora gen_col
    tax
    lda scope_pulse_high,x
    sta gen_high
    lda scope_pulse_edge,x
    sta gen_edge
    lda #0
    jsr pulse_tile              ; top half, y 0-7
    lda #8
    jsr pulse_tile              ; bottom half, y 8-15
    inc gen_col
    lda gen_col
    cmp #4
    bne col_loop
    inc gen_amp
    lda gen_amp
    cmp #3
    bne amp_loop
    inc gen_duty
    lda gen_duty
    cmp #4
    bne duty_loop
    rts
.endproc

; A = first row (0 or 8). Plane 0 (with the axis at y = 8), then plane 1.
.proc pulse_tile
    sta gen_y0
    clc
    adc #8
    sta gen_yend
    lda #$80
    sta gen_axis
    jsr pulse_plane
    lda #0
    sta gen_axis
pulse_plane:
    ldy gen_y0
row:
    lda #0
    cpy gen_hi
    bne :+
    lda gen_high
:   cpy gen_lo
    bne :+
    lda gen_high
    eor #$FF
:   cpy gen_hi
    bcc no_edge                 ; above the high level
    cpy gen_lo
    beq edge
    bcs no_edge                 ; below the low level
edge:
    ora gen_edge
no_edge:
    cpy #8
    bne :+
    bit gen_axis
    bpl :+
    ora #$AA                    ; dotted axis, plane 0 only
:   sta PPUDATA
    iny
    cpy gen_yend
    bne row
    rts
.endproc

; Prints the null-terminated string at (str_ptr) with font tiles from table 1.
.proc print_table1
    ldy #0
loop:
    lda (str_ptr_lo),y
    beq done
    jsr ascii_to_tile
    ora #FONT_TILE_OFFSET
    sta PPUDATA
    iny
    bne loop
done:
    rts
.endproc

; Writes every strip. Call at the very top of NMI, scope screen visible.
; Leaves the PPU address dirty: the caller resets scroll and PPUCTRL.
; Not a .proc: .repeat needs file-scope constants (see call_nsf_play, main.s).
scope_draw:
.repeat CHANNELS, ch
    lda #>($2400 + (STRIP_ROW0 + ch * STRIP_PITCH) * 32 + STRIP_COL)
    sta PPUADDR
    lda #<($2400 + (STRIP_ROW0 + ch * STRIP_PITCH) * 32 + STRIP_COL)
    sta PPUADDR
    ldx scope_tiles + ch * 4
    ldy scope_tiles + ch * 4 + 1
    jsr scope_write_row
    lda #>($2400 + (STRIP_ROW0 + ch * STRIP_PITCH + 1) * 32 + STRIP_COL)
    sta PPUADDR
    lda #<($2400 + (STRIP_ROW0 + ch * STRIP_PITCH + 1) * 32 + STRIP_COL)
    sta PPUADDR
    ldx scope_tiles + ch * 4 + 2
    ldy scope_tiles + ch * 4 + 3
    jsr scope_write_row
.endrepeat
    rts

; STRIP_WIDTH tiles alternating X, Y.
scope_write_row:
.repeat STRIP_WIDTH / 2
    stx PPUDATA
    sty PPUDATA
.endrepeat
    rts

; Picks every channel's tiles from the APU shadow. Call after Play, any time
; before the next NMI's scope_draw.
.proc scope_update
    inc scope_frame

    ; Pulse 1 / 2: registers $4000 / $4004, $4015 bits 0 / 1.
    ldx #0
    lda #$01
    jsr pulse_channel
    ldx #4
    lda #$02
    jsr pulse_channel

    ; Triangle: no volume. Audible while enabled, its linear counter reload
    ; ($4008 low 7 bits) is non-zero and the period isn't ultrasonic.
    ldx #8
    lda APU_SHADOW + $15
    and #$04
    beq tri_silent
    lda APU_SHADOW + $08
    and #$7F
    beq tri_silent
    lda APU_SHADOW + $0B
    and #$07
    sta tmp_period_hi
    bne tri_on
    lda APU_SHADOW + $0A
    cmp #2
    bcc tri_silent
tri_on:
    ; One octave below a pulse with the same period, so thresholds halve.
    lda #0
    ldy tmp_period_hi
    bne :+
    lda APU_SHADOW + $0A
    asl a                       ; carry = period >= $80
    lda #1
    bcs :+
    lda #2
:   sta tmp_zoom
    lda #SCOPE_TRI_BASE
    sta tmp_base
    jsr emit_shape
    jmp noise
tri_silent:
    jsr silent_channel_at_x

noise:
    ldx #12
    lda APU_SHADOW + $15
    and #$08
    beq noise_silent
    lda APU_SHADOW + $0C
    jsr volume_to_amp
    beq noise_silent
    jsr emit_noise
    jmp dmc
noise_silent:
    jsr silent_channel_at_x

    ; DMC: only "a sample may be playing" is known ($4015 bit 4 as last
    ; written), shown as mid-level noise.
dmc:
    ldx #16
    lda APU_SHADOW + $15
    and #$10
    beq dmc_silent
    lda #2
    jmp emit_noise
dmc_silent:
    jmp silent_channel_at_x
.endproc

; A = $4015 enable bit, X = register offset (0 or 4) = scope_tiles offset.
.proc pulse_channel
    and APU_SHADOW + $15
    beq silent
    lda APU_SHADOW + 3,x
    and #$07
    sta tmp_period_hi
    bne audible
    lda APU_SHADOW + 2,x
    cmp #8                      ; periods below 8 are muted by the hardware
    bcc silent
audible:
    ; 16px cycle from period $200 (about A3 and below), 8px from $100, else 4px.
    lda tmp_period_hi
    cmp #2
    bcc not_low
    lda #0
    beq store_zoom
not_low:
    cmp #1                      ; carry = period >= $100
    lda #1
    bcs store_zoom
    lda #2
store_zoom:
    sta tmp_zoom

    lda APU_SHADOW,x
    jsr volume_to_amp
    beq silent
    ; tile base = SCOPE_PULSE_BASE + (duty * 3 + amp - 1) * 8
    sec
    sbc #1
    sta tmp_base
    lda APU_SHADOW,x
    rol a
    rol a
    rol a
    and #$03                    ; duty
    tay
    lda tmp_base
    clc
    adc duty_times_3,y
    asl a
    asl a
    asl a
    adc #SCOPE_PULSE_BASE
    sta tmp_base
    jmp emit_shape
silent:
    jmp silent_channel_at_x
.endproc

; A = $4000/$4004/$400C-style register. Returns amplitude 1-3 in A, 0 =
; silent (Z set). Envelope mode decays from 15, so it shows as full.
.proc volume_to_amp
    pha
    and #$10
    beq envelope
    pla
    and #$0F
    tay
    lda amp_of_volume,y
    rts
envelope:
    pla
    lda #3
    rts
.endproc

; tmp_base, tmp_zoom (0 = 16px cycle in tiles A/B, 1 = 8px, 2 = 4px),
; X = scope_tiles offset.
.proc emit_shape
    ldy tmp_zoom
    lda tmp_base
    clc
    adc col_a_offset,y
    sta scope_tiles,x
    adc #1
    sta scope_tiles + 2,x
    lda tmp_base
    clc
    adc col_b_offset,y
    sta scope_tiles + 1,x
    adc #1
    sta scope_tiles + 3,x
    rts
.endproc

; A = amplitude 1-3, X = scope_tiles offset. A and B swap every 2 frames so
; the pattern moves.
.proc emit_noise
    sec
    sbc #1
    asl a
    asl a
    adc #SCOPE_NOISE_BASE
    sta tmp_base
    lda scope_frame
    and #$02
    beq :+
    lda #2
:   clc
    adc tmp_base                ; A tile
    sta scope_tiles,x
    adc #1
    sta scope_tiles + 2,x
    eor #$03                    ; the other column: +2 <-> +0, bottom -> top
    sta scope_tiles + 1,x
    adc #1
    sta scope_tiles + 3,x
    rts
.endproc

; X = scope_tiles offset of a channel (or anything inside it, rounded down).
silent_channel_at_x:
    txa
    and #$FC
    tax
    lda #SCOPE_SILENT_TOP
    sta scope_tiles,x
    sta scope_tiles + 1,x
    lda #SCOPE_SILENT_BOT
    sta scope_tiles + 2,x
    sta scope_tiles + 3,x
    rts

duty_times_3:  .byte 0, 3, 6, 9
amp_of_volume: .byte 0, 1, 1, 1, 1, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3
col_a_offset:  .byte 0, 4, 6
col_b_offset:  .byte 2, 4, 6

label_sq1: .byte "SQ1", 0
label_sq2: .byte "SQ2", 0
label_tri: .byte "TRI", 0
label_noi: .byte "NOI", 0
label_dmc: .byte "DMC", 0
label_ptr_lo: .lobytes label_sq1, label_sq2, label_tri, label_noi, label_dmc
label_ptr_hi: .hibytes label_sq1, label_sq2, label_tri, label_noi, label_dmc
.define LABEL_ADDR(ch) $2400 + (STRIP_ROW0 + ch * STRIP_PITCH) * 32 + LABEL_COL
label_addr_lo: .lobytes LABEL_ADDR(0), LABEL_ADDR(1), LABEL_ADDR(2), LABEL_ADDR(3), LABEL_ADDR(4)
label_addr_hi: .hibytes LABEL_ADDR(0), LABEL_ADDR(1), LABEL_ADDR(2), LABEL_ADDR(3), LABEL_ADDR(4)

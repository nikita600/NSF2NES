; Song/track-display domain: song metadata + track counter drawing, and the
; deferred track-switch step main_loop (main.s) calls into.

.include "ppu_regs.inc"

; Layout: 1-tile margin from every screen edge (32x30 tiles). Song/artist/
; copyright top-left (rows 1/3/5, TEXT_COL); TRACK/TIME bottom-center (rows
; 26/28, their own *_COL below) - see core/ppu.s (IMAGE_ROW/IMAGE_COL, rows
; 8-23) for the centered --image PNG this leaves the whole vertical middle of
; the screen free for.
TEXT_COL  = 1
TRACK_ROW = 26
TIMER_ROW = TRACK_ROW + 2 ; leaves one blank row, same spacing as the
                          ; song/artist/copyright block above (rows 1/3/5)

SCREEN_CENTER_COL = 16   ; 32 tiles / 2

TIME_TEXT_WIDTH = 10 ; "TIME " + "mm" + ":" + "ss" - always exactly this
                      ; width, same zero-padding guarantee print_decimal
                      ; (decimal.s) gives TRACK_COL (main.s) its exactness,
                      ; as long as a track doesn't play for 100+ minutes
                      ; straight
TIME_COL = SCREEN_CENTER_COL - (TIME_TEXT_WIDTH / 2)

.importzp current_song, track_changed
.importzp str_ptr_lo, str_ptr_hi
.importzp nsf_init_a, nsf_init_x, nsf_init_y
.importzp timer_frames, timer_seconds, timer_minutes
.importzp NSF_STARTING_SONG, NSF_TOTAL_SONGS
.importzp PPUCTRL_NMI_OFF
.importzp TRACK_COL ; computed in main.s - see its own comment for why
.import song_name_str, artist_str, copyright_str
.import ppu_goto, print_string, ascii_to_tile, enable_rendering, wait_vblank
.import set_ppu_ctrl
.import print_decimal
.import call_nsf_init

.export print_song_info, start_song, handle_track_switch, draw_timer

.segment "CODE"

track_label: .byte "TRACK ", 0
timer_label: .byte "TIME ", 0

; Prints song name/artist/copyright - these never change at runtime, since
; the NSF header only has one of each for the whole file (only the track
; number, drawn separately by draw_track_number, changes on a track switch).
.proc print_song_info
    lda #1
    ldx #TEXT_COL
    jsr ppu_goto
    lda #<song_name_str
    sta str_ptr_lo
    lda #>song_name_str
    sta str_ptr_hi
    jsr print_string

    lda #3
    ldx #TEXT_COL
    jsr ppu_goto
    lda #<artist_str
    sta str_ptr_lo
    lda #>artist_str
    sta str_ptr_hi
    jsr print_string

    lda #5
    ldx #TEXT_COL
    jsr ppu_goto
    lda #<copyright_str
    sta str_ptr_lo
    lda #>copyright_str
    sta str_ptr_hi
    jsr print_string
    rts
.endproc

.proc start_song
    lda #NSF_STARTING_SONG
    sta current_song
    jsr init_current_song
    rts
.endproc

; Called from main_loop (main.s) when track_changed is set. NSF_INIT_ADDR
; (game code, unknown/uncontrolled running time) must not run inside an NMI
; handler - see set_ppu_ctrl below - so main_loop defers this here instead
; of doing it straight from nmi_handler. The redraw (draw_track_number,
; called from init_current_song) is deliberately also done here, not from
; nmi_handler: it was tried there once, vblank-synced, and reverted - see
; main.s's file header comment and set_vram_addr (ppu.s) for why nmi_handler
; can't safely take on more PPU work than it already has.
;
; Deliberately does NOT force PPUMASK off up front for the whole call:
; NSF_INIT_ADDR never touches PPU registers, so the screen just keeps
; showing the previous track's frame, unchanged, for however long it runs -
; no need to blank for that. Only draw_track_number's PPU writes (via
; ppu_goto -> set_vram_addr, see ppu.s) need rendering off, and
; set_vram_addr already forces that itself, right before it needs to -
; keeping the actually-blanked window down to draw_track_number's handful of
; tile writes instead of NSF_INIT_ADDR's unbounded running time is what
; keeps the switch from tearing for more than a frame.
.proc handle_track_switch
    lda #$00
    sta track_changed

    lda #PPUCTRL_NMI_OFF      ; NMI off - init_current_song's call_nsf_init
                               ; does its own register-7 swap (see main.s's
                               ; RAMCODE); an NMI (Play) firing mid-swap would
                               ; vector through the song's page, not ours.
                               ; PPUCTRL_NMI_OFF (ppu.s), not a bare #$00:
                               ; this window can span many frames (call_nsf_init
                               ; is arbitrary, unbounded-cost code) with
                               ; rendering left on throughout, so a bare $00
                               ; would point sprite fetches at the wrong
                               ; pattern table and corrupt them for that
                               ; entire window, not just one frame.
    jsr set_ppu_ctrl
    jsr init_current_song
    jsr enable_rendering
    rts
.endproc

; Calls NSF_INIT_ADDR (via the call_nsf_init trampoline, see main.s's
; RAMCODE) for current_song (converting it to the zero-based song number the
; NSF Init routine expects), resets the elapsed-time counter (timer_frames/
; seconds/minutes, main.s) for the new track, and redraws both the track
; number and the timer.
;
; Waits for a real vblank edge (wait_vblank, ppu.s) before drawing, rather
; than drawing immediately: draw_track_number's own set_vram_addr calls
; force PPUMASK off right before writing, but if that happens mid-scanline
; (main_loop isn't vblank-synced on its own - it only gets here whenever
; NSF_INIT_ADDR happens to finish), the PPU can still be partway through
; rendering the current frame with its internal address register pointed at
; wherever we're about to write, producing a one-frame tear/scroll jump
; before the next frame's normal resync fixes it. Catching the vblank edge
; here first - safe to poll for, unlike inside nmi_handler (see main.s's
; file header comment and set_vram_addr in ppu.s), since main_loop isn't
; bound by NMI's shared vblank-cycle budget - means PPUMASK only ever goes
; low right as the real blanking period starts, so there's no frame left to
; tear. One wait covers both redraws below - each is a handful of tile
; writes, together still far short of a frame, so there's no need to
; re-sync between them.
.proc init_current_song
    lda current_song
    sec
    sbc #1
    sta nsf_init_a
    lda #$00                  ; region: 0 = NTSC
    sta nsf_init_x
    sta nsf_init_y
    jsr call_nsf_init
    jsr wait_vblank

    lda #$00
    sta timer_frames
    sta timer_seconds
    sta timer_minutes

    jsr draw_track_number
    jmp draw_timer
.endproc

.proc draw_track_number
    lda #TRACK_ROW
    ldx #TRACK_COL
    jsr ppu_goto

    lda #<track_label
    sta str_ptr_lo
    lda #>track_label
    sta str_ptr_hi
    jsr print_string

    lda current_song
    jsr print_decimal

    lda #'/'
    jsr ascii_to_tile
    sta PPUDATA

    lda #NSF_TOTAL_SONGS
    jsr print_decimal

    rts
.endproc

; Draws the "TIME mm:ss" elapsed-on-this-track counter (TIMER_ROW above).
; Called both right after a track switch (init_current_song, already past
; its own wait_vblank) and once a second from main_loop (main.s) - callers
; are responsible for their own vblank sync, same convention as
; draw_track_number.
.proc draw_timer
    lda #TIMER_ROW
    ldx #TIME_COL
    jsr ppu_goto

    lda #<timer_label
    sta str_ptr_lo
    lda #>timer_label
    sta str_ptr_hi
    jsr print_string

    lda timer_minutes
    jsr print_decimal

    lda #':'
    jsr ascii_to_tile
    sta PPUDATA

    lda timer_seconds
    jsr print_decimal

    rts
.endproc

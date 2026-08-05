; Song/track-display domain: song metadata + track counter drawing, and the
; deferred track-switch step main_loop (main.s) calls into.

TRACK_ROW = 17
TEXT_COL  = 2

.importzp current_song, track_changed, str_ptr_lo, str_ptr_hi
.importzp nsf_init_a, nsf_init_x, nsf_init_y
.importzp NSF_STARTING_SONG, NSF_TOTAL_SONGS
.import song_name_str, artist_str, copyright_str
.import ppu_goto, print_string, reset_scroll, enable_rendering, ascii_to_tile
.import print_decimal
.import call_nsf_init

.export print_song_info, start_song, handle_track_switch

.segment "CODE"

track_label: .byte "TRACK ", 0

; Prints song name/artist/copyright - these never change at runtime, since
; the NSF header only has one of each for the whole file (only the track
; number, drawn separately by draw_track_number, changes on a track switch).
.proc print_song_info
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
    rts
.endproc

.proc start_song
    lda #NSF_STARTING_SONG
    sta current_song
    jsr init_current_song
    rts
.endproc

; Called from main_loop (main.s) when track_changed is set. NSF_INIT_ADDR
; (game code, unknown/uncontrolled running time) and the PPU writes in
; init_current_song must not run inside an NMI handler with rendering on, or
; they could miss the ~2273-cycle vblank window and corrupt the picture by
; writing mid-scanline - see git history - so main_loop defers this here
; instead of doing it straight from nmi_handler.
.proc handle_track_switch
    lda #$00
    sta track_changed

    lda #$00
    sta $2000                ; NMI off - init_current_song's call_nsf_init
                               ; does its own register-7 swap (see main.s's
                               ; RAMCODE); an NMI (Play) firing mid-swap would
                               ; vector through the song's page, not ours.
    lda #$00
    sta $2001                ; forced blank for the duration of the switch
    jsr init_current_song
    jsr reset_scroll
    jsr enable_rendering
    rts
.endproc

; Calls NSF_INIT_ADDR (via the call_nsf_init trampoline, see main.s's
; RAMCODE) for current_song (converting it to the zero-based song number the
; NSF Init routine expects) and redraws the track number.
.proc init_current_song
    lda current_song
    sec
    sbc #1
    sta nsf_init_a
    lda #$00                  ; region: 0 = NTSC
    sta nsf_init_x
    sta nsf_init_y
    jsr call_nsf_init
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
    jsr print_decimal

    lda #'/'
    jsr ascii_to_tile
    sta $2007

    lda #NSF_TOTAL_SONGS
    jsr print_decimal

    rts
.endproc

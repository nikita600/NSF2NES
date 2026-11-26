; Song/track-display domain: song metadata + track counter drawing, and the
; deferred track-switch step main_loop (main.s) calls into.

.include "ppu_regs.inc"

; Layout: 1-tile margin from every screen edge (32x30 tiles). Song/artist/
; copyright at the top (rows 1/3/5; columns from song.inc, see
; NSF2NES.Core/SongText.cs for the alignment); TRACK/TIME bottom-center (rows
; 26/28, their own *_COL below) - see core/ppu.s (IMAGE_ROW/IMAGE_COL, rows
; 7-22) for the --image PNG this leaves the whole vertical middle of the
; screen free for.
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

; STATUS row: sits right under the --image PNG (rows 7-22, see IMAGE_ROW in
; ppu.s) with the same one-blank-row spacing this file already uses above
; TRACK_ROW/TIMER_ROW. STATUS_TEXT_WIDTH is the fixed width of every status
; label (see status_*_label below) - padded to that width with trailing
; spaces so redrawing "STOP " after "PLAY " (or vice versa) fully overwrites
; it instead of leaving stray tiles, the same fixed-width-overwrite trick
; TRACK_COL/TIME_COL's callers rely on.
STATUS_ROW = 24
STATUS_TEXT_WIDTH = 5
STATUS_COL = SCREEN_CENTER_COL - (STATUS_TEXT_WIDTH / 2)

; Plain .import for these - see input.s's own comment for why (general RAM
; on Mapper 69, unchanged zero page on Mapper 31).
.import current_song, track_changed
.import player_state, status_changed
.import timer_frames, timer_seconds, timer_minutes
.importzp str_ptr_lo, str_ptr_hi
.importzp nsf_init_a, nsf_init_x, nsf_init_y
.importzp NSF_STARTING_SONG, NSF_TOTAL_SONGS
.importzp PPUCTRL_NMI_OFF
.import screen_ctrl
.importzp TRACK_COL ; computed in main.s - see its own comment for why
.importzp PLAYER_STOPPED, PLAYER_PLAYING
.import song_name_str, artist_str, copyright_str
.importzp SONG_NAME_COL, ARTIST_COL, COPYRIGHT_COL
.import ppu_goto, print_string, ascii_to_tile, enable_rendering, wait_vblank
.import set_ppu_ctrl
.import print_decimal
.import call_nsf_init
.import apu_unmute

.export print_song_info, start_song, handle_track_switch, draw_timer
.export draw_status

.segment "CODE"

track_label: .byte "TRACK ", 0
timer_label: .byte "TIME ", 0
status_play_label: .byte "PLAY ", 0
status_stop_label: .byte "STOP ", 0

; Prints song name/artist/copyright - these never change at runtime, since
; the NSF header only has one of each for the whole file (only the track
; number, drawn separately by draw_track_number, changes on a track switch).
.proc print_song_info
    lda #1
    ldx #SONG_NAME_COL
    jsr ppu_goto
    lda #<song_name_str
    sta str_ptr_lo
    lda #>song_name_str
    sta str_ptr_hi
    jsr print_string

    lda #3
    ldx #ARTIST_COL
    jsr ppu_goto
    lda #<artist_str
    sta str_ptr_lo
    lda #>artist_str
    sta str_ptr_hi
    jsr print_string

    lda #5
    ldx #COPYRIGHT_COL
    jsr ppu_goto
    lda #<copyright_str
    sta str_ptr_lo
    lda #>copyright_str
    sta str_ptr_hi
    jsr print_string
    rts
.endproc

; Boot-time display only - deliberately does NOT call NSF_INIT_ADDR (unlike
; the old version of this proc): nothing should play until the player
; actually presses Left/Right/Start (see main.s's player_state comment).
; Called from reset_handler (main.s) before enable_rendering, same as
; print_song_info/upload_image, so - like those - it can write PPU data
; directly with no wait_vblank of its own: forced blank is already on and
; stays on for the rest of reset_handler.
.proc start_song
    lda #NSF_STARTING_SONG
    sta current_song
    lda #PLAYER_STOPPED
    sta player_state
    jsr draw_track_number
    jsr draw_timer
    jmp draw_status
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

    lda #PPUCTRL_NMI_OFF
    ora screen_ctrl           ; keep showing whichever screen is selected
                               ; NMI off - init_current_song's call_nsf_init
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
; seconds/minutes, main.s) for the new track, and redraws the track number,
; timer, and status.
;
; Always leaves player_state at PLAYER_PLAYING (and the APU unmuted) - this
; is the ONLY place player_state is ever set to PLAYING (see main.s's
; player_state comment for why input.s's button handlers deliberately don't
; do it themselves): reached from Left/Right/Start, which per this player's
; design always (re)start playback from the beginning, whether that means
; switching tracks or restarting a stopped one - there's no "resume from
; where it stopped" (see check_start_button, input.s). Also clears
; status_changed: a stop (check_start_button) that raced in right before
; this ran would otherwise cause a redundant second status redraw next
; main_loop pass, since the draw_status call below already picks up the
; latest player_state.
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

    lda #PLAYER_PLAYING
    sta player_state
    jsr apu_unmute
    lda #$00
    sta status_changed

    jsr draw_track_number
    jsr draw_timer
    jmp draw_status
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

; Draws the STOP/PLAY status label (STATUS_ROW above) for the current
; player_state. Called both from init_current_song above (already past its
; own wait_vblank) and from main_loop's check_status branch (main.s) when
; Start stops a playing track - callers are responsible for their own
; vblank sync, same convention as draw_track_number/draw_timer.
; status_*_label (top of file) are both STATUS_TEXT_WIDTH bytes wide
; precisely so switching between them here fully overwrites the previous
; label with no leftover tiles.
.proc draw_status
    lda #STATUS_ROW
    ldx #STATUS_COL
    jsr ppu_goto

    lda player_state
    cmp #PLAYER_PLAYING
    bne stopped
    lda #<status_play_label
    sta str_ptr_lo
    lda #>status_play_label
    sta str_ptr_hi
    jmp draw
stopped:
    lda #<status_stop_label
    sta str_ptr_lo
    lda #>status_stop_label
    sta str_ptr_hi
draw:
    jmp print_string
.endproc

; Controller-input domain: reads controller 1 and turns Start/Select edges
; into track_changed + current_song updates. Called once per vblank from
; nmi_handler (main.s) - see there for why this all lives in NMI rather than
; a main-loop poll.

BTN_SELECT = $20
BTN_START  = $10

.importzp controller_state, controller_prev, current_song, track_changed
.importzp NSF_TOTAL_SONGS

.export read_controller, check_start_button, check_select_button

.segment "CODE"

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

.proc check_start_button
    lda controller_state
    and #BTN_START
    beq done
    lda controller_prev
    and #BTN_START
    bne done
    jsr next_track
done:
    rts
.endproc

.proc check_select_button
    lda controller_state
    and #BTN_SELECT
    beq done
    lda controller_prev
    and #BTN_SELECT
    bne done
    jsr prev_track
done:
    rts
.endproc

; Both procs below only touch current_song and track_changed - cheap and
; fast, safe to call every frame from nmi_handler. See song.s's
; init_current_song/handle_track_switch for why the actual switch
; (NSF_INIT_ADDR + redraw) is not done here.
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

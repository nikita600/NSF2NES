; Controller-input domain: reads controller 1 and turns Left/Right/Start
; edges into track_changed/status_changed + current_song/player_state
; updates. Called once per vblank from nmi_handler (main.s) - see there for
; why this all lives in NMI rather than a main-loop poll.
;
; Left/Right switch tracks (wrapping at NSF_TOTAL_SONGS) - the actual
; NSF_INIT_ADDR re-call and redraw happen later, deferred to main_loop via
; track_changed, same as Start's restart path (see next_track/prev_track
; below for why). Start toggles play/stop: while playing, it stops - no Init
; call, just an APU mute and a player_state flip (see check_start_button) -
; while stopped, it sets track_changed without touching current_song, so a
; restart rides the exact same deferred Init/redraw path as a track switch.
; player_state is deliberately NOT set to PLAYING from Left/Right or Start's
; restart branch - that only happens in song.s's init_current_song, after
; NSF_INIT_ADDR has actually run (see main.s's player_state comment for why
; setting it here, before Init has run, would be unsafe). Start's stop
; branch is the one exception: it sets player_state (and mutes the APU)
; itself, since there's no Init call on that path to do it instead.

BTN_START  = $10
BTN_LEFT   = $02
BTN_RIGHT  = $01

; Plain .import, not .importzp, for these: current_song and the rest of the
; player's own persistent state (surviving across NSF_INIT_ADDR/NSF_PLAY_ADDR
; calls, unlike e.g. controller_read_a below) live in general RAM on the
; Mapper 69 target, not zero page - confirmed directly against Gimmick! that
; no zero-page address is actually safe to share with a foreign engine's own
; scratch/pointer usage (mappers/mapper69_main.s's own header comment has the
; full story). .importzp would force zero-page opcodes ca65 can't legally use
; for a $0200+ address, so these must stay plain even on the Mapper 31
; target, where they still physically live in zero page ($0000 up,
; core/main.s) unchanged - .import just costs one extra opcode byte to access
; them there, nothing else changes.
.import controller_state, controller_prev, current_song, track_changed
.import player_state, status_changed
.import timer_frames, timer_seconds, timer_minutes
.importzp controller_read_a
.importzp NSF_TOTAL_SONGS
.importzp PLAYER_STOPPED, PLAYER_PLAYING
.import apu_mute

.export read_controller, check_start_button
.export check_left_button, check_right_button

.segment "CODE"

; Standard controller 1 read (A, B, Select, Start, Up, Down, Left, Right,
; MSB first) into controller_state - re-reads until two consecutive full
; reads agree, rather than trusting a single read. The APU's DMC channel
; (used by this NSF's Play routine for percussion/samples) steals a CPU
; cycle mid-instruction to fetch its next sample byte, and if that DMA steal
; lands during one of the $4016 reads below, the bit read that cycle can come
; back wrong - a well-documented NES hardware quirk (see nesdev.org/wiki/
; Controller_reading, "DMA corruption"), not something a game itself can
; prevent on the read side. With only Start/Select acting on controller_state
; (see input.s's file header history/git log), a corrupted bit was rarely one
; of the two bits that mattered; now that Left/Right also act on it, the same
; rare glitch is twice as likely to land on a bit this player actually uses,
; and manifested as a track jumping to a neighboring number with no button
; pressed. Retrying until two reads match is the standard NES-homebrew fix -
; genuine mismatches are rare (one DMA steal has to land inside the ~44-cycle
; read window), so this essentially never loops more than once or twice in
; practice, despite having no hard iteration cap.
.proc read_controller
retry:
    jsr read_once
    lda controller_state
    sta controller_read_a
    jsr read_once
    lda controller_state
    cmp controller_read_a
    bne retry
    rts
.endproc

.proc read_once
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

; Start: toggles play/stop.
;
; While playing, stops: no Init call, just an APU mute and a player_state
; flip straight to PLAYER_STOPPED - the same "freeze the engine, silence the
; hardware channels" mechanism the old pause used (see apu_mute, apu.s).
; Also zeroes timer_frames/timer_seconds/timer_minutes: nmi_handler's timer
; tick (main.s) only advances them while PLAYER_PLAYING, so without this
; they'd otherwise just freeze at whatever the elapsed time happened to be
; instead of resetting to 0:00 - main.s's main_loop redraws it (draw_timer)
; in the same pass it redraws the status line. Never touches track_changed,
; so it sets status_changed itself to get both redrawn (main_loop's
; check_status branch, main.s).
;
; While stopped, restarts from the beginning: reuses the track_changed
; deferred path (main_loop -> handle_track_switch -> init_current_song,
; song.s) without changing current_song, so it's just a re-Init of the same
; song - also what puts player_state back to PLAYER_PLAYING and unmutes the
; APU (init_current_song, unconditionally, see its own comment). There's no
; "resume from where it stopped" - stopping always throws away playback
; position, same as a track switch would.
.proc check_start_button
    lda controller_state
    and #BTN_START
    beq done
    lda controller_prev
    and #BTN_START
    bne done

    lda player_state
    cmp #PLAYER_PLAYING
    beq stop_track

    ; currently stopped -> restart from the beginning
    lda #1
    sta track_changed
    jmp done

stop_track:
    lda #PLAYER_STOPPED
    sta player_state
    jsr apu_mute
    lda #$00
    sta timer_frames
    sta timer_seconds
    sta timer_minutes
    lda #1
    sta status_changed
done:
    rts
.endproc

.proc check_left_button
    lda controller_state
    and #BTN_LEFT
    beq done
    lda controller_prev
    and #BTN_LEFT
    bne done
    jsr prev_track
done:
    rts
.endproc

.proc check_right_button
    lda controller_state
    and #BTN_RIGHT
    beq done
    lda controller_prev
    and #BTN_RIGHT
    bne done
    jsr next_track
done:
    rts
.endproc

; Both procs below only touch current_song and track_changed - cheap and
; fast, safe to call every frame from nmi_handler. See song.s's
; init_current_song/handle_track_switch for why the actual switch
; (NSF_INIT_ADDR + redraw, which is also what puts player_state back into
; PLAYER_PLAYING) is not done here.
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

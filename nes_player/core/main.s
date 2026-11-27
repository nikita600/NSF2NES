; NSF2NES player - entry point for the Mapper 31 (plain 2A03, no expansion
; audio) target.
;
; Boots into a static "Now Playing" screen (song name / artist / copyright /
; track number / status) with nothing playing yet (player_state -
; PLAYER_STOPPED - see below): NSF_INIT_ADDR is never called at boot, only at
; the first Left/Right/Start press, so nmi_handler must not call
; NSF_PLAY_ADDR before that either (see the player_state check in
; nmi_handler below). Once playing, NSF_PLAY_ADDR is driven by NMI - real NSF
; sound engines were written expecting a hardware-precise, once-per-vblank
; call, and calling Play from a software poll loop instead measurably
; dragged the tempo on a real bankswitching NSF (some Play routines' own
; pacing logic assumes the NMI-exact cadence).
; Left/Right on controller 1 switch to the next/previous track (wrapping at
; NSF_TOTAL_SONGS) and start it playing, re-calling NSF_INIT_ADDR and
; redrawing the track number - song name/artist/copyright never change,
; since the NSF header only has one of each for the whole file. Start
; toggles play/stop: while playing, it stops (mutes the APU, stops calling
; NSF_PLAY_ADDR, no NSF_INIT_ADDR call - see input.s's check_start_button
; and apu.s's apu_mute); while stopped, it restarts the current track from
; the beginning (same NSF_INIT_ADDR re-call as Left/Right, current_song
; unchanged). Controller reading and edge detection happen in NMI, once per
; vblank (see nmi_handler) - a free-running main-loop poll reading it
; thousands of times a frame instead occasionally double-fired a track
; switch while a button was held. See README.md "How it works".
;
; NSF_INIT_ADDR/NSF_PLAY_ADDR may themselves live inside $F000-$FFFF
; (verified against a real NSF that does), the same
; CPU slot our own code and vector table occupy - calling them means
; temporarily bankswitching that slot away from our own driver bank to the
; song's own page (see call_nsf_init/call_nsf_play below and README.md
; "Mapper 31: driver code must live at $F000"). Since NMI now drives Play,
; nmi_handler doing that swap itself is safe on its own (NMI can't preempt
; itself), but init_current_song's call to call_nsf_init - triggered from
; the main loop on a track switch, not from NMI - explicitly disables NMI
; around it: without that, an NMI firing mid-swap would vector through
; whatever's currently in that slot (the song's own code, not our handler)
; and crash, which is exactly what motivated the polling-only design this
; replaces.
;
; Switching tracks used to visibly tear/jump for a frame: the redraw
; (draw_track_number) forces PPUMASK off right before it writes PPUADDR/
; PPUDATA (see set_vram_addr, ppu.s), but main_loop only gets there whenever
; NSF_INIT_ADDR happens to finish - not synced to vblank - so the PPU could
; still be mid-scanline, rendering the rest of that scanline from whatever
; raw VRAM address the redraw just pointed PPUDATA at instead of the real
; scroll position, until the next frame's normal resync fixed it. Fixed by
; having init_current_song (song.s) wait for a real vblank edge
; (wait_vblank, ppu.s) right before drawing, so PPUMASK only ever goes low
; exactly as blanking starts - safe to poll for from here, unlike from
; nmi_handler (see below).
;
; Doing the redraw itself from nmi_handler, vblank-synced by construction,
; was tried instead and reverted - twice. nmi_handler's real time budget is
; ~2273 cycles *shared* with call_nsf_play, and call_nsf_play is arbitrary
; ripped audio-driver code whose own cost is unknown and uncontrolled, so
; there's no way to guarantee draw_track_number's few hundred extra cycles
; still fit on top of it. When they didn't, PPUDATA writes spilled into
; active rendering and corrupted CHR-RAM instead of just tearing - worse
; than the tear it was meant to fix. A version of this also froze the whole
; player solid: set_vram_addr unconditionally wrote PPUCTRL, which cleared
; NMI-enable (bit 7) mid-NMI, so NMI never fired again after the first
; switch. Both are exactly the class of bug the git history already warned
; this approach risks - see set_vram_addr (ppu.s) and handle_track_switch
; (song.s) for the vblank-polling approach that avoids it.
;
; Split by domain across nes_player/core: this file owns the boot sequence,
; NMI dispatch, and the RAMCODE Init/Play trampoline. The trampoline stays
; here (rather than its own file) because call_nsf_play's .if
; NSF_PLAY_NEEDS_REG7_SWAP needs that constant visible at assembly time, not
; just linked in later - ca65's .if can't evaluate a cross-file .import,
; only a same-file "=" constant - and NSF_PLAY_NEEDS_REG7_SWAP only exists
; via song.inc's .include, which in turn can only be .include'd from one
; file (it also carries the .incbin of the raw NSF - a second .include
; elsewhere would duplicate that data in the ROM). ppu.s holds PPU/rendering
; primitives, decimal.s number formatting, input.s controller reading and
; track-switch input, song.s song/track display and the deferred track
; switch main_loop calls into.

.include "../mappers/mapper31.inc"
.include "song.inc"
.include "ppu_regs.inc"

.import __RAMCODE_LOAD__, __RAMCODE_RUN__, __RAMCODE_SIZE__

.import disable_rendering, wait_vblank, enable_rendering
.import upload_font, setup_palette, clear_nametable, upload_image
.import init_apu
.import print_song_info, start_song, handle_track_switch, draw_timer, draw_status
.import read_controller, check_start_button
.import check_left_button, check_right_button
.import scope_init, scope_update, scope_draw, screen_ctrl
.importzp SCREEN_SCOPE

; NSF_STARTING_SONG/NSF_TOTAL_SONGS and the song metadata strings come from
; song.inc (above) - exported here so input.s/song.s can .import them
; without each needing their own .include of song.inc (see the file header
; comment on why that can't be duplicated).
; exportzp/importzp, not plain export/import, even though these aren't
; zero-page addresses: they're small "=" constants used as one-byte
; immediate operands elsewhere (e.g. "cpy #(NSF_TOTAL_SONGS + 1)" in
; input.s) - a plain cross-file export defaults to a 2-byte address size,
; which ld65 then rejects ("Range error") when it's patched into a 1-byte
; immediate.
.exportzp NSF_STARTING_SONG, NSF_TOTAL_SONGS, NSF_IMAGE_BANK, NSF_IMAGE_SPR_BANK
.export song_name_str, artist_str, copyright_str
.exportzp NSF_TRACK_TITLES, NSF_TITLES_BANK
.export track_title_lo, track_title_hi
.exportzp SONG_NAME_COL, ARTIST_COL, COPYRIGHT_COL

; Player state machine: STOPPED holds from boot until the first Left/Right/
; Start press (no track has had NSF_INIT_ADDR called yet, so nmi_handler
; must not call call_nsf_play - see below), and again any time Start stops
; an already-playing track (input.s's check_start_button, no Init call -
; just APU mute + skipping Play). PLAYING is only ever entered from song.s's
; init_current_song, after a real Init call - never set directly from a
; button handler mid-NMI, so call_nsf_play is never reachable before some
; Init has actually run at least once.
PLAYER_STOPPED = 0
PLAYER_PLAYING = 1
.exportzp PLAYER_STOPPED, PLAYER_PLAYING

; TRACK_COL: the centered starting column for song.s's "TRACK cur/total"
; line - computed here, not in song.s, because it depends on NSF_TOTAL_SONGS
; (a same-file "=" constant only here, where song.inc above is .include'd;
; song.s only ever sees it via .importzp, and ca65's .if can't evaluate a
; cross-file import - same restriction as NSF_PLAY_NEEDS_REG7_SWAP above).
;
; print_decimal (decimal.s) always emits exactly 2 digits for 0-99
; (zero-padded) and 3 for 100-255, so - unlike a naive "count digits of the
; current value" - this is the *exact* rendered width of "TRACK " +
; current_song + "/" + NSF_TOTAL_SONGS for any current_song in
; 1..NSF_TOTAL_SONGS, not an approximation: current_song and NSF_TOTAL_SONGS
; always render at the same digit width as each other (both clamped to the
; same 2-or-3-digit floor), so centering on NSF_TOTAL_SONGS's width alone
; already accounts for current_song too.
.if NSF_TOTAL_SONGS >= 100
TRACK_DIGITS = 3
.else
TRACK_DIGITS = 2
.endif
TRACK_TEXT_WIDTH = 6 + TRACK_DIGITS + 1 + TRACK_DIGITS ; "TRACK " + cur + "/" + total
TRACK_COL = 16 - (TRACK_TEXT_WIDTH / 2)                ; 16 = 32-tile screen width / 2
.exportzp TRACK_COL

; Shadow copy of the write-only APU registers $4000-$401F, kept current by
; the NSF's own (patched) stores through the APUSHIM shims and by apu.s's
; own $4015 writes - see NSF2NES.Core/ApuCapture/ApuWritePatcher.cs. Must
; match ApuWritePatcher.ShadowAddress; the generated .cfg ends RAMCODE's
; area right below it. Only meaningful when NSF_APU_CAPTURE = 1.
APU_SHADOW = $02E0
.export APU_SHADOW

.segment "HEADER"
    .byte "NES", $1A       ; iNES magic
    .byte NSF_PRG_ROM_UNITS ; PRG-ROM size in 16KB units, sized per NSF at
                             ; conversion time (song.inc) - see
                             ; NSF2NES.Core/Mapper31CfgGenerator.cs
    .byte 0                 ; CHR-ROM: 0 units = CHR RAM
    .byte $F1                ; flags6: mapper low nibble = 15 (mapper 31), vertical mirroring
    .byte $10                ; flags7: mapper high nibble = 1 (mapper 31)
    .byte 0, 0, 0, 0, 0, 0, 0, 0 ; padding

.segment "VECTORS"
    .addr nmi_handler
    .addr reset_handler
    .addr irq_handler

.segment "ZEROPAGE"
current_song:      .res 1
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

; Trampoline state for call_nsf_init/call_nsf_play (RAMCODE, see below).
; nsf_init_a/x/y stage NSF_INIT_ADDR's call convention (song number / region
; / 0) since call_nsf_init's own prologue needs A for the $5FFF write and
; can't take an argument in A directly. Written immediately before, and read
; immediately after, with no song code running in between, so - unlike a
; value that had to survive across a Play call - these are safe to keep in
; zero page: NSF_REG7_SONG itself is a compile-time constant baked directly
; into call_nsf_init/call_nsf_play (see RAMCODE below), deliberately NOT a
; zero-page variable, because the ripped song code has no reserved zero-page
; range of its own and can - and for at least one real NSF, does - write to
; the same low addresses this player uses for its own bookkeeping. A
; zero-page copy of NSF_REG7_SONG would be one frame's Play call away from
; being clobbered by the song's own code and silently feeding the wrong bank
; into $5FFF on the next call.
nsf_init_a:        .res 1
nsf_init_x:        .res 1
nsf_init_y:        .res 1

; Row counter for upload_image's nametable loop (ppu.s) - scratch, not
; meaningful once boot finishes.
image_row:         .res 1

; Elapsed-time-on-current-track counter, ticked once per real vblank in
; nmi_handler below - see there for why it's frame-counted rather than timed
; any other way, and song.s (draw_timer/init_current_song) for how it's
; drawn and reset on track switches.
timer_frames:      .res 1  ; 0-59, rolls into timer_seconds
timer_seconds:     .res 1  ; 0-59, rolls into timer_minutes
timer_minutes:     .res 1
timer_changed:     .res 1  ; set by nmi_handler once a second, consumed by main_loop - same pattern as track_changed

; player_state: see PLAYER_STOPPED/PLAYING above. status_changed: set by
; check_start_button (input.s) when it stops an already-playing track
; without going through track_changed (i.e. no Init call, just a state flip)
; - consumed by main_loop below to redraw the status line, same deferred-to-
; vblank pattern as track_changed/timer_changed. init_current_song (song.s)
; draws the status line itself as part of its own already-vblank-synced
; redraw on every track switch/restart, and clears this flag there too, so a
; stop that raced right before a track switch doesn't cause a redundant
; second redraw.
player_state:      .res 1
status_changed:    .res 1

; Scratch byte for read_controller's (input.s) double-read validation - see
; there for why a single $4016 read isn't trusted on its own.
controller_read_a: .res 1

; Scratch for upload_image's (ppu.s) per-block attribute read-modify-write
; loop - boot-only, like image_row above, not meaningful once boot finishes.
; See ppu.s for what each one holds.
attr_block_row:    .res 1
attr_block_col:    .res 1
attr_screen_row:   .res 1
attr_screen_col:   .res 1
attr_lo:           .res 1
attr_quadrant:     .res 1
attr_byte:         .res 1

.exportzp current_song, track_changed, controller_state, controller_prev
.exportzp str_ptr_lo, str_ptr_hi, nt_lo, nt_hi
.exportzp dec100, dec10, dec1
.exportzp nsf_init_a, nsf_init_x, nsf_init_y
.exportzp image_row
.exportzp timer_frames, timer_seconds, timer_minutes, timer_changed
.exportzp player_state, status_changed
.exportzp controller_read_a
.exportzp attr_block_row, attr_block_col, attr_screen_row, attr_screen_col
.exportzp attr_lo, attr_quadrant, attr_byte

.segment "CODE"

.proc reset_handler
    ; Inline, not a jsr'd proc: SP is undefined on entry (hardware RESET
    ; doesn't initialize it), and txs below is what defines it. A jsr here
    ; would push its return address at whatever garbage SP currently holds,
    ; then txs would immediately relocate SP to $FF out from under it - the
    ; matching rts would then pop from $0100/$0101 (uninitialized RAM, not
    ; yet cleared) instead of the real return address.
    sei
    cld
    ldx #$FF
    txs

    jsr disable_rendering

    ; Wait for two vblanks so the PPU has stabilized. These PPUSTATUS reads
    ; also reset the PPUADDR/PPUSCROLL address-latch toggle - every PPUADDR
    ; write from here on, including in NMI, is a consistent hi/lo pair, so it
    ; never needs resetting again after this.
    jsr wait_vblank
    jsr wait_vblank

    ; Clears CPU RAM ($0000-$07FF), including the zero page above. Inline,
    ; not a jsr'd proc: this loop's "clear $0100-$01FF" IS the CPU stack, and
    ; at this point that page holds nothing but the 2-byte return address a
    ; jsr here would have just pushed (SP is $FF, only just set above) - the
    ; loop's own x=$FE/$FF iterations would zero that return address out
    ; from under its own rts, sending execution into the zeroed zero page
    ; instead of back here.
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

    jsr copy_ramcode
    jsr copy_apushim
    jsr mapper31_init

    jsr init_apu

    jsr upload_font
    jsr setup_palette
    jsr clear_nametable
    jsr print_song_info
    jsr upload_image
    jsr init_scope_screen

    jsr start_song

    jsr enable_rendering

    jmp main_loop
.endproc

; Reacts to track_changed (set by next_track/prev_track/check_start_button
; in input.s - see there for why controller reading and edge-detection moved
; back into NMI). That's the only flag left for main_loop to react to -
; status_changed/timer_changed are now set AND consumed entirely within
; nmi_handler itself (see the redraw block near its top, main.s) - since
; handle_track_switch's call_nsf_init has genuinely unbounded running time
; (arbitrary ripped audio-driver Init code), it can't move into nmi_handler's
; shared vblank budget the way the small status/timer redraws could; this is
; still where that particular redraw is gated on a fresh vblank edge (see
; set_vram_addr, ppu.s).
.proc main_loop
loop:
    lda track_changed
    beq loop
    jsr handle_track_switch
    jmp loop
.endproc

; Hardware only auto-saves/restores PC and the status flags across an
; interrupt - A/X/Y are NOT preserved, so NMI must save them itself.
;
; Controller reading and Left/Right/Start edge-detection live here, not in
; main_loop, and run once per real vblank, atomically (nothing else
; touches controller_state/controller_prev, and NMI can't preempt itself):
; an earlier version had main_loop free-running (not vblank-gated) and
; reading the controller thousands of times a frame, calling
; next_track/prev_track itself - confirmed to occasionally fire
; next_track/prev_track more than once per physical button press (a track
; would restart repeatedly while the button was held). Moving this back
; into NMI matches how the ripped game's own engine expected to be driven
; (once per vblank) and removes the free-running loop entirely - main_loop
; now only reacts to the track_changed flag set here; status_changed/
; timer_changed are set AND consumed entirely within this handler (see the
; redraw block right after the OAMADDR reset below).
;
; Does do PPUDATA work now, unlike an earlier version of this file (its own
; header comment still describes why that was unsafe when tried after
; call_nsf_play) - the redraw block below runs FIRST, before call_nsf_play,
; specifically to stay safe despite that history: see its own comment for
; why that ordering is what makes it safe. Init-driven redraws
; (draw_track_number, on a track switch) still don't happen here - see
; handle_track_switch (song.s) for why call_nsf_init's unbounded cost means
; that one genuinely can't move into this shared budget. The OAMADDR reset
; below costs a handful of cycles, negligible against the ~2273-cycle
; budget either way.
.proc nmi_handler
    pha
    txa
    pha
    tya
    pha

    ; Reset OAMADDR to 0 every vblank, unconditionally - not because anything
    ; in this player writes it elsewhere (nothing does, upload_image's
    ; one-time OAM load already leaves it at 0 via 256-byte wraparound), but
    ; because the PPU's own sprite-evaluation circuitry uses OAMADDR as a
    ; scratch pointer *while rendering*, every frame, and can leave it
    ; non-zero afterward on real hardware even with completely static OAM
    ; data. If OAMADDR is non-zero when the next frame's rendering begins,
    ; the PPU corrupts the first 8 OAM bytes from whatever OAMADDR & $F8
    ; points at (a documented 2C02 quirk, see nesdev.org/wiki/PPU_OAM
    ; "Byte 0-3" / "OAMADDR precautions") - standard practice on real NES
    ; games is exactly this: reset OAMADDR once per vblank regardless of
    ; whether OAM is actually rewritten that frame. Explains sprites (the
    ; --image PNG's corrective layer, res/image.s) intermittently glitching
    ; without any of our own code ever touching OAM after boot.
    lda #$00
    sta OAMADDR

    ; Redraw a pending status/timer change (set by check_start_button's stop
    ; branch, or the timer tick further below, on the PREVIOUS pass through
    ; this handler) FIRST, before call_nsf_play - this is what makes it safe
    ; to do PPUDATA work from inside nmi_handler at all, unlike the redraw
    ; this file's own history already tried doing here once (see the file
    ; header comment) and reverted twice: nmi_handler running AT ALL is
    ; itself proof a fresh vblank just started (that's what triggers NMI),
    ; so nothing has touched the ~2273-cycle budget yet at this exact point
    ; - draw_status/draw_timer's few hundred cycles are guaranteed to fit.
    ; Doing this same work AFTER call_nsf_play, like the reverted attempts
    ; did, loses that guarantee: call_nsf_play's own cost is unknown and
    ; uncontrolled (arbitrary ripped audio-driver code), so by the time
    ; control returned here the budget could already be mostly or entirely
    ; spent, and PPUDATA writes past that point corrupt the picture instead
    ; of just tearing. draw_status/draw_timer each force PPUMASK off via
    ; set_vram_addr (ppu.s, through ppu_goto) to make their own writes safe,
    ; so enable_rendering has to run right after each to restore it -
    ; nmi_handler doesn't touch PPUMASK anywhere else, so leaving it off
    ; would blank the screen for good.
    ;
    ; On the oscilloscope screen (scope.s) its strips are drawn here instead,
    ; same reasoning, and the main screen's status/timer flags are left
    ; pending until it's shown again. enable_rendering then runs every frame,
    ; also when nothing was drawn, so a Select toggle (set after Play, below)
    ; takes effect here, at the start of a frame, without tearing.
    lda screen_ctrl
    beq main_screen_redraw
    jsr scope_draw
    lda #$00
    sta PPUSCROLL
    sta PPUSCROLL
    jmp redraw_done
main_screen_redraw:
    lda status_changed
    beq check_timer_redraw
    lda #$00
    sta status_changed
    jsr draw_status
check_timer_redraw:
    lda timer_changed
    beq redraw_done
    lda #$00
    sta timer_changed
    jsr draw_timer
redraw_done:
    jsr enable_rendering

    ; Only run the song's own Play routine while actually playing - at boot
    ; (PLAYER_STOPPED) NSF_INIT_ADDR has never been called for any song yet,
    ; and calling Play before any Init is undefined per the NSF spec (real
    ; engines assume Init has already set up their internal state); while
    ; stopped (Start toggled it off), skipping this is what actually keeps
    ; the engine's note timers frozen (apu_mute, called from
    ; check_start_button below, silences the hardware channels, but only
    ; skipping Play stops the engine driving them further).
    lda player_state
    cmp #PLAYER_PLAYING
    bne skip_play
    jsr call_nsf_play
skip_play:
    jsr read_controller
    jsr check_start_button
    jsr check_left_button
    jsr check_right_button
    jsr check_select_button

    lda controller_state
    sta controller_prev

    ; Oscilloscope tiles for the next frame, from what this Play just wrote.
    lda screen_ctrl
    beq scope_done
    jsr scope_update
scope_done:

    ; Timer tick: counts real vblanks, not any hardware clock - NTSC runs
    ; ~60.0988 Hz, not exactly 60, so this drifts a few seconds an hour, which
    ; is fine for an on-screen "time played" display and matches how this
    ; kind of counter is conventionally done on NES. Only sets a flag here
    ; (timer_changed) - the actual redraw happens at the top of THIS SAME
    ; handler, but only on the NEXT pass (see the redraw block above), never
    ; from later in this same pass: call_nsf_play/read_controller/the button
    ; checks above have already run by this point, so the budget guarantee
    ; the redraw block's own comment describes no longer holds here.
    ;
    ; Only ticks while actually playing - otherwise a stopped track's
    ; displayed time kept climbing even though nothing was playing.
    ; check_start_button (input.s) zeroes timer_frames/seconds/minutes right
    ; when it stops a track, so skipping the tick here is what keeps the
    ; display frozen at 0:00 afterward instead of resuming from wherever it
    ; left off.
    lda player_state
    cmp #PLAYER_PLAYING
    bne timer_tick_done

    inc timer_frames
    lda timer_frames
    cmp #60
    bne timer_tick_done
    lda #$00
    sta timer_frames
    inc timer_seconds
    lda timer_seconds
    cmp #60
    bne timer_second_ticked
    lda #$00
    sta timer_seconds
    inc timer_minutes
timer_second_ticked:
    lda #$01
    sta timer_changed
timer_tick_done:

    pla
    tay
    pla
    tax
    pla

    rti
.endproc

; Copies RAMCODE (call_nsf_init/call_nsf_play below) from its ROM load
; location into RAM, where it actually executes from - see mappers/mapper31.cfg
; and README.md "Mapper 31: driver code must live at $F000". Must run before
; the first call_nsf_init/call_nsf_play; safe to run anywhere in reset_handler
; before that, since slot 7 still shows our own driver bank at reset (the one
; guarantee Mapper 31 hardware makes at power-on) and RAMCODE's load location
; lives in that same bank. Assumes __RAMCODE_SIZE__ fits in a byte - true for
; the two small trampoline routines this holds.
.proc copy_ramcode
    ldx #0
loop:
    lda __RAMCODE_LOAD__,x
    sta __RAMCODE_RUN__,x
    inx
    cpx #<__RAMCODE_SIZE__
    bne loop
    rts
.endproc

; Copies the APU store shims (APUSHIM, generated into song.inc) from the
; driver bank to the RAM block the converter reserved for them. Uses
; str_ptr/nt as scratch pointers - nothing else is using them this early in
; boot. Not a .proc so the .if can see NSF_APU_CAPTURE (see call_nsf_play).
copy_apushim:
.if NSF_APU_CAPTURE
.import __APUSHIM_LOAD__, __APUSHIM_RUN__, __APUSHIM_SIZE__
    lda #<__APUSHIM_LOAD__
    sta str_ptr_lo
    lda #>__APUSHIM_LOAD__
    sta str_ptr_hi
    lda #<__APUSHIM_RUN__
    sta nt_lo
    lda #>__APUSHIM_RUN__
    sta nt_hi
    ldy #0
    ldx #>__APUSHIM_SIZE__
    beq @tail
@page:
    lda (str_ptr_lo),y
    sta (nt_lo),y
    iny
    bne @page
    inc str_ptr_hi
    inc nt_hi
    dex
    bne @page
@tail:
    cpy #<__APUSHIM_SIZE__
    beq @done
    lda (str_ptr_lo),y
    sta (nt_lo),y
    iny
    bne @tail
@done:
.endif
    rts

; The oscilloscope screen only exists when the converter could patch the
; NSF's APU stores (NSF_APU_CAPTURE, song.inc) - otherwise there's nothing to
; show, so Select does nothing. Not .procs so the .if can see the constant
; (see call_nsf_play).
init_scope_screen:
.if NSF_APU_CAPTURE
    jmp scope_init
.else
    rts
.endif

BTN_SELECT = $20

; Select toggles between the main and oscilloscope screens. Only flips
; screen_ctrl; the next NMI's enable_rendering applies it.
check_select_button:
.if NSF_APU_CAPTURE
    lda controller_state
    and #BTN_SELECT
    beq @done
    lda controller_prev
    and #BTN_SELECT
    bne @done
    lda screen_ctrl
    eor #SCREEN_SCOPE
    sta screen_ctrl
    beq @done
    jsr scope_update            ; fresh tiles before the first scope frame
@done:
.endif
    rts

.proc irq_handler
    rti
.endproc

; RAMCODE: the Init/Play call trampoline. Must run from RAM (see
; mappers/mapper31.cfg and copy_ramcode above), not from ROM, because both
; routines temporarily bankswitch slot 7 ($F000-$FFFF) away from our own
; driver bank to the song's own page (NSF_REG7_SONG) for the duration of the
; JSR into NSF_INIT_ADDR/NSF_PLAY_ADDR - those addresses may themselves live
; in that slot. If this trampoline's own code (and its RTS return address)
; were also in that slot, returning from the call would fetch whatever the
; song's page happens to hold at that offset instead of our own next
; instruction. RAM is unaffected by PRG bankswitching, so it stays reachable
; throughout the swap - see README.md "Mapper 31: driver code must live at
; $F000".
.segment "RAMCODE"

; Calls NSF_INIT_ADDR with A/X/Y taken from nsf_init_a/x/y (init_current_song,
; song.s, stages these first, since this proc's own prologue needs A for the
; $5FFF write and so can't accept the song-number argument directly in A).
;
; Re-runs mapper31_init first, every time, not just once at power-on: Play
; is free to dynamically rebank registers 0-6 as a track plays (that's the
; whole point of native Mapper 31 passthrough), so by the time a track
; switch happens those registers have drifted away from nsf_bankswitch_init.
; Init is defined to run against the header's declared starting layout, not
; whatever the previous track's Play calls happened to leave behind -
; skipping this reset fed the new track's Init whatever stale banks were
; still selected, which is what caused it to intermittently break on a
; track switch. mapper31_init runs safely from here (RAM): slot 7 is still
; the driver's own bank at this point (the swap below hasn't happened yet),
; which is exactly where nsf_bankswitch_init itself lives, and mapper31_init
; writes the *same* driver page back to register 7 as part of the 8-byte
; copy, so slot 7 never actually moves out from under its own execution.
.export call_nsf_init
.proc call_nsf_init
    jsr mapper31_init
    lda #NSF_REG7_SONG
    sta $5FFF
    lda nsf_init_a
    ldx nsf_init_x
    ldy nsf_init_y
    jsr NSF_INIT_ADDR
    lda #NSF_DRIVER_REG7
    sta $5FFF
    rts
.endproc

; Calls NSF_PLAY_ADDR (no arguments, per the NSF spec's Play calling
; convention). Only pre-swaps register 7 to NSF_REG7_SONG when Play's own
; entry point needs it (NSF_PLAY_NEEDS_REG7_SWAP, see SongIncGenerator.cs) -
; otherwise register 7 is left exactly as the song's own code last set it,
; the same "native passthrough" dynamic bankswitching registers 0-6 already
; get, so a song that dynamically re-banks register 7 between Play calls
; isn't fought every frame.
;
; Not a .proc: ca65's .if can't see a file-scope "=" constant from inside a
; .proc's nested scope ("Constant expression expected"), so this uses a
; plain label instead - no local labels here that would need proc scoping
; anyway.
.export call_nsf_play
call_nsf_play:
.if NSF_PLAY_NEEDS_REG7_SWAP
    lda #NSF_REG7_SONG
    sta $5FFF
.endif
    jsr NSF_PLAY_ADDR
    lda #NSF_DRIVER_REG7
    sta $5FFF
    rts

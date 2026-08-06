; NSF2NES player - entry point for the Mapper 31 (plain 2A03, no expansion
; audio) target.
;
; Boots into a static "Now Playing" screen (song name / artist / copyright /
; track number) and plays NSF_STARTING_SONG via NMI-driven calls to
; NSF_PLAY_ADDR - real NSF sound engines were written expecting a
; hardware-precise, once-per-vblank call, and calling Play from a software
; poll loop instead measurably dragged the tempo on a real bankswitching NSF
; (some Play routines' own pacing logic assumes the NMI-exact cadence).
; Start/Select on controller 1 switch to the next/previous track (wrapping
; at NSF_TOTAL_SONGS), re-calling NSF_INIT_ADDR and redrawing the track
; number - song name/artist/copyright never change, since the NSF header
; only has one of each for the whole file. Controller reading and edge
; detection also happen in NMI, once per vblank (see nmi_handler) - a
; free-running main-loop poll reading it thousands of times a frame instead
; occasionally double-fired a track switch while a button was held. See
; README.md "How it works".
;
; NSF_INIT_ADDR/NSF_PLAY_ADDR may themselves live inside $F000-$FFFF
; (verified against a real NSF that does, *Monster in my Pocket*), the same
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

.import disable_rendering, wait_vblank, enable_rendering, set_ppu_ctrl
.importzp PPUCTRL_NMI_OFF
.import upload_font, setup_palette, clear_nametable, upload_image
.import init_apu
.import print_song_info, start_song, handle_track_switch, draw_timer
.import read_controller, check_start_button, check_select_button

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
.exportzp NSF_STARTING_SONG, NSF_TOTAL_SONGS, NSF_IMAGE_BANK
.export song_name_str, artist_str, copyright_str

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

.exportzp current_song, track_changed, controller_state, controller_prev
.exportzp str_ptr_lo, str_ptr_hi, nt_lo, nt_hi
.exportzp dec100, dec10, dec1
.exportzp nsf_init_a, nsf_init_x, nsf_init_y
.exportzp image_row
.exportzp timer_frames, timer_seconds, timer_minutes, timer_changed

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
    jsr mapper31_init

    jsr init_apu

    jsr upload_font
    jsr setup_palette
    jsr clear_nametable
    jsr print_song_info
    jsr upload_image

    jsr start_song

    jsr enable_rendering

    jmp main_loop
.endproc

; Reacts to two flags nmi_handler (below) sets: track_changed (set by
; next_track/prev_track in input.s - see there for why controller reading and
; edge-detection moved back into NMI) and timer_changed (set once a real
; second has elapsed). Both the actual track switch (handle_track_switch,
; song.s) and the timer redraw (draw_timer, song.s) need PPU writes gated on
; a fresh vblank edge - see set_vram_addr (ppu.s) and handle_track_switch for
; why that can't happen from inside nmi_handler itself. Track switches take
; priority when both are pending in the same pass, but that's incidental
; (handle_track_switch's own wait_vblank + call_nsf_init already takes long
; enough that the timer's up-to-1-second slack is never actually visible).
.proc main_loop
loop:
    lda track_changed
    beq check_timer
    jsr handle_track_switch
    jmp loop
check_timer:
    lda timer_changed
    beq loop
    lda #$00
    sta timer_changed

    lda #PPUCTRL_NMI_OFF       ; NMI off, sprite pattern table bit preserved
                                ; (see PPUCTRL_NMI_OFF, ppu.s - a bare #$00
                                ; here flipped sprites to the wrong pattern
                                ; table for however long NMI stayed off,
                                ; corrupting them for the rest of that frame
                                ; if this window landed mid-render). Also the
                                ; same call_nsf_play-vs-vblank-budget hazard
                                ; as handle_track_switch below: without NMI
                                ; off, nmi_handler could fire mid-write and
                                ; eat enough of the vblank window that
                                ; draw_timer's PPUDATA writes spill into
                                ; active rendering, tearing that frame.
    jsr set_ppu_ctrl
    jsr wait_vblank
    jsr draw_timer
    jsr enable_rendering       ; NMI back on - PPUSTATUS's vblank flag is
                                ; still set at this point (draw_timer's
                                ; writes are quick, well inside the same
                                ; vblank period wait_vblank just caught), so
                                ; turning NMI back on here fires an immediate
                                ; NMI per the 2C02's documented "late enable"
                                ; behavior - call_nsf_play still runs this
                                ; frame, just after our writes instead of
                                ; competing with them, not skipped.
    jmp loop
.endproc

; Hardware only auto-saves/restores PC and the status flags across an
; interrupt - A/X/Y are NOT preserved, so NMI must save them itself.
;
; Controller reading and Start/Select edge-detection live here, not in
; main_loop, and run once per real vblank, atomically (nothing else touches
; controller_state/controller_prev, and NMI can't preempt itself): an
; earlier version had main_loop free-running (not vblank-gated) and reading
; the controller thousands of times a frame, calling next_track/prev_track
; itself - confirmed to occasionally fire next_track/prev_track more than
; once per physical button press (a track would restart repeatedly while
; the button was held). Moving this back into NMI matches how the ripped
; game's own engine expected to be driven (once per vblank) and removes the
; free-running loop entirely - main_loop now only reacts to the
; track_changed flag next_track/prev_track (input.s) set here.
;
; Deliberately does no VRAM/PPUDATA work of any kind (beyond what
; call_nsf_play's ripped audio code might do on its own): nmi_handler's real
; time budget is the ~2273-cycle vblank window *shared* with call_nsf_play,
; whose own cost is unknown/uncontrolled (arbitrary ripped code) - see
; set_vram_addr (ppu.s) and handle_track_switch (song.s) for why the
; track-number redraw runs from main_loop instead, not here. The OAMADDR
; reset below is the one exception, and deliberately not skipped: it's not a
; VRAM write and costs a handful of cycles, negligible against the
; ~2273-cycle budget.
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

    jsr call_nsf_play
    jsr read_controller
    jsr check_start_button
    jsr check_select_button

    lda controller_state
    sta controller_prev

    ; Timer tick: counts real vblanks, not any hardware clock - NTSC runs
    ; ~60.0988 Hz, not exactly 60, so this drifts a few seconds an hour, which
    ; is fine for an on-screen "time played" display and matches how this
    ; kind of counter is conventionally done on NES. Only touches PPU-facing
    ; state indirectly (timer_changed, consumed by main_loop) - never writes
    ; PPU registers itself, so it's safe here despite nmi_handler's own
    ; "no PPU work" rule above (that rule is about the shared vblank-cycle
    ; budget with call_nsf_play and about VRAM writes specifically).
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

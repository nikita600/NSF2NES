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
; Known cosmetic issue: switching tracks causes a brief one-frame screen
; tear, since the redraw below runs in forced blank triggered from the main
; loop (not vblank-synced). Fixing that without reintroducing worse PPU
; corruption (writing from NMI overran the vblank budget - see git history)
; needs more care than a quick pass; leaving it for now.

.include "../mappers/mapper31.inc"
.include "../res/font.inc"
.include "song.inc"

.import __RAMCODE_LOAD__, __RAMCODE_RUN__, __RAMCODE_SIZE__

BTN_SELECT = $20
BTN_START  = $10

TRACK_ROW = 17
TEXT_COL  = 2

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
current_song:     .res 1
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

.segment "CODE"

track_label: .byte "TRACK ", 0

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

    ; Wait for two vblanks so the PPU has stabilized. These $2002 reads also
    ; reset the $2006/$2005 address-latch toggle - every $2006 write from
    ; here on, including in NMI, is a consistent hi/lo pair, so it never
    ; needs resetting again after this.
    jsr wait_vblank
    jsr wait_vblank

    ; Clears CPU RAM ($0000-$07FF), including the zero page above. Inline,
    ; not a jsr'd proc: this loop's "clear $0100-$01FF" IS the CPU stack, and
    ; at this point that page holds nothing but the 2-byte return address a
    ; jsr here would have just pushed (SP is $FF, only just set by
    ; init_stack) - the loop's own x=$FE/$FF iterations would zero that
    ; return address out from under its own rts, sending execution into the
    ; zeroed zero page instead of back here.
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

    jsr start_song
    jsr reset_scroll

    jsr enable_rendering

    jmp main_loop
.endproc

; Turns off NMI and rendering. Needed before the vblank wait below runs -
; NMI must be off since nmi_handler isn't ready to run yet (RAMCODE isn't
; copied, current_song isn't set), and rendering must be off before any PPU
; setup touches $2006/$2007.
.proc disable_rendering
    lda #$00
    sta $2000
    sta $2001
    rts
.endproc

; Polls $2002 until the vblank flag (bit 7) is set.
.proc wait_vblank
:   bit $2002
    bpl :-
    rts
.endproc

.proc init_apu
    lda #$0F
    sta $4015                ; enable pulse 1/2, triangle, noise
    lda #$40
    sta $4017                ; disable APU frame IRQ
    rts
.endproc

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

.proc enable_rendering
    lda #$0A
    sta $2001                ; rendering on - background only, no sprites (OAM
                               ; is never initialized, so leaving sprites
                               ; enabled draws garbage from power-on OAM state)
    lda #$80
    sta $2000                ; NMI on - NSF_PLAY_ADDR now runs once per frame
                               ; via nmi_handler, see the file header comment.
    rts
.endproc

; Only reacts to track_changed (set by next_track/prev_track, called from
; nmi_handler below - see there for why controller reading and
; edge-detection moved back into NMI). The actual switch is deferred to
; handle_track_switch, called from here rather than done from nmi_handler
; directly: NSF_INIT_ADDR (game code, unknown/uncontrolled running time) and
; the PPU writes in init_current_song must not run inside an NMI handler
; with rendering on, or they could miss the ~2273-cycle vblank window and
; corrupt the picture by writing mid-scanline - see git history.
.proc main_loop
loop:
    lda track_changed
    beq loop
    jsr handle_track_switch
    jmp loop
.endproc

.proc handle_track_switch
    lda #$00
    sta track_changed

    lda #$00
    sta $2000                ; NMI off - init_current_song's call_nsf_init
                               ; does its own register-7 swap (see RAMCODE
                               ; below); an NMI (Play) firing mid-swap would
                               ; vector through the song's page, not ours.
    lda #$00
    sta $2001                ; forced blank for the duration of the switch
    jsr init_current_song
    jsr reset_scroll
    jsr enable_rendering
    rts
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
; track_changed flag next_track/prev_track set here.
.proc nmi_handler
    pha
    txa
    pha
    tya
    pha

    jsr call_nsf_play
    jsr read_controller
    jsr check_start_button
    jsr check_select_button

    lda controller_state
    sta controller_prev

    pla
    tay
    pla
    tax
    pla

    rti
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

; Calls NSF_INIT_ADDR with A/X/Y taken from nsf_init_a/x/y (init_current_song
; stages these first, since this proc's own prologue needs A for the $5FFF
; write and so can't accept the song-number argument directly in A).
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

; Both procs below only touch current_song and track_changed - cheap and
; fast, safe to call every frame from nmi_handler. See "main_loop" above for
; why the actual switch (NSF_INIT_ADDR + redraw) is not done here.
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

; Calls NSF_INIT_ADDR (via the call_nsf_init trampoline, see RAMCODE below)
; for current_song (converting it to the zero-based song number the NSF Init
; routine expects) and redraws the track number.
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

; Converts A (0-255) to decimal and prints it at the PPU address already set
; via ppu_goto - the hundreds digit is skipped when zero, matching how
; draw_track_number's "current/total" pair should look (no leading zero).
.proc print_decimal
    jsr byte_to_decimal
    lda dec100
    cmp #'0'
    beq no_hundreds
    jsr ascii_to_tile
    sta $2007
no_hundreds:
    lda dec10
    jsr ascii_to_tile
    sta $2007
    lda dec1
    jsr ascii_to_tile
    sta $2007
    rts
.endproc

; Copies the font (see res/font.s, res/font.inc) into PPU pattern table 0
; ($0000-$0FFF) - CHR is RAM (see the iNES header's CHR-ROM size of 0), so
; it must be uploaded by the CPU before anything is visible.
.proc upload_font
    lda #$00
    sta $2006
    lda #$00
    sta $2006

    lda #<font_chr
    sta str_ptr_lo
    lda #>font_chr
    sta str_ptr_hi

    ldx #(FONT_SIZE / 256)
    ldy #0
page_loop:
    lda (str_ptr_lo),y
    sta $2007
    iny
    bne page_loop
    inc str_ptr_hi
    dex
    bne page_loop
    rts
.endproc

; Background palette 0: entry 0 (universal background) black, entry 1
; (the font's "on" pixels) white. Entries 2-3 and all other palettes are
; unused - the font is monochrome and nothing else is drawn.
.proc setup_palette
    lda #$3F
    sta $2006
    lda #$00
    sta $2006

    lda #$0F
    sta $2007
    lda #$30
    sta $2007
    lda #$30
    sta $2007
    lda #$30
    sta $2007
    rts
.endproc

; Fills nametable 0 and its attribute table ($2000-$23FF, 1024 bytes) with
; tile 0 (space - see res/font.s) / attribute 0 (palette 0), both of which
; are the desired blank state, so one plain fill covers both.
.proc clear_nametable
    lda #$20
    sta $2006
    lda #$00
    sta $2006

    lda #$00
    ldx #4
    ldy #0
page_loop:
    sta $2007
    iny
    bne page_loop
    dex
    bne page_loop
    rts
.endproc

; $2005 (scroll) and $2006 (VRAM address) share the same internal PPU
; latches: whatever address ppu_goto last set becomes the scroll position
; once rendering starts, unless this runs afterwards to reset it to (0,0).
; Must be called after all $2006/$2007 use and before enabling rendering.
.proc reset_scroll
    lda #$00
    sta $2005
    sta $2005
    rts
.endproc

; Sets the PPU address (via $2006) to nametable row A, column X.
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

    lda nt_hi                  ; nt += $2000 (base's low byte is 0)
    clc
    adc #$20
    sta $2006
    lda nt_lo
    sta $2006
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
    sta $2007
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

; Converts A (0-255) into three ASCII decimal digits (dec100/dec10/dec1).
.proc byte_to_decimal
    ldx #0
hundreds:
    cmp #100
    bcc hundreds_done
    sbc #100
    inx
    jmp hundreds
hundreds_done:
    stx dec100

    ldx #0
tens:
    cmp #10
    bcc tens_done
    sbc #10
    inx
    jmp tens
tens_done:
    stx dec10
    sta dec1

    lda dec100
    ora #'0'
    sta dec100
    lda dec10
    ora #'0'
    sta dec10
    lda dec1
    ora #'0'
    sta dec1
    rts
.endproc

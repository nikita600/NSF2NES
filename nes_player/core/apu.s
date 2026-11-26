; APU domain: sound-chip enable at boot. Called once from reset_handler
; (main.s).

.export init_apu, apu_mute, apu_unmute
.import APU_SHADOW

; The player's own $4015 writes also go to the APU shadow (main.s), so it
; reflects channels muted by Start, not just what the song last wrote.
APU_SHADOW_STATUS = APU_SHADOW + $15

.segment "CODE"

.proc init_apu
    lda #$0F
    sta $4015                ; enable pulse 1/2, triangle, noise
    sta APU_SHADOW_STATUS
    lda #$40
    sta $4017                ; disable APU frame IRQ
    rts
.endproc

; Silences all four 2A03 channels ($4015 = 0) for the stopped state -
; input.s's check_start_button calls this directly when Start stops a
; playing track. Skipping call_nsf_play alone isn't enough to actually go
; quiet: length counters/envelopes are hardware state that keeps running
; independently of the CPU once set, so a held note would otherwise keep
; sounding for as long as playback stays stopped.
.proc apu_mute
    lda #$00
    sta $4015
    sta APU_SHADOW_STATUS
    rts
.endproc

; Re-enables the same four channels init_apu does at boot. Called from
; song.s's init_current_song whenever a track (re)starts, unconditionally -
; covering both a fresh track switch and restarting one Start had stopped,
; without relying on NSF_INIT_ADDR itself to rewrite $4015.
.proc apu_unmute
    lda #$0F
    sta $4015
    sta APU_SHADOW_STATUS
    rts
.endproc

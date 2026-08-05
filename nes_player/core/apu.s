; APU domain: sound-chip enable at boot. Called once from reset_handler
; (main.s).

.export init_apu

.segment "CODE"

.proc init_apu
    lda #$0F
    sta $4015                ; enable pulse 1/2, triangle, noise
    lda #$40
    sta $4017                ; disable APU frame IRQ
    rts
.endproc

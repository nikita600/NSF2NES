; Per-NSF data for the current hand-wired test build.
;
; TODO: this file is a checked-in test fixture (Mega Man 3, NTSC, no
; expansion audio, no bankswitching). NSF2NES.Cli will generate an
; equivalent file per NSF once the converter pipeline exists - see
; README.md "How it works" / "Usage".

NSF_STARTING_SONG = 1
NSF_INIT_ADDR     = $8003
NSF_PLAY_ADDR     = $8000

.segment "CODE"
.export nsf_bankswitch_init
nsf_bankswitch_init:
    ; This NSF's header bankswitch table is all zero ("no bankswitching"),
    ; but mapper31_init must still be called with an *identity* mapping
    ; (bank N -> slot N): only $5FFF defaults to a defined value at power-on
    ; ($FF, i.e. the last bank), $5FF8-$5FFE are otherwise undefined
    ; hardware state. See mappers/mapper31.s.
    .byte 0, 1, 2, 3, 4, 5, 6, 7

.segment "NSFDATA"
    ; Raw NSF data with the 128-byte header stripped, loaded starting at
    ; NSF_LOAD_ADDR ($8000) - PRG must start at the memory area's base for
    ; this to be true, see mappers/mapper31.cfg.
    .incbin "../../NSF/Mega Man 3 (1990)(Bunbun - Capcom)(17 Songs).nsf", $80

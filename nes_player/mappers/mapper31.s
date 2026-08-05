; Mapper 31 (NSF) hardware abstraction layer.
;
; Bank-select registers $5FF8-$5FFF map directly onto eight 4KB PRG pages at
; $8000-$8FFF .. $F000-$FFFF. This is the same convention the NSF format
; itself uses for its own bankswitching, so runtime bank switches performed
; by the ripped NSF driver code work without any translation on this target
; - see README.md "Target mapper selection".
;
; Power-on state: only $5FFF is defined at reset (set to $FF, i.e. the last
; bank, so the CPU vectors at $F000-$FFFF are always reachable). $5FF8-$5FFE
; are undefined hardware state otherwise - callers must always run this,
; even for NSFs whose header bankswitch table is all zero ("does not use
; bankswitching"); in that case song.inc must still provide an identity
; mapping (0, 1, 2, ..., 7) as nsf_bankswitch_init, not the literal zeros.
;
; The eighth byte (register $5FFF, slot $F000-$FFFF) is always the player's
; own page - the true last physical bank of the ROM, whatever size it ends up
; being (mappers/mapper31.cfg is generated per NSF by
; NSF2NES.Core/Mapper31CfgGenerator.cs, CODE always pinned at $F000 in that
; last bank) - never whatever the NSF header's own table says for that slot;
; see NSF2NES.Core/SongIncGenerator.cs. This is safe for NSFs that never read
; meaningful data from $F000-$FFFF; see core/song.inc.

.export mapper31_init
.import nsf_bankswitch_init

.segment "CODE"

; Always called once from reset_handler. Copies the eight bankswitch init
; bytes (nsf_bankswitch_init, provided by song.inc) into $5FF8-$5FFF.
.proc mapper31_init
    ldx #0
loop:
    lda nsf_bankswitch_init,x
    sta $5FF8,x
    inx
    cpx #8
    bne loop
    rts
.endproc

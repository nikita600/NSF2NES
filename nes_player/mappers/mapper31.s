; Mapper 31 (NSF) hardware abstraction layer.
;
; Bank-select registers $5FF8-$5FFF map directly onto eight 4KB PRG pages at
; $8000-$8FFF .. $F000-$FFFF. This is the same convention the NSF format
; itself uses for its own bankswitching, so runtime bank switches performed
; by the ripped NSF driver code work without any translation on this target
; - see README.md "Target mapper selection".

.export mapper31_init

.segment "CODE"

; Copies the NSF header's bankswitch init table into $5FF8-$5FFF so the
; ripped NSF data is mapped exactly as the header specifies.
.proc mapper31_init
    ; TODO: copy the bankswitch_init_table (patched in by NSF2NES) into
    ; $5FF8-$5FFF.
    rts
.endproc

; Standard NESDev names for the PPU-facing memory-mapped registers
; ($2000-$2007) - see https://www.nesdev.org/wiki/PPU_registers.

PPUCTRL   = $2000
PPUCTRL_NMI = $80      ; PPUCTRL bit 7: NMI on vblank
PPUMASK   = $2001
PPUSTATUS = $2002
OAMADDR   = $2003
OAMDATA   = $2004
PPUSCROLL = $2005
PPUADDR   = $2006
PPUDATA   = $2007

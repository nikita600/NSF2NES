# Builds the Mapper 31 player scaffold with ca65/ld65.
# Requires cc65 (ca65, ld65) on PATH: https://cc65.github.io/
#
# This is a dev-time sanity build of the boot/vector code in core/main.s,
# not the real per-NSF build (that will be driven by NSF2NES.Cli).

$ErrorActionPreference = "Stop"

New-Item -ItemType Directory -Force -Path obj | Out-Null

ca65 core/main.s -o obj/main.o
ca65 mappers/mapper31.s -o obj/mapper31.o
ld65 -C mappers/mapper31.cfg -o nes_player.nes obj/main.o obj/mapper31.o

Write-Host "Built nes_player.nes"

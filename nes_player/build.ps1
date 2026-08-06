# Builds the Mapper 31 player with ca65/ld65 - for asm-side dev/debugging
# without going through the C# pipeline.
#
# Requires core/song.inc, mappers/mapper31.cfg, res/image.inc, and res/image.s
# to already exist: all four are generated together by running the
# NSF2NES.Cli converter once (NSF2NES.Cli/Program.cs -> SongIncGenerator /
# Mapper31CfgGenerator / ImageIncGenerator, see README.md "Usage"), or write
# them by hand.
#
# Toolchain lookup: uses the project-local cc65 install at ../cc65/bin if
# present (see README.md "Toolchain setup"), otherwise falls back to
# ca65/ld65 on PATH.

$ErrorActionPreference = "Stop"

# Native EXEs don't raise terminating errors on a non-zero exit code, so
# $ErrorActionPreference alone won't stop the script - check manually.
function Invoke-Tool {
    & $args[0] $args[1..($args.Length - 1)]
    if ($LASTEXITCODE -ne 0) {
        throw "$($args[0]) failed with exit code $LASTEXITCODE"
    }
}

$vendoredBin = Join-Path $PSScriptRoot "..\cc65\bin"
$ca65 = Join-Path $vendoredBin "ca65.exe"
$ld65 = Join-Path $vendoredBin "ld65.exe"

if (-not (Test-Path $ca65)) {
    $ca65 = "ca65"
    $ld65 = "ld65"
}

Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force -Path obj | Out-Null

    $coreSources = "main", "apu", "ppu", "decimal", "input", "song"
    foreach ($name in $coreSources) {
        Invoke-Tool $ca65 "core/$name.s" -o "obj/$name.o"
    }
    Invoke-Tool $ca65 mappers/mapper31.s -o obj/mapper31.o
    Invoke-Tool $ca65 res/font.s -o obj/font.o
    Invoke-Tool $ca65 res/image.s -o obj/image.o

    $objFiles = ($coreSources | ForEach-Object { "obj/$_.o" }) + "obj/mapper31.o", "obj/font.o", "obj/image.o"
    Invoke-Tool $ld65 -C mappers/mapper31.cfg -o nes_player.nes @objFiles

    Write-Host "Built nes_player.nes"
}
finally {
    Pop-Location
}

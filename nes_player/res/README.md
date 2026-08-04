# res

`font.s` — a 5x7 dot-matrix font, ASCII $20 (space) - $5A ('Z') contiguous,
covering digits, uppercase letters, and the punctuation used in NSF header
metadata (`. , ' - & : < > ? /`). Generated output - edit the `GLYPHS` table
in `../scripts/gen_font.py` and re-run it, don't hand-edit `font.s`. The
font itself is CHR RAM, uploaded to the PPU by `core/main.s`
(`upload_font`) at boot, not baked into the iNES header's CHR-ROM.

`font.inc` — the `.import`/size declarations `core/main.s` needs to use it.

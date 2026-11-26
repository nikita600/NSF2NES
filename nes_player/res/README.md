# res

`font.s` — a bold 7x7 NES-style font, ASCII $20 (space) - $5A ('Z') contiguous,
covering digits, uppercase letters, and the punctuation used in NSF header
metadata (`. , ' - & : ; < > ? / ! ( ) " + =`). Generated output - edit the `GLYPHS` table
in `../scripts/gen_font.py` and re-run it, don't hand-edit `font.s`. The
font itself is CHR RAM, uploaded to the PPU by `core/main.s`
(`upload_font`) at boot, not baked into the iNES header's CHR-ROM.

`font.inc` — the `.import`/size declarations `core/main.s` needs to use it.

`image.s` / `image.inc` — the optional `--image` menu artwork (top-right
corner of the screen, see root README.md "Menu artwork (--image)"). Build
artifacts, not checked in: regenerated on every conversion by
`NSF2NES.Core/ImageIncGenerator.cs`, even when `--image` isn't passed (in
which case they hold placeholder data and `core/ppu.s`'s `upload_image` is a
no-op) - same convention as `core/song.inc`/`mappers/mapper31.cfg`. The
loader itself (`upload_image`) is hand-written in `core/ppu.s`, not
generated.

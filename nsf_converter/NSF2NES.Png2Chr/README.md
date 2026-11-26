# png2chr

Converts a PNG into NES CHR/nametable/attributes/palette/OAM using two layers
(background + sprites). Sprites paint over the background where it can't hit the
target color, giving up to 25 colors per screen and up to 7 per 16x16 block.

`NSF2NES.Png2Chr` is the library (used by `NSF2NES.Core` and `NSF2NES.Gui`);
`NSF2NES.Png2Chr.Cli` is the `png2chr` executable. No external dependencies.

## Usage

```
dotnet run --project nsf_converter/NSF2NES.Png2Chr.Cli -- picture.png -o out --sprite-height 16
dotnet run --project nsf_converter/NSF2NES.Png2Chr.Cli -- decode out    # rebuild image from output to verify
```

| Option | Default | |
|---|---|---|
| `-o, --out` | `nes_out` | output directory |
| `--tiles-w / --tiles-h` | 32 / 30 | screen size in tiles |
| `--fit` | `contain` | `contain` / `stretch` / `crop` / `none` |
| `--dither`, `--dither-strength` | `none`, 0.85 | `none` / `fs` (Floyd-Steinberg) / `ordered` (Bayer 4x4) on the background |
| `--grayscale` | off | only the four NES grays, auto-levels |
| `--tint <n>` | off | background palettes are lightness ramps of `n` auto-picked hues, auto-levels |
| `--backdrop` | auto | force backdrop, e.g. `$0F` |
| `--bg-palettes` / `--spr-palettes` | 4 / 4 | palette count |
| `--sprite-height` | 8 | `8` or `16` |
| `--max-sprites` | 64 | OAM budget |
| `--max-per-scanline` | 8 | `0` = unlimited |
| `--min-gain` | 1.0 | minimum gain to spend a sprite |
| `--iters` | 3 | background/sprite refit iterations |
| `--bg-tile-limit` | 256 | background tile limit |
| `--reserve-blank` | off | keep tile 0 blank |
| `--no-sprites` | off | background only |
| `--pad-chr` | off | pad CHR to a full bank |

## Output

| File | Contents |
|---|---|
| `bg.chr`, `spr.chr` | 2bpp pattern tables |
| `nametable.bin`, `attributes.bin` | tile indices, 64-byte attribute table |
| `nametable_full.bin` | both, 1KB, ready for `$2000` |
| `oam.bin` | 256 bytes, unused entries `$FF` |
| `palette.bin`, `palette.inc` | 32 bytes for `$3F00-$3F1F` |
| `preview_*.png` | final/background/sprites/compare previews |
| `report.json` | palettes, color/tile/sprite counts, PSNR |

## How it works

1. Quantize to the 53 safe 2C02 colors in CIE Lab.
2. Fit background palettes per 16x16 block (k-medoids), trying several backdrops.
3. Pick sprites by whole 16x16 metatile with one palette each, by error gain,
   within OAM and per-scanline limits.
4. Exclude sprite-covered pixels and refit (`--iters`).
5. Reduce tiles to the limit via greedy facility location, measuring error in each cell's palette.

Details: [docs/png2chr-algorithm.md](../../docs/png2chr-algorithm.md).

## Tips

- Start without `--dither fs`: it blows up the unique tile count. `ordered` repeats every 4px and dedups better.
- `--grayscale` puts all four grays in one palette, so no detail is lost to per-block palette choice.
- `--sprite-height 16` is usually better for static screens.
- `--max-per-scanline 0` improves quality if you only target emulators.

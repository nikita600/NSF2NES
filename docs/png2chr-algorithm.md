# png2chr algorithm

Code: `nsf_converter/NSF2NES.Png2Chr/Conversion/Converter.cs`.

The converter is built around 2C02 hardware limits: one background palette per
16x16 block (attribute table), 4 background + 4 sprite palettes of 3 colors, a
shared backdrop, 64 sprites, 8 per scanline.

## Pipeline

1. **Quantize.** Fit the image to the canvas, convert to Lab, match each pixel to
   the nearest of 53 safe colors (`$x0-$xC` + `$0F`). This is only used for
   histograms; final colors come from each block's palette.
2. **Backdrop.** Candidates are the 6 most frequent colors plus `$0F`; each runs a
   full background fit and the cheapest wins.
3. **Background palettes.** Per-block color histograms, then k-medoids over blocks:
   seed palettes from the worst blocks, assign each block to its best palette,
   recompute palettes, repeat (up to 12 iterations). Result: one palette index per block.
4. **Sprites** (`--iters` times):
   - render the background, compute per-pixel error, sum it per metatile;
   - each metatile is one candidate with one shared sprite palette; a pixel is
     painted only where the sprite beats the background;
   - take metatiles greedily by gain while gain > `--min-gain` and the OAM and
     per-scanline budgets allow the whole metatile (all units or none);
   - mask sprite-covered pixels out of the background histograms and refit.
5. **Tiles.** Store 2-bit tile patterns plus each cell's palette. Dedup exact
   matches; if still over `--bg-tile-limit`, use greedy facility location with
   substitution error measured in each cell's palette.
6. **Sprite tiles.** Rebuild sprite patterns against the final background, dedup;
   8x16 sprites use even/odd tile pairs.
7. **Write.** 2bpp CHR, attribute bytes, 32-byte palette with backdrop mirrored
   into every slot 0, OAM, previews, report.

## Use in NSF2NES

`ImageIncGenerator.cs` runs it for the 128x128 menu image with 4 background
palettes and 192 tiles (the font takes 64 tiles), 4 sprite
palettes, 64 sprites (8x8, own ROM bank), backdrop `$0F`, fit `stretch`. With `--image-gray` it adds
`--grayscale --dither ordered`: `$00/$10/$30` plus the `$0F` backdrop form one
palette, so only the tile limit costs detail.
`--image-tint N` sets `TintHues` instead (`Converter.Tint.cs`): each free palette
is a lightness ramp of one NES hue, chosen by exhaustive search; lightness is
dithered, hue changes only per block, with a penalty for hue seams between
neighboring blocks. With 1 hue the whole image uses one ramp of the image's
dominant hue.
Tint sprites are ramps too, allocated per 8x8/8x16 unit; a sprite pixel is
opaque only where its hue fits better than the block's, so color follows
object contours instead of the block grid. Units whose edges cut through a
continuing object are penalized, and such edges fade out with dither.
Pixels lighter than a sprite ramp's top fade the same way into the background.
Background palette 0 is fixed to the text grays `$00/$10/$30` (font in color 3,
white) via `Options.FixedBgPalettes`: blocks may use it, but it is never refit.

## Block ceiling mode

`Converter.BlockCeiling.cs` (`Converter.RunBlockCeiling`, library only) gives each 16x16 or 32x32
block its own 4-color background and 3-color sprite palette with no budgets. It
can't be built into a ROM; it shows the quality upper bound.

## Limits

- 4 background palettes per screen: images with more distinct color regions smear.
- Tile reduction can't fix a bad palette assignment; it runs after it.
- Sprite palettes may repeat colors (background palettes don't).
- Sprites are allocated per metatile, so fewer blocks get sprites for the same budget.
- No sprite can be on scanline 0: with 8x16 sprites the top metatile row gets no sprites.

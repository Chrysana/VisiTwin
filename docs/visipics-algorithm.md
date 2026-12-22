# How VisiPics 1.31 compares pictures

Worked out from the disassembly of `VisiPics.exe` (Delphi, not packed). [visipics_original.py](../research/visipics_original.py) is an independent implementation; [verify_against_exe.py](../research/verify_against_exe.py) runs the program's own machine code in an emulator and compares: 1,520 checks, no differences. The resize step is ImageMagick's and was not part of that check.

## Signature, 7.5 KB per picture

1. Load with ImageMagick, resize to 50x50 RGB (Lanczos), ignoring the aspect ratio.
2. Stretch the contrast of each row to 0-255 (columns 4 to 45 only), then of each column. Rows and columns with a range of 10 or less are left alone.
3. Store the average R, G and B, their sum, and the most common colour, taken to be the background.

## Comparison

Pictures are kept in a list sorted by average R+G+B, with an index every 20 steps. Each is compared with its neighbours until the sums differ by *Precision*. For each pair:

1. The averages of R, G and B must each differ by less than Precision / 3.
2. A quick test on every 10th pixel in both directions (25 pixels), with looser limits.
3. The full test on all 2,500 pixels, which must pass both:
   - total of |dR| + |dG| + |dB| + |dR+dG+dB|/3, as a share of the maximum, at most *Sensitivity*;
   - number of pixels where any channel differs by *Precision* or more, at most *Tolerance*.

   In both, half of the pixels that are background in both pictures are left out of the total.
4. With "Scan for 90° rotations", steps 2 and 3 are repeated for a quarter turn each way.

Matches are chained into groups. The slider sets three values that belong to a hidden "Expert" tab:

| Slider | Sensitivity | Precision (of 255) | Tolerance (of 2,500 pixels) |
|---|---|---|---|
| Strict | 1.25% | 10 | 20 |
| Basic | 6.75% | 50 | 150 |
| Loose | 25% | 75 | 875 |

## Common claims

The changelog says it "ponderates the neural network using picture's luminosity", and Wikipedia adds histograms, edge detection, texture analysis and perceptual hashing. None of these are in the comparison code. There is no neural network: the formula above is fixed.

## Why it confuses edits with copies

At Basic, up to 150 of 2,500 pixels may differ by any amount. That is 6% of the picture, enough for a caption, a changed face or a moved object. The aspect ratio is never checked either.

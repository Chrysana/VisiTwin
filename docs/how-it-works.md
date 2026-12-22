# How VisiTwin compares pictures

Each file is read once. From those bytes come:

- an XXH3 128-bit hash of the file, for identical files;
- a 6 KB grid: 64x64 averages of brightness and 32x32 of each colour channel, with EXIF rotation applied;
- a 128-bit difference hash made from the grid.

Camera RAW files are read through the JPEG preview inside them, which takes about 10 ms instead of most of a second and looks like the camera's own JPEG.

Files with equal content and date are also checked for being one file under two names (by volume and file number), and then counted once.

Every pair of hashes is compared. Pairs within 20 of 128 bits and 10% in aspect ratio are compared by grid, giving two numbers:

- **Global**: the average difference.
- **Local**: the largest difference in any cell, divided by 2 + the 95th percentile. Resizing and recompression add noise everywhere, which raises both and keeps the ratio low. An edit changes one spot, so only the largest rises.

The slider sets limits on hash distance, Global, Local and aspect ratio (`Pair.Passes` in [Matching.cs](../src/VisiTwin.Core/Matching.cs)). All matches up to Loose are kept, so moving it only regroups.

## Accuracy

Share of pairs reported as duplicates, for 161 pictures from a real library that were not used for tuning. Copies should be high, edits low. Made with [accuracy.py](../research/accuracy.py).

| Second picture | VisiTwin Basic | VisiPics Basic | VisiTwin Strict | VisiPics Strict |
|---|---|---|---|---|
| Copy: JPEG quality 60 | 100% | 100% | 95% | 59% |
| Copy: half size | 99% | 99% | 85% | 46% |
| Copy: quarter size, quality 50 | 99% | 99% | 87% | 6% |
| Copy: WebP at 70% size | 100% | 100% | 95% | 60% |
| Copy: PNG at a third | 100% | 100% | 95% | 73% |
| Adjusted: 8% brighter | 86% | 84% | 19% | 5% |
| Adjusted: 10% more contrast | 100% | 99% | 58% | 12% |
| Edit: 3% patch | **23%** | 100% | 14% | 65% |
| Edit: 5% patch | **9%** | 100% | 7% | 47% |
| Edit: 8% patch | **8%** | 99% | 4% | 22% |
| Edit: added text | **0%** | 99% | 0% | 9% |
| Edit: 10% area recoloured | **34%** | 100% | 31% | 30% |
| Crop: 2% off each side | 32% | 0% | 4% | 0% |
| Crop: 5% off each side | 0% | 0% | 0% | 0% |

Patches are copied from elsewhere in the same picture, so some land on a similar area and change almost nothing; the same goes for recolouring a grey area. The VisiPics column uses the Python version of its algorithm, with Pillow for the resize.

## Speed, and why there is no GPU code

Measured on a Ryzen 7 9800X3D:

| Step | Speed |
|---|---|
| Reading from a USB hard drive (pictures of about 1.5 MB) | 45 pictures/s |
| Decoding, 16 threads | about 380 pictures/s |
| Comparing 50,000 pictures, 1.25 billion pairs | 0.13 s in total |

The drive sets the pace of a first scan, and a GPU cannot speed that up. It would suit a neural network for heavily cropped or edited copies, if that is ever added.

<img src="art/icon.svg" width="96" alt="">

# VisiTwin

Finds duplicate and similar pictures on Windows, and tells real copies from edited versions. A modern successor to VisiPics: free, open source, and it works entirely on your own computer.

![VisiTwin showing groups of duplicate photos and highlighting an edit](docs/screenshot.png)

## Download

Get `VisiTwin.exe` from the [latest release](https://github.com/Chrysana/VisiTwin/releases/latest) and run it. There is nothing to install. It needs 64-bit Windows 10 or 11.

The program is not signed, so Windows may show a "Windows protected your PC" message the first time. Choose **More info**, then **Run anyway**.

## Using it

1. Press **Add folders**, or drop folders on the window. Auto-select prefers to keep pictures in folders nearer the top.
2. Press Start. Groups appear on the left while the scan runs.
3. Point at a picture to preview it. Click to mark it, or use **Auto-select**.
4. **Delete** sends marked pictures to the Recycle Bin. **Move** puts them in a folder.

| Slider | Finds |
|---|---|
| Identical | the same file, byte for byte |
| Strict | the same picture at another size or format, almost no visible difference |
| **Basic** | the same picture resized, recompressed or slightly adjusted; most edited versions are left out |
| Relaxed | also small edits, such as added text |
| Loose | also variants, slight crops and lookalikes; expect wrong matches |

Moving the slider needs no new scan.

## What is different from VisiPics

- Tells copies from edited versions. VisiPics' Basic setting reports both ([measurements](docs/how-it-works.md#accuracy)).
- Remembers what it read, so a second scan only opens new or changed files.
- Also reads WebP. AVIF, HEIC and camera RAW work through Windows' codecs, which are free or cheap in the Microsoft Store if you don't have them.
- Zoom and position stay put while pointing at other pictures in a group, so details can be compared.
- "These are not duplicates" hides a group in future scans too.
- Auto-select only marks a picture that was matched directly with one being kept, never a whole group, and never a RAW file in favour of a JPEG.
- Before deleting, checks that the files are still the ones it scanned and that an unmarked copy still exists; warns if not.

Not carried over: project files (the cache replaces them), renaming, minimize to tray, translations.

## Known limits

- Edits smaller than about 3% of the picture's width, or that barely change it, can still pass as copies at Basic. Look before deleting.
- Cropped copies are mostly missed below Loose, and 5% crops mostly missed even there.
- Animated and multi-page files only match identical files.
- A RAW file and the JPEG from the same camera are toned differently, and often only match at Loose.
- PCX and TGA, which VisiPics read, are not supported.

## Credits

Inspired by [VisiPics](https://en.wikipedia.org/wiki/VisiPics) by Guillaume Fouet (Ozone), whose design and way of working this follows. VisiTwin is an independent project: it is not made or endorsed by him, and contains none of VisiPics' code.

## Building

Needs the .NET 10 SDK.

    dotnet test tests/VisiTwin.Tests
    dotnet publish src/VisiTwin -p:Portable=true -o dist

The second line makes a single `VisiTwin.exe` with .NET built in.

- `src/VisiTwin` is the app and `src/VisiTwin.Core` the engine.
- `src/VisiTwin.Cli` is a command line tool that only reports and never changes pictures.
- `docs` explains [how VisiTwin compares pictures](docs/how-it-works.md) and [how VisiPics did it](docs/visipics-algorithm.md).
- `art/make_icon.py` rebuilds the icon from the SVGs.

The cache and settings are kept in `%LOCALAPPDATA%\VisiTwin`.

## Licence

[GNU General Public License v3](LICENSE). The libraries it uses are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

The screenshot uses public domain (CC0) photos from [raw.pixls.us](https://raw.pixls.us).

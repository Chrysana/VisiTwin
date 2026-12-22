"""Head to head: VisiTwin and VisiPics' original algorithm on copies and edits made from real pictures.
  python accuracy.py make <list of picture paths> <work folder> <shard> <shards>     (one per shard, can run side by side)
  python accuracy.py report <visitwin-cli.exe> <work folder>"""
import sys, io, os, random, pickle, glob, subprocess, collections
import numpy as np
from PIL import Image, ImageDraw, ImageEnhance as E
import visipics_original as V
R = Image.Resampling; rnd = random.Random()
scale = lambda im, f: im.resize((max(8, int(im.width*f)), max(8, int(im.height*f))), R.LANCZOS)
def patch(im, f):   # a small square replaced by another piece of the picture, like a changed expression or a moved object
    im = im.copy(); n = max(4, int(im.width*f)); at = lambda: (rnd.randrange(max(1, im.width-n)), rnd.randrange(max(1, im.height-n)))
    a, b = at(), at(); im.paste(im.crop((a[0], a[1], a[0]+n, a[1]+n)), b); return im
def text(im):
    im = im.copy(); h = max(10, im.width//30)
    ImageDraw.Draw(im).text((im.width*.1, im.height*.8), "sample text", fill="white", stroke_width=max(1, h//10), stroke_fill="black", font_size=h); return im
def recolour(im):
    im = im.copy(); n = int(im.width*.1); x, y = rnd.randrange(im.width-n), rnd.randrange(max(1, im.height-n))
    im.paste(Image.fromarray(np.ascontiguousarray(np.asarray(im.crop((x, y, x+n, y+n)))[:, :, [2, 0, 1]])), (x, y)); return im
crop = lambda im, f: im.crop((int(im.width*f), int(im.height*f), im.width-int(im.width*f), im.height-int(im.height*f)))
CASES = [  # name, what to do, format, quality
 ("copy: JPEG quality 60", lambda i: i, "JPEG", 60), ("copy: half size", lambda i: scale(i, .5), "JPEG", 75), ("copy: quarter size, quality 50", lambda i: scale(i, .25), "JPEG", 50),
 ("copy: WebP at 70% size", lambda i: scale(i, .7), "WEBP", 70), ("copy: PNG at a third", lambda i: scale(i, .33), "PNG", 0),
 ("adjusted: 8% brighter", lambda i: E.Brightness(i).enhance(1.08), "JPEG", 93), ("adjusted: 10% more contrast", lambda i: E.Contrast(i).enhance(1.1), "JPEG", 93),
 ("edit: 3% patch", lambda i: patch(i, .03), "JPEG", 93), ("edit: 5% patch", lambda i: patch(i, .05), "JPEG", 93), ("edit: 8% patch", lambda i: patch(i, .08), "JPEG", 93),
 ("edit: added text", text, "JPEG", 93), ("edit: 10% area recoloured", recolour, "JPEG", 93), ("crop: 2% off each side", lambda i: crop(i, .02), "JPEG", 93), ("crop: 5% off each side", lambda i: crop(i, .05), "JPEG", 93)]
def signature(im): m = V.normalise(np.asarray(im.resize((50, 50), R.LANCZOS))); return m, V.features(m)
def make(paths, work, shard, shards):
    rnd.seed(shard); lines = []; old = {}
    for k, p in enumerate(open(paths, encoding="utf8").read().split("\n")[shard::shards]):
        try:
            with Image.open(p) as im:
                if getattr(im, "n_frames", 1) > 1: continue
                a = im.convert("RGBA"); im = Image.new("RGBA", a.size, "white"); im.alpha_composite(a); im = im.convert("RGB")
        except Exception: continue
        if min(im.size) < 120: continue
        im.thumbnail((2000, 2000)); s = signature(im)
        for c, (name, fn, fmt, q) in enumerate(CASES):
            f = os.path.abspath(f"{work}/{shard}_{k}_{c}.{fmt.lower()}"); fn(im).save(f, fmt, **({"quality": q} if q else {"compress_level": 1})); lines.append(f"{p}\t{f}")
            with Image.open(f) as t: u = signature(t.convert("RGB"))
            old[f] = [V.match(s[0], u[0], s[1], u[1], x) for x in (0, 4, 8)]
    open(f"{work}/list{shard}.txt", "w", encoding="utf8").write("\n".join(lines)+"\n"); pickle.dump(old, open(f"{work}/old{shard}.pkl", "wb")); print("shard", shard, len(lines), "pictures")
def report(exe, work):
    all_ = f"{work}/all.txt"; open(all_, "w", encoding="utf8").write("".join(open(f, encoding="utf8").read() for f in sorted(glob.glob(f"{work}/list*.txt"))))
    old = {}; [old.update(pickle.load(open(f, "rb"))) for f in glob.glob(f"{work}/old*.pkl")]
    out = subprocess.run([exe, "compare", "--list", all_], capture_output=True, text=True, encoding="utf8", errors="replace").stdout.splitlines()[1:]
    levels = ["Identical", "Strict", "Basic", "Relaxed", "Loose"]; got = collections.defaultdict(list); errors = 0
    for l in out:
        c = l.split("\t")
        if c[0] == "error": errors += 1; continue
        n = levels.index(c[0]) if c[0] in levels else 9; got[int(os.path.basename(c[5]).split("_")[2].split(".")[0])].append([n <= x for x in (1, 2, 3, 4)]+old[c[5]])
    print("errors", errors); print(f"{'reported as duplicate':32}| VisiTwin strict basic relaxed loose | VisiPics strict basic loose")
    for c in sorted(got): m = np.array(got[c]).mean(0); print(f"{CASES[c][0]:32}|       " + " ".join(f"{x:6.0%}" for x in m[:4]) + "    |         " + " ".join(f"{x:5.0%}" for x in m[4:]) + f"   n={len(got[c])}")
if __name__ == "__main__": make(sys.argv[2], sys.argv[3], int(sys.argv[4]), int(sys.argv[5])) if sys.argv[1] == "make" else report(sys.argv[2], sys.argv[3])

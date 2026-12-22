"""Builds src/VisiTwin/app.ico and art/icon.png from the SVGs. Needs Pillow; Microsoft Edge draws the SVGs."""
import os, subprocess, tempfile
from pathlib import Path
from PIL import Image
here = Path(__file__).resolve().parent
edge = next(p for v in ("ProgramFiles(x86)", "ProgramFiles") if (p := Path(os.environ[v], "Microsoft/Edge/Application/msedge.exe")).exists())
def draw(svg, size=1024):
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as t:
        page, shot = Path(t, "p.html"), Path(t, "p.png")
        page.write_text(f'<body style="margin:0"><img src="{svg.as_uri()}" width={size} height={size} style="display:block">')
        subprocess.run([edge, "--headless", "--disable-gpu", f"--user-data-dir={t}/profile", f"--window-size={size},{size}", "--default-background-color=00000000", f"--screenshot={shot}", page.as_uri()], capture_output=True, timeout=60)
        return Image.open(shot).convert("RGBA").copy()
full, small = draw(here/"icon.svg"), draw(here/"icon-small.svg")
frames = [(small if s <= 24 else full).resize((s, s), Image.LANCZOS) for s in (16, 20, 24, 32, 40, 48, 64, 128, 256)]
frames[-1].save(here.parent/"src/VisiTwin/app.ico", sizes=[f.size for f in frames], append_images=frames[:-1])
full.resize((512, 512), Image.LANCZOS).save(here/"icon.png")

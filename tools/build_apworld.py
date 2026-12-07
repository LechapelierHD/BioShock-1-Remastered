"""Pack apworld/bioshock en dist/bioshock.apworld (zip, dossier 'bioshock/')."""
import json
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "apworld" / "bioshock"
OUT = ROOT / "dist" / "bioshock.apworld"
OUT.parent.mkdir(exist_ok=True)

manifest = json.loads((SRC / "archipelago.json").read_text(encoding="utf-8"))
if OUT.exists():
    OUT.unlink()
n = 0
with zipfile.ZipFile(OUT, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
    for path in sorted(SRC.rglob("*")):
        rel = path.relative_to(SRC)
        if not path.is_file() or "__pycache__" in rel.parts or path.suffix in (".pyc", ".pyo"):
            continue
        if rel.name == "archipelago.json":
            continue
        zf.write(path, arcname=f"bioshock/{rel.as_posix()}")
        n += 1
    zf.writestr("bioshock/archipelago.json", json.dumps(manifest, indent=2) + "\n")
    n += 1
print(f"wrote {OUT} ({n} files, {OUT.stat().st_size // 1024} KiB)")

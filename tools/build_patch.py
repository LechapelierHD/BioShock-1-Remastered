"""Cree un patch du client (mod dinput8 + apworld + catalogue).

Usage : python tools/build_patch.py 0.2.8 "note 1" "note 2"
Compile le mod, l'apworld et le client, puis cree le zip dans bs1client/Patchs (publication
avec publish_github.ps1) et dans le dossier Patchs du client de dist/. Le joueur l'applique
depuis le client, qui redemarre si lui-meme a change.
"""
import hashlib, json, pathlib, shutil, subprocess, sys, time, zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
if len(sys.argv) < 3:
    sys.exit(__doc__)
version, notes = sys.argv[1], sys.argv[2:]
# Tout est reconstruit ici : mod, apworld et client partent dans le meme patch.
subprocess.run(["cmd", "/c", str(ROOT / "mod_src" / "build.cmd")], check=True)
subprocess.run([sys.executable, str(ROOT / "tools" / "build_apworld.py")], check=True)
subprocess.run(["dotnet", "build", "-c", "Release", "--nologo", "-v", "q"], cwd=ROOT / "bs1client", check=True)
shutil.copy2(ROOT / "mod_src/dinput8.dll", ROOT / "dist/dinput8.dll")
shutil.copy2(ROOT / "mod_src/bs1live.c", ROOT / "dist/mod_src/bs1live.c")
files = [ROOT / "mod_src/dinput8.dll", ROOT / "dist/bioshock.apworld", ROOT / "bs1client/catalog.json",
         ROOT / "bs1client/bin/Release/net10.0-windows/win-x64/Bs1.AP.Client.dll", ROOT / "dist/Splicer.yaml",
         ROOT / "AI_DISCLOSURE.md"]
for f in files:
    if not f.exists():
        sys.exit(f"manquant : {f}")

name = f"bs1ap_patch_{version}.zip"
info = {"version": version, "label": version, "date": time.strftime("%Y-%m-%d %H:%M"),
        "title": "Mise a jour BioShock AP (client, mod, apworld)", "title_en": "BioShock AP update (client, mod, apworld)",
        "file": name, "notes": notes}
patches = ROOT / "bs1client/Patchs"
zpath = patches / name
with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("patch.json", json.dumps(info, indent=2))
    for f in files:
        z.write(f, f.name)

feed_path = patches / "patches.json"
feed = json.loads(feed_path.read_text(encoding="utf-8-sig"))
entry = dict(info, sha256=hashlib.sha256(zpath.read_bytes()).hexdigest())
feed["patches"] = [entry] + [p for p in feed["patches"] if p["version"] != version]
feed["latest"] = version
feed_path.write_text(json.dumps(feed, indent=2), encoding="utf-8")

for client in (ROOT / "dist").glob("BS1_AP_Client_*"):
    (client / "Patchs").mkdir(exist_ok=True)
    shutil.copy2(zpath, client / "Patchs" / name)
    print("copie ->", client / "Patchs" / name)
print("patch :", zpath)

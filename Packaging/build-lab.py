"""Bundle the same published ConText binaries with a separate self-contained test host."""
from pathlib import Path
import subprocess, zipfile
root = Path(__file__).resolve().parents[1]
out = root / 'out'
folder = out / 'ConText Portable'
lab = out / 'lab-bin'
src = root / 'diagnostics/WindowsLab'
assert (folder/'ConText.exe').exists()
subprocess.run(['dotnet','publish',src,'-c','Release','--no-restore','-p:DebugType=None','-o',lab],check=True)
archive = out/'ConText-v2.1.0-WindowsLab-win-x64.zip'
with zipfile.ZipFile(archive,'w',compression=zipfile.ZIP_DEFLATED) as z:
    for f in folder.rglob('*'):
        if f.is_file() and (f.suffix.lower() in ['.db','.context','.wav','.atext','.log'] or f.name=='settings.json'):
            raise ValueError('Use fresh portable output')
        z.write(f,Path('ConText Windows Lab') / f.relative_to(folder))
    for f in [*(lab.glob('ConTextLab.*')),src/'collect.ps1',src/'fields.html']:
        if f.suffix != '.pdb': z.write(f,Path('ConText Windows Lab')/f.name)
with zipfile.ZipFile(archive) as z: assert z.testzip() is None

"""Build on Windows or Linux with the .NET 10 SDK, Python and NSIS 3.11+."""
from pathlib import Path
import xml.etree.ElementTree as ET
import subprocess,sys,shutil,zipfile,os,hashlib
root=Path(__file__).resolve().parent.parent
os.chdir(root)
version=ET.parse('Directory.Build.props').findtext('./PropertyGroup/Version')
out=root/'out'
folder=out/'ConText Portable'
if folder.exists():
    raise SystemExit("Use an empty output location. Move out/ConText Portable first.")
out.mkdir(exist_ok=True)
def run(*cmd):
    subprocess.run(cmd,check=True)
run('dotnet','restore','ConText.slnx','--locked-mode')
run('dotnet','run','--project','Tests','--no-restore','-c','Release','--',*sys.argv[1:])
run('dotnet','publish','App','-c','Release','-r','win-x64','--no-restore','--self-contained','true','-o',folder,'-p:DebugType=None')
for d in ['config','data','sounds','themes','backups','logs']:
    (folder/d).mkdir()
for doc in ('README.md','ARCHITECTURE.md','ATEXT.md','DEPENDENCIES.md','TESTING.md'):shutil.copy(doc,folder)
shutil.copytree('Licenses',folder/'Licenses')
assert not any(f.suffix.lower() in ['.atext','.db','.pdb','.context','.wav'] for f in folder.rglob('*'))
inventory=folder/'ConText.files.txt'
owned=sorted([f.relative_to(folder).as_posix() for f in folder.rglob('*') if f.is_file()] + [inventory.name])
inventory.write_text('\n'.join(owned)+'\n',encoding='utf-8')
allfiles=sorted(folder.rglob('*'))
lines=[]
for f in allfiles:
    path=str(f.relative_to(folder)).replace('/','\\')
    if f.is_file():lines.append(f'Delete "$INSTDIR\\{path}"')
for f in reversed(allfiles):
    path=str(f.relative_to(folder)).replace('/','\\')
    if f.is_dir():lines.append(f'RMDir "$INSTDIR\\{path}"')
(out/'files.nsh').write_text('\n'.join(lines),encoding='utf-8-sig')
archive=out/f'ConText-v{version}-Portable-win-x64.zip'
with zipfile.ZipFile(archive,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
    for f in allfiles:z.write(f,f.relative_to(out))
with zipfile.ZipFile(archive) as z:assert z.testzip() is None
run("makensis",'-V2' if os.name!='nt' else '/V2','-INPUTCHARSET' if os.name!='nt' else '/INPUTCHARSET','UTF8','Packaging/ConText.nsi')
for f in [archive,out/f'ConText-{version}-Setup.exe',folder/'ConText.exe']:
    print(f.name, f.stat().st_size,hashlib.sha256(f.read_bytes()).hexdigest())

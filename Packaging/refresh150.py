import os,hashlib,subprocess as s,json,pathlib as p,zipfile,shutil
P=p.Path
sha=lambda f:hashlib.sha256(P(f).read_bytes()).hexdigest()
setup='ConText-v1.5.0-Setup-win-x64.exe'
sums='SHA256SUMS.txt'
repo='DeronsX/ConText'
api='repos/'+repo+'/releases/'
def gh(*args):return s.check_output(['gh',*args])
def assets():return {a['name']:a for a in json.loads(gh('api',api+'tags/v1.5.0'))['assets']}
old=assets()
gh('release','download','v1.5.0','-R',repo,'-D','previous','-p',setup,'-p',sums,'-p','*Portable*.zip')
for n,i in [(setup,982516800),(sums,982516806)]:
 assert old[n]['id']==i and old[n]['digest']=='sha256:'+sha('previous/'+n)
assert sha('previous/ConText-v1.5.0-Portable-win-x64.zip')=='3548146406e476b1f9397ee5360e1ac8b26991899bfd9c01843d90a76489165e'
Path=P
with zipfile.ZipFile("previous/ConText-v1.5.0-Portable-win-x64.zip") as z:
 assert all(f.startswith("ConText Portable/") and '..' not in Path(f).parts for f in z.namelist())
 z.extractall("out")
folder=Path('out/ConText Portable')
files=sorted(folder.rglob('*'))
assert set((folder/'ConText.files.txt').read_text().splitlines())=={f.relative_to(folder).as_posix() for f in files if f.is_file()}
print('files in original payload:',sum(f.is_file() for f in files))
lines=[]
for f in files:
 path=str(f.relative_to(folder)).replace('/','\\')
 if f.is_file():lines.append(f'Delete "$INSTDIR\\{path}"')
for f in reversed(files):
 path=str(f.relative_to(folder)).replace('/','\\')
 if f.is_dir():lines.append(f'RMDir "$INSTDIR\\{path}"')
Path('out/files.nsh').write_text('\n'.join(lines),encoding='utf-8-sig')
s.run(["makensis","/INPUTCHARSET","UTF8","/V2","Packaging/ConText.nsi"],check=True)
import lzma,struct,hashlib,sys,zlib
from pathlib import Path
src=Path('Packaging/ConText.nsi').read_text(encoding="utf-8-sig")
for folder in ['previous','out']:
 b=next(Path(folder).glob('*.exe')).read_bytes()
 p=b.index(b'\xef\xbe\xad\xdeNullsoftInst')-4
 h,size=struct.unpack_from('<II',b,p+20)
 assert len(b)==p+size and zlib.crc32(b[512:-4])==int.from_bytes(b[-4:],'little')
 off=p+28
 decoder=lzma.LZMADecompressor(format=lzma.FORMAT_RAW,filters=[dict(id=lzma.FILTER_LZMA1,dict_size=int.from_bytes(b[off+1:off+5],'little'))])
 data=decoder.decompress(b[off+5:-4])
 assert int.from_bytes(data[:4],'little')==h
 header=data[4:4+h]
 for text in ['ConText для Windows x64','Ярлык на рабочем столе','Запуск при входе в Windows','Закройте ConText через меню в трее и повторите попытку.','Выберите папку без портативной копии ConText.']:
  wanted=text if folder=='out' else text.encode().decode('cp1252',errors='replace')
  print(folder,text[:13],wanted.encode('utf-16le') in header)
  if folder=='out':assert wanted.encode('utf-16le') in header
 files=set(); pos=h+4
 while pos<len(data):
  n=struct.unpack_from('<I',data,pos)[0];pos+=4
  files.add(hashlib.sha256(data[pos:pos+n]).digest());pos+=n
 payload=Path('out/ConText Portable')
 miss=[str(f.relative_to(payload))for f in payload.rglob('*')if f.is_file()and hashlib.sha256(f.read_bytes()).digest() not in files]
 print('uncompressed blocks',len(files),'missing',len(miss),miss[:3]);assert not miss
P('out/'+sums).write_bytes(P('previous/'+sums).read_bytes().replace(sha('previous/'+setup).encode(),sha('out/'+setup).encode()))
names=[setup,sums]
for n in names:shutil.copyfile('out/'+n,'new-'+n)
gh('release','upload','v1.5.0','-R',repo,*['new-'+n for n in names])
new=assets()
def rename(a,n):gh('api','-X','PATCH',api+'assets/'+str(a['id']),'-f','name='+n)
for n in names:
 assert new['new-'+n]['digest']=='sha256:'+sha('out/'+n)
 assert new[n]['id']==old[n]['id']
for n in names:
 rename(old[n],'previous-'+n)
 try:rename(new['new-'+n],n)
 except Exception:
  rename(old[n],n)
  raise
now=assets()
for n in names:
 assert now[n]['digest']=='sha256:'+sha('out/'+n)
 assert hashlib.sha256(gh('api','-H','Accept: application/octet-stream',api+'assets/'+str(now[n]['id']))).hexdigest()==sha('out/'+n)
 print(n,now[n]['id'],now[n]['digest'])
for n in names:gh('api','-X','DELETE',api+'assets/'+str(old[n]['id']))
print('done')

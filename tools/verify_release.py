"""Validate the two ZIPs and extract the verified install package for Windows qualification."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import subprocess
import sys
from zipfile import ZipFile

from package import ROOT, VERSION, check_plugin, sha


def require(ok, message):
    if not ok:
        raise ValueError(message)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('artifacts', type=Path)
    parser.add_argument('destination', type=Path)
    args = parser.parse_args()
    out = args.artifacts.resolve()
    dest = args.destination.resolve()
    require(not dest.exists(), 'Use a new verification directory')
    subprocess.run([sys.executable, '-B', '-X', 'utf8', '.github/scripts/audit-source.py'], cwd=ROOT, check=True)
    def git(*params):
        return subprocess.check_output(['git', *params], cwd=ROOT)
    require(not git('status','--porcelain'), 'Dirty release tree')
    commit = git('rev-parse','HEAD').decode().strip()
    source = out/f'rlyeh-localizer-{VERSION}-source.zip'
    setup = out/f'Rlyeh-Korean-{VERSION}-hdTrans-0.9.9.zip'
    require(set(out.glob('*.zip')) == {source, setup}, 'Unexpected ZIP set')
    expected = [f'{sha(p)}  {p.name}' for p in sorted([setup, source])]
    require((out/'SHA256SUMS.txt').read_text('ascii').splitlines() == expected, 'Bad SHA256SUMS')
    tree = {r.split(b'\t',1)[1].decode():r.split()[2].decode() for r in git('ls-tree','-rz',commit).split(b'\0') if r}
    with ZipFile(source) as z:
        require(sorted(tree) == sorted(z.namelist()), 'Source inventory mismatch')
        for name, oid in tree.items():
            data = z.read(name)
            require(hashlib.sha1(f'blob {len(data)}\0'.encode()+data).hexdigest() == oid, name)
    prefix = setup.stem+'/'
    with ZipFile(setup) as z:
        doc = json.loads(z.read(prefix+'package.json'))
        require(doc['version']==VERSION and doc['hdTrans']=='0.9.9', 'Wrong version')
        entries = {x['path']:x for x in doc['files']}
        require(len(entries)==len(doc['files']) and len({k.lower() for k in entries})==len(entries), 'Duplicate files')
        require(sorted(z.namelist())==sorted(prefix+k for k in [*entries, 'package.json']), 'Package inventory mismatch')
        for name, item in entries.items():
            path = PurePosixPath(name)
            require(not path.is_absolute() and '..' not in path.parts and ':' not in name and '\\' not in name, name)
            data = z.read(prefix+name)
            require(len(data)==item['size'] and hashlib.sha256(data).hexdigest()==item['sha256'], name)
            origin = 'installer/'+name if 'installer/'+name in tree else name
            if origin in tree:
                require(data==(ROOT/origin).read_bytes(), 'Package/source mismatch '+name)
        require(z.read(prefix+'sources/'+source.name)==source.read_bytes(), 'Embedded source differs')
        z.extractall(dest)
    package = dest/setup.stem
    plugin = package/'payload/BepInEx/plugins/Rlyeh.Localizer'
    check_plugin(plugin, commit)
    for file in ('names.txt','userdict.txt'):
        require(sha(plugin/'native/hdtrans-data/user'/file)==sha(ROOT/'data/exports'/file), file)
    subprocess.run(['powershell.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',
                    package/'Install.ps1','-Mode','VerifyPackage'], check=True)
    print(commit, len(tree), 'source files;', len(entries), 'verified package entries')
    print(*expected, sep='\n')


if __name__ == '__main__':
    main()

"""Deterministically package the source mod; never redistribute dependency DLLs."""
from pathlib import Path
import argparse
import hashlib
import json
import zipfile

ROOT = Path(__file__).resolve().parent


def build(output):
    info = json.loads((ROOT / 'modinfo.json').read_text())
    assert info['modid'] == 'quietroughseas'
    assert info['version'] == '1.8.5'
    files = [ROOT / 'modinfo.json', ROOT / 'README.md', ROOT / 'NOTICE.md', *sorted((ROOT / 'src').glob('*.cs'))]
    assert len(list((ROOT / 'src').glob('*.cs'))) == 8
    payload = {}
    for path in files:
        assert path.is_file() and not path.is_symlink()
        assert not any(parent.is_symlink() for parent in path.parents)
        name = path.relative_to(ROOT).as_posix()
        assert name not in payload and '..' not in Path(name).parts
        payload[name] = path.read_bytes()
    output = Path(output)
    assert not output.is_symlink()
    assert not any(parent.is_symlink() for parent in output.absolute().parents)
    output.mkdir(parents=True, exist_ok=True)
    target = output / f"quietroughseas_{info['version']}.zip"
    temporary = output / (target.name + '.pending')
    assert not target.is_symlink() and not temporary.is_symlink()
    with zipfile.ZipFile(temporary, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for name, data in sorted(payload.items()):
            entry = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            entry.create_system = 3
            entry.external_attr = 0o100644 << 16
            entry.compress_type = zipfile.ZIP_DEFLATED
            archive.writestr(entry, data, compresslevel=9)
    with zipfile.ZipFile(temporary) as archive:
        assert archive.testzip() is None
        assert archive.namelist() == sorted(payload)
        for name, data in payload.items():
            assert archive.read(name) == data
    temporary.replace(target)
    config = output / 'quietroughseas.json'
    assert not config.is_symlink()
    config.write_bytes((ROOT / 'config' / 'quietroughseas.json').read_bytes())
    manifest = {p.name: {'sha256': hashlib.sha256(p.read_bytes()).hexdigest(), 'bytes': p.stat().st_size} for p in (target, config)}
    manifest_path = output / 'manifest.json'
    assert not manifest_path.is_symlink()
    manifest_path.write_text(json.dumps(manifest, indent=2) + '\n')
    return manifest


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=ROOT / 'dist')
    print(json.dumps(build(parser.parse_args().output), indent=2))

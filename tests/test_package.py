import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('qrs_package', ROOT / 'package.py')
assert spec is not None and spec.loader is not None
package = importlib.util.module_from_spec(spec)
spec.loader.exec_module(package)


class PackagingTests(unittest.TestCase):
    def test_reproducible_source_zip(self):
        with tempfile.TemporaryDirectory() as temporary:
            first = Path(temporary) / 'first'
            second = Path(temporary) / 'second'
            a = package.build(first)
            b = package.build(second)
            self.assertEqual(a, b)
            name = 'quietroughseas_1.8.5.zip'
            self.assertEqual((first / name).read_bytes(), (second / name).read_bytes())
            with zipfile.ZipFile(first / name) as archive:
                self.assertIsNone(archive.testzip())
                self.assertEqual(archive.namelist(), sorted(archive.namelist()))
                self.assertEqual(len([n for n in archive.namelist() if n.startswith('src/')]), 8)
                self.assertFalse(any(n.endswith('.dll') or n.startswith(('tests/', 'config/', 'research/')) for n in archive.namelist()))
                for entry in archive.infolist():
                    self.assertEqual(entry.date_time, (1980, 1, 1, 0, 0, 0))
                    self.assertEqual(entry.external_attr >> 16, 0o100644)
                info = json.loads(archive.read('modinfo.json'))
                self.assertEqual(info['modid'], 'quietroughseas')
                self.assertEqual(info['version'], '1.8.5')
                self.assertEqual(info['dependencies']['roughseas'], '5.0.1')
            self.assertEqual((first / 'quietroughseas.json').read_bytes(), (ROOT / 'config/quietroughseas.json').read_bytes())
            self.assertEqual(a[name]['sha256'], hashlib.sha256((first / name).read_bytes()).hexdigest())

    def test_reject_symlink_output(self):
        with tempfile.TemporaryDirectory() as temporary:
            base = Path(temporary)
            (base / 'real').mkdir()
            (base / 'link').symlink_to(base / 'real', target_is_directory=True)
            with self.assertRaises(AssertionError):
                package.build(base / 'link')
            with self.assertRaises(AssertionError):
                package.build(base / 'link' / 'nested')


if __name__ == '__main__':
    unittest.main()

"""The portable ZIP only contains a subset of the repository. Keep its guide self-contained."""
import json
import re
import unittest
from pathlib import Path, PurePosixPath
from urllib.parse import unquote, urlsplit

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / 'docs'


class PortableDocsTest(unittest.TestCase):
    def test_offline_links_and_examples(self):
        names = (DOCS / 'portable.txt').read_text(encoding='utf-8-sig').splitlines()
        self.assertTrue(names)
        self.assertEqual(len(names), len(set(name.casefold() for name in names)))
        files = {'README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.txt'}
        for name in names:
            self.assertRegex(name, r'^[a-z0-9-]+\.(?:md|png)$')
            files.add('docs/' + name)
        for name in sorted(files):
            with self.subTest(file=name):
                path = ROOT / name
                self.assertTrue(path.is_file(), name)
                if path.suffix != '.md':
                    continue
                body = path.read_text(encoding='utf-8-sig')
                self.assertEqual(len(re.findall(r'^```', body, re.M)) % 2, 0)
                for snippet in re.findall(r'^```json\n(.*?)^```', body, re.S | re.M):
                    json.loads(snippet)
                for url in re.findall(r'!?\[[^\]\n]*\]\(([^)\n]+)\)', body):
                    link = urlsplit(url)
                    if link.scheme == 'https':
                        continue
                    self.assertFalse(link.scheme or link.netloc or PurePosixPath(link.path).is_absolute(), url)
                    target = (path.parent / unquote(link.path)).resolve() if link.path else path
                    self.assertIn(target.relative_to(ROOT).as_posix(), files, url)
                    if link.fragment:
                        target_body = target.read_text(encoding='utf-8-sig')
                        explicit = f'id="{link.fragment}"' in target_body
                        headings = [h.strip().lower().replace(' ', '-') for h in
                                    re.findall(r'^#+ (.+)$', target_body, re.M)]
                        self.assertTrue(explicit or link.fragment in headings, url)


if __name__ == '__main__':
    unittest.main()

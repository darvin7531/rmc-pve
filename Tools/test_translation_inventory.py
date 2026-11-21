import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name('translation_inventory.py')


class InventoryTest(unittest.TestCase):
    def test_ftl_and_prototype_candidates(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            source = root / 'Resources/Locale/en-US/test.ftl'
            target = root / 'Resources/Locale/ru-RU/elsewhere.ftl'
            prototypes = root / 'Resources/Prototypes/test.yml'
            for path in (source, target, prototypes):
                path.parent.mkdir(parents=True, exist_ok=True)
            source.write_text('# context\nhello = Hello, { $name }!\n    .description = More\nexisting = Already translated\npartial = Value\n    .desc = Description\n', encoding='utf-8')
            target.write_text('existing = Переведено\npartial = Значение\n', encoding='utf-8')
            prototypes.write_text('- type: entity\n  id: ToolTest\n  name: Test tool\n  description: A test tool.\n  components:\n  - type: Sprite\n    sprite: Objects/foo.rsi\n- type: radioChannel\n  id: Marine\n  name: hello\n- type: dataset\n  id: Words\n  values: [SINGLE, Two words]\n- type: localizedDataset\n  id: Ref\n  values: {prefix: words-prefix-, count: 2}\n', encoding='utf-8')
            guide = root / 'Resources/ServerInfo/Guidebook/a.xml'
            guide.parent.mkdir(parents=True)
            guide.write_text('<Document>Hello [bold]world[/bold]</Document>', encoding='utf-8')
            xaml = root / 'Content.Client/UI/Test.xaml'
            xaml.parent.mkdir(parents=True)
            xaml.write_text('<Label Text="Hello there" Other="technical value" />', encoding='utf-8')
            code = root / 'Content.Shared/Foo.cs'
            code.parent.mkdir(parents=True)
            code.write_text('_popup.PopupClient("There is a fire!", uid);\nvar id = "not-a-message";\n', encoding='utf-8')
            game_map = root / 'Resources/Maps/test.yml'
            game_map.parent.mkdir(parents=True)
            game_map.write_text('entities:\n  - name: The map name\n    sprite: foo.rsi\n', encoding='utf-8')
            output = root / 'out'
            result = subprocess.run([sys.executable, str(SCRIPT), '--root', str(root), '--output', str(output)], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            entries = [json.loads(line) for line in (output / 'inventory.jsonl').read_text(encoding='utf-8').splitlines()]
            ftl = [e for e in entries if e['kind'] == 'ftl']
            self.assertEqual([e['id'] for e in ftl], ['hello', 'partial'])
            self.assertEqual(ftl[1]['missing'], ['.desc'])
            self.assertIn('{ $name }', ftl[0]['source'])
            self.assertIn('.description', ftl[0]['source'])
            yaml = [e for e in entries if e['kind'] == 'prototype']
            self.assertEqual({e['text'] for e in yaml}, {'Test tool', 'A test tool.', 'SINGLE', 'Two words'})
            self.assertEqual({e['prototype_id'] for e in yaml}, {'ToolTest', 'Words'})
            self.assertTrue(all(e['path'] == 'Resources/Prototypes/test.yml' for e in yaml))
            self.assertEqual([e['text'] for e in entries if e['kind'] == 'xaml'], ['Hello there'])
            self.assertEqual([e['text'] for e in entries if e['kind'] == 'code'], ['There is a fire!'])
            self.assertEqual([e['path'] for e in entries if e['kind'] == 'map'], ['Resources/Maps/test.yml'])
            self.assertEqual([e['path'] for e in entries if e['kind'] == 'document'], ['Resources/ServerInfo/Guidebook/a.xml'])
            batches = list((output / 'batches').glob('ftl-*.jsonl'))
            self.assertEqual(len(batches), 1)
            self.assertEqual(len(batches[0].read_text(encoding='utf-8').splitlines()), 2)


if __name__ == '__main__':
    unittest.main()

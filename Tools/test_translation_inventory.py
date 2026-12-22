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
            game_map.write_text('entities:\n  - name: The map name\n    sprite: foo.rsi\n    content: >+\n      Long message\n      second line\n    next: value\n', encoding='utf-8')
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
            maps = [e for e in entries if e['kind'] == 'map']
            self.assertEqual(len(maps), 2)
            self.assertEqual(maps[1]['path'], 'Resources/Maps/test.yml')
            self.assertIn('Long message\n      second line', maps[1]['source_line'])
            self.assertNotIn('next: value', maps[1]['source_line'])
            self.assertEqual([e['path'] for e in entries if e['kind'] == 'document'], ['Resources/ServerInfo/Guidebook/a.xml'])
            batches = list((output / 'batches').glob('ftl-*.jsonl'))
            self.assertEqual(len(batches), 1)
            self.assertEqual(len(batches[0].read_text(encoding='utf-8').splitlines()), 2)


    def test_ui_references_and_dynamic_keybinds_include_engine_ftl(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            source = root / 'Resources/Locale/en-US/game.ftl'
            target = root / 'Resources/Locale/ru-RU/game.ftl'
            engine = root / 'RobustToolbox/Resources/Locale/en-US/engine.ftl'
            protos = root / 'Resources/Prototypes/test.yml'
            xaml = root / 'Content.Client/UI/Main.xaml'
            code = root / 'Content.Client/UI/Test.cs'
            key_ui = root / 'Content.Client/Options/UI/Tabs/KeyRebindTab.xaml.cs'
            key_decl = root / 'Content.Shared/Input/ContentKeyFunctions.cs'
            for f in (source, target, engine, protos, xaml, code, key_ui, key_decl):
                f.parent.mkdir(parents=True, exist_ok=True)
            source.write_text('ui-title = Title { missing-ftl-ref }\n', encoding='utf-8')
            target.write_text('ui-title = Заголовок { target-only-ref } { target-extra }\ntarget-extra = Есть\nengine-only =\n    .desc = Частичное\n', encoding='utf-8')
            engine.write_text('engine-only = Engine label\nui-options-function-open-window = Open window\nui-options-function-hotbar1 = Hotbar one\n', encoding='utf-8')
            protos.write_text('[]\n', encoding='utf-8')
            xaml.write_text('<!-- <Label Text="commented text" /><Label Text="{Loc commented-key}" /> -->\n<Label Text="{Loc \'engine-only\'}" /><Label Text="{Loc \'not-found\'}" /><Label Text="{Loc Broken Key}" />\n<Label Text=\n\'Literal &amp; text\'/><LineEdit PlaceHolder="Search for a camera"/><ui:LabelledContentBox LabelText="Chamber" ButtonText="Eject"/>', encoding='utf-8')
            code.write_text('private static readonly LocId Unknown = "department-Unknown";\npublic LocId Popup = new LocId("popup-key");\nvar indirect = Loc.GetString(Unknown);\nvar a = Loc.GetString(\n  "missing-code");\nvar b = Loc.GetString("prefix-" + value);\nvar c = Loc.TryGetString("optional-key", out var result);\nvar d = Loc.GetString($"{value}");\nvar e = _localizationManager.GetString("manager-key");\nvar label = "Blood:";\ntemperatureMsg.AddText("None");\n', encoding='utf-8')
            with code.open('a', encoding='utf-8') as f:
                f.write('var key = "engine-only.desc";\nif (bad) key = "engine-only.bad";\nLoc.GetString(key);\nLoc.GetString("engine-only.desc");\n')
            key_decl.write_text('public static readonly BoundKeyFunction Open = "OpenWindow";\npublic static readonly BoundKeyFunction Hotbar1 = "Hotbar1";\npublic static BoundKeyFunction[] GetHotbarBoundKeys() => new[] { Hotbar1 };\n', encoding='utf-8')
            key_ui.write_text('AddHeader("ui-options-header-missing");\nAddButton(ContentKeyFunctions.Open);\nforeach (var boundKey in ContentKeyFunctions.GetHotbarBoundKeys()) { AddButton(boundKey); }\n', encoding='utf-8')
            output = root / 'out'
            client_log = root / 'client.log'
            client_log.write_text('[DBG] Unknown messageId (en-US): runtime-missing\n', encoding='utf-8')
            result = subprocess.run([sys.executable, str(SCRIPT), '--root', str(root), '--output', str(output), '--client-log', str(client_log)], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            rows = [json.loads(line) for line in (output / 'inventory.jsonl').read_text().splitlines()]
            self.assertIn('engine-only', {r['id'] for r in rows if r['kind'] == 'ftl'})
            self.assertEqual([r['text'] for r in rows if r['kind'] == 'xaml'], ['Literal & text', 'Search for a camera', 'Chamber', 'Eject'])
            self.assertIn('Blood:', [r['text'] for r in rows if r['kind'] == 'code_review'])
            self.assertIn('None', [r['text'] for r in rows if r['kind'] == 'code'])
            refs = [json.loads(line) for line in (output / 'references.jsonl').read_text().splitlines()]
            states = {(r['id'], r['status']) for r in refs}
            self.assertNotIn('commented-key', {r['id'] for r in refs})
            self.assertIn(('engine-only', 'missing_target'), states)
            self.assertIn(('not-found', 'missing_source'), states)
            self.assertIn(('missing-code', 'missing_source'), states)
            self.assertIn(('manager-key', 'missing_source'), states)
            self.assertIn(('department-Unknown', 'missing_source'), states)
            self.assertTrue(any(r['kind'] == 'csharp_dynamic' and r['id'] == 'Unknown' and 'department-Unknown' in r.get('candidate_ids', []) for r in refs))
            self.assertIn(('popup-key', 'missing_source'), states)
            self.assertIn(('engine-only.desc', 'missing_source'), states)
            self.assertEqual(next(r for r in refs if r['id'] == 'key')['candidate_ids'], ['engine-only.bad', 'engine-only.desc'])
            self.assertIn(('prefix-', 'dynamic'), states)
            self.assertIn(('{value}', 'dynamic'), states)
            self.assertIn(('Broken Key', 'dynamic'), states)
            self.assertIn(('ui-options-header-missing', 'missing_source'), states)
            self.assertIn(('ui-options-function-open-window', 'missing_target'), states)
            self.assertIn(('ui-options-function-hotbar1', 'missing_target'), states)
            self.assertIn(('runtime-missing', 'observed_missing'), states)
            self.assertIn(('missing-ftl-ref', 'missing_source'), states)
            self.assertIn(('target-only-ref', 'missing_source'), states)
            self.assertIn(('target-extra', 'translated'), states)
            self.assertEqual(next(r['kind'] for r in refs if r['id'] == 'optional-key'), 'csharp_try_loc')

    def test_rmc_missing_runtime_locids_are_defined(self):
        from Tools.translation_inventory import ftl_entries
        root = SCRIPT.parent.parent
        ids = {name for path in (root / 'Resources/Locale/en-US').rglob('*.ftl') for name, *_ in ftl_entries(path)}
        self.assertTrue({'rmc-construction-structure-blocked', 'rmc-laser-designator-not-skilled', 'identity-unknown-name', 'cargo-pallet-menu-no-goods-text', 'portable-generator-ui-switch', 'atmos-monitor-enable', 'atmos-monitor-enabled', 'grinder-menu-reagent-quantity'} <= ids)
        grinder = (root / 'Content.Client/Kitchen/UI/GrinderMenu.xaml.cs').read_text(encoding='utf-8-sig')
        self.assertNotIn('Loc.GetString($"{quantity} {proto.LocalizedName}")', grinder)
        for name in ('PumpControl.xaml.cs', 'ScrubberControl.xaml.cs'):
            text = (root / 'Content.Client/Atmos/Monitor/UI/Widgets' / name).read_text(encoding='utf-8-sig')
            self.assertNotIn('Loc.GetString($"{value}")', text)
        self.assertTrue({'air-alarm-ui-vent-direction-value', 'air-alarm-ui-vent-bound-value', 'air-alarm-ui-scrubber-direction-value', 'air-alarm-ui-gas-value'} <= ids)
        self.assertIn('make-ghost-role-verb-get-data-text', (root / 'Content.Client/UserInterface/Systems/Ghost/Controls/Roles/MakeGhostRoleWindow.xaml').read_text())
        ghost = (root / 'Content.Server/Ghost/Roles/Components/GhostRoleComponent.cs').read_text()
        self.assertIn('ghost-role-component-unknown', ids)
        self.assertEqual(ghost.count('"ghost-role-component-unknown"'), 2)
        vehicle = (root / 'Content.Shared/_RMC14/Vehicle/Core/VehicleDeploySystem.cs').read_text(encoding='utf-8-sig')
        self.assertNotIn('Loc.GetString("entity-unknown-name")', vehicle)
        self.assertIn('Loc.GetString("identity-unknown-name")', vehicle)

    def test_output_directory_and_missing_target_are_safe(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            (root / 'Resources/Locale/en-US').mkdir(parents=True)
            (root / 'Resources/Prototypes').mkdir(parents=True)
            output = root / 'out'
            output.mkdir()
            marker = output / 'inventory.jsonl'
            marker.write_text('do not overwrite', encoding='utf-8')
            command = [sys.executable, str(SCRIPT), '--root', str(root), '--output', str(output)]
            result = subprocess.run(command, capture_output=True, text=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertEqual(marker.read_text(), 'do not overwrite')
            marker.unlink()
            result = subprocess.run(command, capture_output=True, text=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn('--allow-missing-target', result.stderr)
            result = subprocess.run(command + ['--allow-missing-target'], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertTrue(json.loads((output / 'summary.json').read_text())['target_missing'])

    def test_entity_overrides_and_unresolved_reagent_locids(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            source = root / 'Resources/Locale/en-US/base.ftl'
            target = root / 'Resources/Locale/ru-RU/base.ftl'
            proto = root / 'Resources/Prototypes/test.yml'
            for path in (source, target, proto):
                path.parent.mkdir(parents=True, exist_ok=True)
            source.write_text('known-name = Name\n', encoding='utf-8')
            target.write_text('custom-entity = Название\n    .desc = Описание\n', encoding='utf-8')
            proto.write_text('- type: entity\n  id: Thing\n  localizationId: custom-entity\n  name: Thing\n  description: A thing\n  suffix: Admin\n- type: reagent\n  id: Reagent\n  name: missing-name\n  desc: known-name\n  physicalDesc: missing-desc\n  flavor: beef\n', encoding='utf-8')
            result = subprocess.run([sys.executable, str(SCRIPT), '--root', str(root), '--output', str(root / 'out')], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            entries = [json.loads(line) for line in (root / 'out/inventory.jsonl').read_text().splitlines()]
            candidates = [e for e in entries if e['kind'] == 'prototype']
            self.assertEqual([(e['text'], e['localization_id'], e['localization_part']) for e in candidates], [('Admin', 'custom-entity', '.suffix')])
            references = [e for e in entries if e['kind'] == 'missing_locid']
            self.assertEqual({e['text'] for e in references}, {'missing-name', 'missing-desc'})


if __name__ == '__main__':
    unittest.main()

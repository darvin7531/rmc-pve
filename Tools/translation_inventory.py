#!/usr/bin/env python3
"""Inventory Fluent messages and candidate human-readable prototype strings."""
import argparse
import html
import json
import re
import subprocess
import sys
from collections import Counter
from pathlib import Path

try:
    import yaml
except ImportError:
    sys.exit('PyYAML is required: python -m pip install PyYAML')

ENTRY = re.compile(r'^(-?[A-Za-z][\w-]*)\s*=')
ATTRIBUTE = re.compile(r'^\s+\.([A-Za-z][\w-]*)\s*=')
HUMAN_FIELDS = {'name', 'description', 'desc', 'title', 'text', 'message', 'caption', 'label', 'examineText', 'greeting', 'summary', 'content', 'spawnMenuRoleName', 'overwatchRoleName', 'actionName', 'actionDesc', 'displayName', 'currentLabel', 'mapName', 'mapNameTemplate'}
REVIEW_FIELDS = {'suffix', 'flavor', 'flavour', 'prefix'}
XAML_ATTR = re.compile(r'''\b(Text|LabelText|ButtonText|Header|HeaderText|Title|ToolTip|ToolTipText|Watermark|Placeholder|PlaceHolder|Caption)\s*=\s*(["'])(.*?)\2''', re.S)
CODE_UI = re.compile(r'\b(?:Popup\w*|Announce\w*|Notify\w*|SendMessage|AddMessage|AddText|SetMarkup(?:Permissive)?|SetMessage)\s*\(\s*\$?"((?:\\.|[^"\\])*)"|\b(?:Text|Title|Message|Placeholder|PlaceHolder)\s*=\s*\$?"((?:\\.|[^"\\])*)"')
CODE_LITERAL = re.compile(r'(?<![\w"])(?:\$?@|@?\$)?"((?:\\.|""|[^"\\])*)"')
TECH_FIELDS = {'id', 'type', 'parent', 'sprite', 'state', 'path', 'texture', 'icon', 'sound', 'shader', 'font', 'color', 'layer', 'map', 'prototype', 'entity', 'category', 'key', 'locId', 'locKey', 'localizationId'}
ID_LIKE = re.compile(r'^[a-z][a-z0-9]*(?:-[a-z0-9]+)+$')


def ftl_entries(path):
    lines = path.read_text(encoding='utf-8-sig').splitlines(keepends=True)
    starts = [(i, m.group(1)) for i, line in enumerate(lines) if (m := ENTRY.match(line))]
    for j, (start, name) in enumerate(starts):
        end = starts[j + 1][0] if j + 1 < len(starts) else len(lines)
        # Comments before the following message are not part of this entry.
        while end > start + 1 and (not lines[end - 1].strip() or lines[end - 1].lstrip().startswith('#')):
            end -= 1
        body = ''.join(lines[start:end]).rstrip('\n')
        attributes = [m.group(1) for line in lines[start + 1:end] if (m := ATTRIBUTE.match(line))]
        value_lines = []
        for line in lines[start + 1:end]:
            if ATTRIBUTE.match(line):
                break
            value_lines.append(line)
        has_value = bool(lines[start].split('=', 1)[1].strip()) or any(
            line.strip() and not line.lstrip().startswith('#') for line in value_lines)
        yield name, body, attributes, has_value, start + 1


def scalar(node):
    return node.value if isinstance(node, yaml.ScalarNode) else None


def mapping(node):
    if not isinstance(node, yaml.MappingNode):
        return {}
    return {scalar(k): v for k, v in node.value if scalar(k) is not None}


def traverse(node, path=(), active=None):
    active = set() if active is None else active
    if id(node) in active:
        return
    if isinstance(node, yaml.ScalarNode):
        if node.tag == 'tag:yaml.org,2002:str':
            yield path, node
        return
    active.add(id(node))
    try:
        if isinstance(node, yaml.MappingNode):
            for key, value in node.value:
                if (name := scalar(key)) is not None:
                    yield from traverse(value, path + (name,), active)
        elif isinstance(node, yaml.SequenceNode):
            for index, value in enumerate(node.value):
                yield from traverse(value, path + (index,), active)
    finally:
        active.remove(id(node))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--root', type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument('--engine-root', type=Path, help='pinned RobustToolbox checkout (defaults to ROOT/RobustToolbox)')
    parser.add_argument('--client-log', type=Path, action='append', default=[], help='scan client log for Unknown messageId (repeatable)')
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--source', default='en-US')
    parser.add_argument('--target', default='ru-RU')
    parser.add_argument('--allow-missing-target', action='store_true', help='treat an absent target locale as new and empty')
    parser.add_argument('--batch-size', type=int, default=100, help='records per JSONL batch (default: 100)')
    args = parser.parse_args()
    root = args.root.resolve()
    engine = (args.engine_root or root / 'RobustToolbox').resolve()
    engine_locale = engine / 'Resources/Locale'
    engine_available = (engine_locale / args.source).is_dir()
    def display_path(path):
        if path.is_relative_to(engine):
            return 'RobustToolbox/' + path.relative_to(engine).as_posix()
        return path.relative_to(root).as_posix()
    loc = root / 'Resources/Locale'
    protos = root / 'Resources/Prototypes'
    source = loc / args.source
    target = loc / args.target
    if args.batch_size < 1:
        parser.error('--batch-size must be positive')
    if not source.is_dir() or not protos.is_dir():
        parser.error('source locale or Resources/Prototypes missing')
    if args.output.exists() and (not args.output.is_dir() or any(args.output.iterdir())):
        parser.error('output must be a new or empty directory; existing files will not be overwritten')
    if not target.is_dir() and not args.allow_missing_target:
        parser.error('target locale does not exist; use --allow-missing-target only for a new locale')
    for log in args.client_log:
        if not log.is_file():
            parser.error(f'client log does not exist: {log}')
    args.output.mkdir(parents=True, exist_ok=True)
    source_files = sorted(source.rglob('*.ftl')) + sorted((engine_locale / args.source).rglob('*.ftl'))
    target_files = (sorted(target.rglob('*.ftl')) if target.exists() else []) + sorted((engine_locale / args.target).rglob('*.ftl'))
    target_ids = {}
    target_entries = []
    for path in target_files:
        for name, body, attrs, value, line in ftl_entries(path):
            target_entries.append((path, name, body, attrs, value, line))
            existing = target_ids.setdefault(name, {'attributes': set(), 'value': False})
            existing['attributes'].update(attrs)
            existing['value'] |= value
    all_source_ids = set()
    source_parts = {}
    all_entries = []
    for path in source_files:
        for name, body, attrs, value, line in ftl_entries(path):
            all_source_ids.add(name)
            parts = source_parts.setdefault(name, {'attributes': set(), 'value': False})
            parts['attributes'].update(attrs)
            parts['value'] |= value
            all_entries.append((path, name, body, attrs, value, line))
    records = []
    for path, name, body, attrs, value, line in all_entries:
        translated = target_ids.get(name, {'attributes': set(), 'value': False})
        missing = (['value'] if value and not translated['value'] else []) + ['.' + a for a in attrs if a not in translated['attributes']]
        if missing:
            records.append({'kind': 'ftl', 'path': display_path(path), 'line': line, 'id': name, 'missing': missing, 'source': body})
    issues = []
    proto_files = sorted((*protos.rglob('*.yml'), *protos.rglob('*.yaml')))
    for path in proto_files:
        try:
            documents = list(yaml.compose_all(path.read_text(encoding='utf-8-sig'), Loader=yaml.BaseLoader))
        except (UnicodeError, yaml.YAMLError) as exc:
            issues.append({'path': path.relative_to(root).as_posix(), 'error': str(exc)})
            continue
        for doc in documents:
            nodes = doc.value if isinstance(doc, yaml.SequenceNode) else [doc]
            for node in nodes:
                data = mapping(node)
                ptype = scalar(data.get('type'))
                pid = scalar(data.get('id'))
                if not ptype:
                    continue
                for field, item in traverse(node):
                    if not field:
                        continue
                    key = next((x for x in reversed(field) if isinstance(x, str)), '')
                    text = item.value.strip()
                    if not text or key in TECH_FIELDS or not re.search('[A-Za-z]', text):
                        continue
                    if ptype == 'reagent' and len(field) == 1 and key == 'flavor':
                        continue  # ProtoId<FlavorPrototype>, not display text.
                    if len(field) == 1 and ((ptype == 'reagent' and key in {'name', 'desc', 'physicalDesc'}) or (ptype == 'accessLevel' and key == 'name')):
                        if text not in all_source_ids:
                            records.append({'kind': 'missing_locid', 'confidence': 'review', 'path': path.relative_to(root).as_posix(), 'line': item.start_mark.line + 1, 'prototype_type': ptype, 'prototype_id': pid, 'field': list(field), 'text': item.value})
                        continue
                    entity_loc = None
                    part = None
                    if ptype == 'entity' and pid and len(field) == 1 and key in {'name', 'description', 'suffix'}:
                        entity_loc = scalar(data.get('localizationId')) or 'ent-' + pid
                        part = {'name': 'value', 'description': '.desc', 'suffix': '.suffix'}[key]
                        attr = part.lstrip('.')
                        if any((d.get(entity_loc, {}).get('value', False) if part == 'value' else attr in d.get(entity_loc, {}).get('attributes', set())) for d in (source_parts, target_ids)):
                            continue
                    if text in all_source_ids:
                        continue
                    if ptype == 'localizedDataset' and key == 'prefix':
                        continue
                    if ptype == 'dataset' and field[0] == 'values':
                        confidence = 'likely'
                    elif isinstance(field[-1], int):
                        if key not in HUMAN_FIELDS and len(text.split()) < 2:
                            continue
                        confidence = 'review'
                    elif key in REVIEW_FIELDS:
                        confidence = 'review'
                    elif key in HUMAN_FIELDS:
                        confidence = 'review' if ID_LIKE.fullmatch(text) else 'likely'
                    elif len(text.split()) > 1 and not re.search(r'[/\\]|\.(?:rsi|ogg|png|yml|yaml|ftl)\b', text, re.I):
                        confidence = 'review'
                    else:
                        continue
                    record = {'kind': 'prototype', 'confidence': confidence, 'path': path.relative_to(root).as_posix(), 'line': item.start_mark.line + 1, 'prototype_type': ptype, 'prototype_id': pid, 'field': list(field), 'text': item.value}
                    if entity_loc:
                        record.update(localization_id=entity_loc, localization_part=part)
                    records.append(record)
    for path in sorted((root / 'Resources/ServerInfo').rglob('*')):
        if path.is_file() and path.suffix.lower() in {'.xml', '.txt', '.md'}:
            records.append({'kind': 'document', 'path': path.relative_to(root).as_posix(), 'source': path.read_text(encoding='utf-8-sig')})
    for path in sorted((root / 'Content.Client').rglob('*.xaml')):
        data = re.sub(r'<!--[\s\S]*?-->', lambda m: re.sub(r'[^\n]', ' ', m.group()), path.read_text(encoding='utf-8-sig'))
        for match in XAML_ATTR.finditer(data):
            text = html.unescape(match.group(3))
            if text.strip() and not text.strip().startswith('{') and re.search('[A-Za-z]', text):
                records.append({'kind': 'xaml', 'confidence': 'review', 'path': path.relative_to(root).as_posix(), 'line': data.count('\n', 0, match.start()) + 1, 'field': match.group(1), 'text': text})
    map_files = sorted((* (root / 'Resources/Maps').rglob('*.yml'), * (root / 'Resources/Maps').rglob('*.yaml')))
    map_field = re.compile(r'^\s*(?:-\s+)?(name|description|desc|text|content|message|title):\s*(.*?)\s*$')
    for path in map_files:
        block = None
        with path.open(encoding='utf-8-sig') as stream:
            for line_number, line in enumerate(stream, 1):
                if block is not None:
                    indent = len(line) - len(line.lstrip(' '))
                    if not line.strip() or indent > block['indent']:
                        block['source_line'] += line
                        continue
                    block.pop('indent')
                    records.append(block)
                    block = None
                if not (match := map_field.match(line)):
                    continue
                raw = match.group(2)
                record = {'kind': 'map', 'confidence': 'review', 'path': path.relative_to(root).as_posix(), 'line': line_number, 'field': match.group(1), 'source_line': line.rstrip()}
                if re.fullmatch(r'[>|][1-9+\-]*(?:\s*#.*)?', raw):
                    record['source_line'] = line
                    record['indent'] = len(line) - len(line.lstrip(' '))
                    block = record
                elif re.search('[A-Za-z]', raw) and raw not in all_source_ids:
                    records.append(record)
        if block is not None:
            block.pop('indent')
            records.append(block)
    (args.output / 'map-files.txt').write_text(''.join(path.relative_to(root).as_posix() + '\n' for path in map_files), encoding='utf-8')
    # ponytail: lexical candidates only; use a C# parser for complete semantic coverage.
    code_files = []
    for directory in ('Content.Client', 'Content.Server', 'Content.Shared'):
        for path in sorted((root / directory).rglob('*.cs')):
            code_files.append(path.relative_to(root).as_posix())
            for line_number, line in enumerate(path.read_text(encoding='utf-8-sig').splitlines(), 1):
                if line.lstrip().startswith('//'):
                    continue
                for match in CODE_UI.finditer(line):
                    text = match.group(1) or match.group(2)
                    if text and re.search('[A-Za-z]', text):
                        records.append({'kind': 'code', 'confidence': 'review', 'path': path.relative_to(root).as_posix(), 'line': line_number, 'text': text, 'source_line': line.strip()})
                for match in CODE_LITERAL.finditer(line):
                    text = match.group(1)
                    if text not in all_source_ids and re.search('[A-Za-z]', text) and (re.search(r'\s', text) or text.endswith((':', '!', '?'))):
                        records.append({'kind': 'code_review', 'confidence': 'review', 'path': path.relative_to(root).as_posix(), 'line': line_number, 'text': text, 'source_line': line.strip()})
    (args.output / 'code-files.txt').write_text(''.join(p + '\n' for p in code_files), encoding='utf-8')
    references = []
    def reference_status(ident, attribute=None):
        if attribute is None and '.' in ident:
            ident, attribute = ident.split('.', 1)
        def exists(parts):
            entry = parts.get(ident, {})
            return attribute in entry.get('attributes', set()) if attribute else entry.get('value', False)
        if not exists(source_parts):
            return 'missing_source' if engine_available else 'missing_source_engine_unavailable'
        return 'translated' if exists(target_ids) else 'missing_target'
    def add_reference(path, text, offset, ident, kind):
        references.append({'kind': kind, 'path': display_path(path), 'line': text.count('\n', 0, offset) + 1, 'id': ident, 'status': reference_status(ident)})
    ftl_reference = re.compile(r'\{\s*(-?[A-Za-z][\w-]*)(?:\.([A-Za-z][\w-]*))?\s*(?=[(}]|->)')
    for locale_role, entries in (('source', all_entries), ('target', target_entries)):
        for path, name, body, _, _, line in entries:
            for match in ftl_reference.finditer(body):
                ident, attribute = match.groups()
                if re.fullmatch(r'[A-Z][A-Z0-9_-]*', ident):
                    continue
                status = reference_status(ident, attribute)
                if locale_role == 'target':
                    target_part = target_ids.get(ident, {})
                    present = attribute in target_part.get('attributes', set()) if attribute else target_part.get('value', False)
                    if present:
                        status = 'translated'
                references.append({'kind': 'ftl_ref', 'locale_role': locale_role, 'path': display_path(path), 'line': line + body.count('\n', 0, match.start()), 'message_id': name, 'id': ident, 'attribute': attribute, 'status': status})
    loc_xaml = re.compile(r'''\{Loc\s+([^}]+)\}''')
    loc_csharp = re.compile(r'\b(?:Loc|_loc|locMan|localizationMan|_localization|_localizationManager)\.(GetString|GetStringOrNull|TryGetString)\s*\(\s*"([A-Za-z][\w-]*(?:\.[A-Za-z][\w-]*)?)"')
    loc_interpolated = re.compile(r'\b(?:Loc|_loc|locMan|localizationMan|_localization|_localizationManager)\.(GetString|GetStringOrNull|TryGetString)\s*\(\s*\$"([^"\n]*)"')
    loc_id = re.compile(r'\bLocId\??\s+(\w+)\s*(?:\{[^{}]*\}\s*)?=\s*(?:new\s+LocId\s*\(\s*)?"([A-Za-z][\w-]*(?:\.[A-Za-z][\w-]*)?)"')
    assignment = re.compile(r'(?<![.\w])(\w+)\s*=\s*"([A-Za-z][\w-]*(?:\.[A-Za-z][\w-]*)?)"\s*;')
    loc_variable = re.compile(r'\b(?:Loc|_loc|locMan|localizationMan|_localization|_localizationManager)\.(GetString|GetStringOrNull|TryGetString)\s*\(\s*([A-Za-z_]\w*(?:\.\w+)*)')
    for path in sorted((root / 'Content.Client').rglob('*.xaml')):
        text = re.sub(r'<!--[\s\S]*?-->', lambda m: re.sub(r'[^\n]', ' ', m.group()), path.read_text(encoding='utf-8-sig'))
        for m in loc_xaml.finditer(text):
            expression = m.group(1).strip()
            match = re.fullmatch(r'''(?:'([A-Za-z][\w-]*)'|"([A-Za-z][\w-]*)"|([A-Za-z][\w-]*))''', expression)
            ident = next((g for g in match.groups() if g), None) if match else expression
            add_reference(path, text, m.start(), ident, 'xaml_loc')
            if not match:
                references[-1]['status'] = 'dynamic'
    for directory in ('Content.Client', 'Content.Server', 'Content.Shared'):
        for path in sorted((root / directory).rglob('*.cs')):
            text = path.read_text(encoding='utf-8-sig')
            # ponytail: lexical candidates only; semantic dataflow needs a C# parser.
            loc_candidates = {}
            for m in loc_id.finditer(text):
                line_start = text.rfind('\n', 0, m.start()) + 1
                if not text[line_start:m.start()].lstrip().startswith('//'):
                    add_reference(path, text, m.start(), m.group(2), 'csharp_locid')
                    loc_candidates.setdefault(m.group(1), set()).add(m.group(2))
            assignments = {}
            for m in assignment.finditer(text):
                if '//' not in text[text.rfind('\n', 0, m.start()) + 1:m.start()]:
                    assignments.setdefault(m[1], []).append((m.start(), m[2]))
            for m in loc_variable.finditer(text):
                line_start = text.rfind('\n', 0, m.start()) + 1
                if not text[line_start:m.start()].lstrip().startswith('//'):
                    add_reference(path, text, m.start(), m.group(2), 'csharp_dynamic')
                    references[-1]['status'] = 'dynamic'
                    variable = m[2].removeprefix('this.')
                    candidates = set(loc_candidates.get(variable, ()))
                    for pos, key in assignments.get(m[2], ()):
                        if pos < m.start() and (variable.startswith('_') or '}' not in text[pos:m.start()]):
                            candidates.add(key)
                    if candidates:
                        references[-1]['candidate_ids'] = sorted(candidates)
                        references[-1]['candidate_status'] = {key: reference_status(key) for key in sorted(candidates)}
            for m in loc_interpolated.finditer(text):
                line_start = text.rfind('\n', 0, m.start()) + 1
                if text[line_start:m.start()].lstrip().startswith('//'):
                    continue
                kind = 'csharp_loc' if m.group(1) == 'GetString' else 'csharp_try_loc'
                add_reference(path, text, m.start(), m.group(2), kind)
                if '{' in m.group(2) or not re.match(r'\s*[,)]', text[m.end():]):
                    references[-1]['status'] = 'dynamic'
            for m in loc_csharp.finditer(text):
                line_start = text.rfind('\n', 0, m.start()) + 1
                if not text[line_start:m.start()].lstrip().startswith('//'):
                    kind = 'csharp_loc' if m.group(1) == 'GetString' else 'csharp_try_loc'
                    add_reference(path, text, m.start(), m.group(2), kind)
                    if not re.match(r'\s*[,)]', text[m.end():]):
                        references[-1]['status'] = 'dynamic'
    declarations = {}
    for cls, path in (('CMKeyFunctions', root / 'Content.Shared/_RMC14/Input/CMKeyFunctions.cs'), ('ContentKeyFunctions', root / 'Content.Shared/Input/ContentKeyFunctions.cs'), ('EngineKeyFunctions', engine / 'Robust.Shared/Input/KeyFunctions.cs')):
        if path.is_file():
            text = path.read_text(encoding='utf-8-sig')
            for m in re.finditer(r'\bBoundKeyFunction\s+(\w+)\s*=\s*"([^"]+)"', text):
                declarations[(cls, m.group(1))] = m.group(2)
    key_ui = root / 'Content.Client/Options/UI/Tabs/KeyRebindTab.xaml.cs'
    unresolved_bindings = []
    if key_ui.is_file():
        text = key_ui.read_text(encoding='utf-8-sig')
        for m in re.finditer(r'\b(?:AddHeader|AddCheckBox|AddToggleCvarCheckBox)\(\s*"([A-Za-z][\w-]*)"', text):
            add_reference(key_ui, text, m.start(), m.group(1), 'keybind_ui')
        for m in re.finditer(r'\bAddButton\(\s*(\w+KeyFunctions)\.(\w+)\s*\)', text):
            function = declarations.get((m.group(1), m.group(2)))
            if function is None:
                unresolved_bindings.append({'path': display_path(key_ui), 'line': text.count('\n', 0, m.start()) + 1, 'function': m.group(0)})
                continue
            kebab = re.sub(r'(?<!^)([A-Z][a-z]|(?<=[a-z])[A-Z])', r'-\1', function).strip().lower()
            add_reference(key_ui, text, m.start(), 'ui-options-function-' + kebab, 'keybind')
        hotbar_decl = root / 'Content.Shared/Input/ContentKeyFunctions.cs'
        hotbar_use = re.search(r'ContentKeyFunctions\.GetHotbarBoundKeys\(\)', text)
        if hotbar_use and hotbar_decl.is_file():
            declaration_text = hotbar_decl.read_text(encoding='utf-8-sig')
            method = re.search(r'\bGetHotbarBoundKeys\(\)\s*=>\s*new\[\]\s*\{([^}]*)\}', declaration_text, re.S)
            if method:
                for name in re.findall(r'\b[A-Za-z]\w*\b', method.group(1)):
                    function = declarations.get(('ContentKeyFunctions', name))
                    if function is None:
                        unresolved_bindings.append({'path': display_path(hotbar_decl), 'function': name})
                        continue
                    kebab = re.sub(r'(?<!^)([A-Z][a-z]|(?<=[a-z])[A-Z])', r'-\1', function).strip().lower()
                    add_reference(key_ui, text, hotbar_use.start(), 'ui-options-function-' + kebab, 'keybind')
            else:
                unresolved_bindings.append({'path': display_path(hotbar_decl), 'function': 'GetHotbarBoundKeys'})
    missing_log = re.compile(r'Unknown messageId\s*\(([^)]+)\):\s*([^\s]+)')
    for log in args.client_log:
        with log.open(encoding='utf-8-sig', errors='replace') as stream:
            for line_number, line in enumerate(stream, 1):
                if match := missing_log.search(line):
                    culture, ident = match.groups()
                    references.append({'kind': 'client_log', 'path': str(log), 'line': line_number, 'id': ident, 'culture': culture, 'status': 'observed_missing', 'static_status': reference_status(ident)})
    with (args.output / 'references.jsonl').open('w', encoding='utf-8') as stream:
        for record in references:
            stream.write(json.dumps(record, ensure_ascii=False) + '\n')
    output = args.output / 'inventory.jsonl'
    with output.open('w', encoding='utf-8', newline='\n') as stream:
        for record in records:
            stream.write(json.dumps(record, ensure_ascii=False) + '\n')
    batches = args.output / 'batches'
    batches.mkdir()
    groups = {}
    for record in records:
        group = record['kind'] + ('-' + record['confidence'] if record['kind'] == 'prototype' else '')
        groups.setdefault(group, []).append(record)
    for group, entries in groups.items():
        for start in range(0, len(entries), args.batch_size):
            path = batches / f'{group}-{start // args.batch_size + 1:05}.jsonl'
            with path.open('w', encoding='utf-8', newline='\n') as stream:
                for record in entries[start:start + args.batch_size]:
                    stream.write(json.dumps(record, ensure_ascii=False) + '\n')
    counts = Counter(record['kind'] + (':' + record['confidence'] if record['kind'] == 'prototype' else '') for record in records)
    try:
        revision = subprocess.run(['git', '-C', str(root), 'rev-parse', 'HEAD'], capture_output=True, text=True, check=True).stdout.strip()
    except (OSError, subprocess.CalledProcessError):
        revision = None
    missing_dirs = [p for p in ('Resources/ServerInfo', 'Resources/Maps', 'Content.Client', 'Content.Server', 'Content.Shared') if not (root / p).is_dir()]
    if not engine_available:
        missing_dirs.append('RobustToolbox/Resources/Locale/' + args.source)
    try:
        tree = subprocess.run(['git', '-C', str(root), 'ls-tree', 'HEAD', 'RobustToolbox'], capture_output=True, text=True, check=True).stdout.split()
        engine_expected = tree[2] if len(tree) >= 3 and tree[0] == '160000' else None
        engine_revision = subprocess.run(['git', '-C', str(engine), 'rev-parse', 'HEAD'], capture_output=True, text=True, check=True).stdout.strip() if engine_available else None
    except (OSError, subprocess.CalledProcessError):
        engine_expected = engine_revision = None
    reference_counts = Counter(r['kind'] + ':' + r['status'] for r in references)
    summary = {'source_revision': revision, 'engine_expected_revision': engine_expected, 'engine_revision': engine_revision, 'engine_revision_matches': engine_expected == engine_revision if engine_expected and engine_revision else None, 'source_locale': args.source, 'target_locale': args.target, 'target_missing': not target.is_dir(), 'source_ftl_files': len(source_files), 'target_ftl_files': len(target_files), 'prototype_files': len(proto_files), 'map_files': len(map_files), 'code_files': len(code_files), 'missing_directories': missing_dirs, 'counts': dict(sorted(counts.items())), 'reference_counts': dict(sorted(reference_counts.items())), 'unresolved_keybindings': unresolved_bindings, 'errors': issues}
    (args.output / 'summary.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(summary, ensure_ascii=False, indent=2))
    if issues or summary['engine_revision_matches'] is False:
        sys.exit(1)


if __name__ == '__main__':
    main()

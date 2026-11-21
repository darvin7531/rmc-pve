# Translation inventory

Create a reviewable source queue; this does not modify the game or translate anything.
Requires Python 3.10+ and PyYAML (`python -m pip install PyYAML`). Run from a **complete checkout** (including `Resources/Maps`, `Resources/ServerInfo` and `Content.*`):

```sh
python Tools/translation_inventory.py --output /path/outside/repository/translation-queue --source en-US --target ru-RU --allow-missing-target --batch-size 100
python -m unittest Tools.test_translation_inventory
```

- `inventory.jsonl`: one record per source entry, with original text, relative path and location. FTL records preserve message syntax, selectors, variables and attributes; `missing` indicates which values/attributes are missing globally from the target locale. The complete source message is present even if only an attribute is missing; do not overwrite already translated parts.
- `batches/`: the same records split by kind and confidence, 100 records per batch by default. The output directory must be new or empty; the tool will not overwrite existing files. The flag `--allow-missing-target` explicitly treats a missing target directory as a new empty locale; omit it once the locale exists.
- `summary.json`: checkout revision, scanned file counts, missing optional directories, candidate counts and YAML parse errors. A parse error returns a nonzero exit code; do not use the queue as complete until fixed. Revision does not prove the working tree is clean.
- `code-files.txt`, `map-files.txt`: full lists of scanned C# and map files for further review.

For machine translation, give the model a batch and require it to preserve `path`, `line`, prototype `type`/`id`, `field`, message IDs, placeholders, Fluent expressions, markup, selectors, escaping and references. Ask it to return the same JSON records with only a separate `translation` field added; do not use the result directly without syntax, semantic and in-game review. Do not translate IDs, resource paths, component names, or markup. Fluent records should be translated as complete entries and then merged by ID and `missing` into the appropriate locale files; the queue itself is not a set of importable FTL files.

## Interpretation and limits

- `ftl` covers messages and terms from the selected source locale; matching target IDs and attributes are compared **globally**, not by directory. The scanner is a line-oriented extractor, not a Fluent grammar validator: validate Fluent separately. Duplicate IDs and invalid Fluent require project validation. Comments before messages are not included; consult the original file for translation context.
- `prototype-likely` and `prototype-review` are candidates, not proof a field should be translated or that it is displayed in game. `review` includes ambiguous identifiers, fields, suffixes and list values. YAML references to existing source Fluent IDs are excluded; unresolved reference-looking strings are retained as review candidates. `dataset` literal values are included. For explicit entity name/description/suffix fields, `localization_id` and `localization_part` identify the corresponding Fluent entry; existing source or target values are not repeated. Inherited names are not resolved, and abstract prototypes are retained.
- `missing_locid` records known LocId fields in reagent and access-level prototypes that do not match source FTL; these are **not translation text**. Investigate possible engine/submodule resources or broken references before acting. Other prototype types and nested fields are not schema-classified exhaustively. Preserve prototype identity and never blindly replace scalar values: some fields require new Fluent IDs or code changes. Entity names/descriptions use automatic localization IDs rather than manually inserted LocId references (see `Content.IntegrationTests/Tests/Localization/EntityPrototypeLocalizationTest.cs`).
- `document` contains complete ServerInfo XML/TXT/MD files, with markup intact. Some may not be used by the active mode or may need chunking. These files are not automatically mapped to a target locale.
- `xaml`, `code` and `map` are conservative line-based **review** candidates. C# handles only common single-line UI patterns, not all literals, interpolated/verbatim/raw strings, multiline calls, generated UI or engine code. XAML matches selected same-line attributes. Map scanning retains block scalar source but does not parse YAML and cannot identify every text-bearing component. See the file lists and inspect other sources manually. Embedded maps, resources in other formats and submodules are not fully inventoried.
- Missing source directories in a sparse checkout silently limit optional scans; use a complete checkout and check counts. This is an inventory, not proof that all player-facing text was found or that detected text is safe to translate. It also does not switch the game's culture: `Content.Shared/Localizations/ContentLocalizationManager.cs` sets `en-US` in the examined revision.

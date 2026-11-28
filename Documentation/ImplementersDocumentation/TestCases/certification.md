# Instrumenting & Running the IDS Test Suite (Certification Guide)

> **Status**: Living specification — this document defines how IDS checkers, test harnesses, and certification runners consume [test-suite.json](test-suite.json) and will be extended over time.

---

## Rationale

The IDS Implementers Documentation test suite is designed to be **machine-readable**, **schema-aware**, and **variation-capable**:

1. **Decoupled artifacts**: IDS specifications (`.ids`), IFC test models (`.ifc`), and expected outcomes (`test-suite.json`) are maintained independently with semantic, outcome-free filenames. A single IDS or IFC model can be reused across multiple `pass`, `fail`, `not_applicable`, and `invalid_ids` test cases.
2. **Multi-schema coverage**: Canonical IFC fixtures are generated deterministically across all applicable IFC schemas (`IFC2X3`, `IFC4`, `IFC4X3_ADD2`) so that checkers can be verified across schema versions without duplicating test definitions.
3. **Combinatorial variation testing**: Optional variation expansion (`GenerateIfcModels --expand-variations`) generates semantically equivalent IFC representations (e.g. occurrence vs. type inheritance, `IfcMaterialLayerSetUsage` / `IfcMaterialProfileSetUsage`, `IFC2X3` `IfcClassificationNotation` vs. `IfcClassificationReference`, nested classification chains, multi-item sets, STEP21 real-literal and non-ASCII encodings). Every expanded variation of a model **must** produce the exact same verification outcome as its baseline file.

---

## Resolution & Execution Contract

### 1. Base directory
All relative paths and logical model stems in [test-suite.json](test-suite.json) (`tests[].ids` and `tests[].ifc`) are resolved relative to the directory containing `test-suite.json` (`Documentation/ImplementersDocumentation/TestCases/`).

### 2. Resolving IFC files on disk
For a test's referenced logical model stem `stem = test.ifc` (e.g. `material/wall_material_foo`) and each candidate `schema`:
- Discover all matching files on disk:
  1. `<baseDir>/<stem>.<schema>.ifc` (default 1:1 baseline file), and/or
  2. `<baseDir>/<stem>.<variation>.<schema>.ifc`, where `<variation>` is a non-empty single segment containing **no `.` characters** (produced when `--expand-variations` is enabled).

If a model legitimately does not support a given schema (e.g. an `IFC4+`-only construct such as `IfcMaterialConstituentSet` or `IfcDate`), no file exists on disk for that schema and it is skipped; every test must still resolve to at least one `.ifc` file overall. Every discovered file for `(stem, schema)` is an independent test execution and **must** satisfy the resolved expected outcome for `schema`.

### 3. `ifcVersion` schema scoping
For each test, inspect the `ifcVersion` attribute(s) on `<specification>` in the `.ids` file (space-separated tokens from `{IFC2X3, IFC4, IFC4X3_ADD2}`).
- **Current rule**: Only schemas defined in the `.ids` specification's `ifcVersion` are to be tested. If a referenced IFC model also exists in a schema not listed in the `.ids` `ifcVersion` (for example, an `IFC4X3_ADD2` file for an IDS declaring `ifcVersion="IFC2X3 IFC4"`), **skip** that model.
- For `invalid_ids` tests (where the `.ids` file may fail XML/XSD parsing before `ifcVersion` can be read), validate the `.ids` file directly and assert rejection without requiring IFC execution.

### 4. Resolving the expected outcome per schema
Given `test.outcomes` and a target `schema`:
1. Look for an entry with `outcome.ifcSchema == schema`.
2. If none exists, fall back to the entry where `outcome.ifcSchema` is omitted (`null`).
3. If neither exists, skip the schema's model (no outcome declared for it).

### 5. Operational semantics of `expected`

| `expected` | Meaning for an IDS checker / certification runner |
| --- | --- |
| `pass` | The `.ids` file is valid **and** all specifications pass against the IFC model. |
| `fail` | The `.ids` file is valid **and** at least one specification fails against the IFC model. |
| `not_applicable` | Skip. |
| `invalid_ids` | The `.ids` file is intentionally invalid (fails IDS XSD and/or IDS audit rules). The runner must assert that IDS validation rejects the file (do not run pass/fail IFC checking on it). |

---

## Reference Pseudocode

```python
base_dir = Path("Documentation/ImplementersDocumentation/TestCases")
suite = json.loads((base_dir / "test-suite.json").read_text(encoding="utf-8"))

for test in suite["tests"]:
    ids_path = base_dir / test["ids"]
    model_stem = test["ifc"]  # e.g. "material/wall_material_foo"

    # 1. Handle intentionally invalid IDS files first
    if any(o["expected"] == "invalid_ids" for o in test["outcomes"]):
        assert validate_ids(ids_path) is False, f"{test['id']}: expected invalid_ids"
        continue

    # 2. Valid IDS: read declared ifcVersion schemas from <specification ifcVersion="...">
    assert validate_ids(ids_path) is True, f"{test['id']}: expected valid IDS"
    ids_schemas = parse_ids_ifc_versions(ids_path)  # e.g. ["IFC2X3", "IFC4", "IFC4X3_ADD2"]

    tested_any = False
    for schema in ids_schemas:
        # 3. Resolve expected outcome (schema-specific entry overrides default fallback)
        outcome = (
            find_outcome(test["outcomes"], ifc_schema=schema)
            or find_outcome(test["outcomes"], ifc_schema=None)
        )
        if outcome is None or outcome["expected"] == "not_applicable":
            continue
        expected = outcome["expected"]  # "pass" | "fail"

        # 4. Discover all IFC files for (model_stem, schema), including expanded variations
        ifc_files = resolve_model_files(base_dir, model_stem, schema)
        if not ifc_files:
            continue  # fixture does not apply to this schema (e.g. IFC4+-only construct)

        # 5. Execute IDS check against every discovered file (baseline and all variations)
        for ifc_path in ifc_files:
            tested_any = True
            actual = run_ids_checker(ids_path, ifc_path)  # -> "pass" | "fail"
            assert actual == expected, (
                f"{test['id']} [{schema}] ({ifc_path.name}): expected {expected}, got {actual}"
            )

    assert tested_any, f"No IFC files executed for {test['id']} ({model_stem})"


def resolve_model_files(base_dir: Path, model_stem: str, schema: str) -> list[Path]:
    stem_path = base_dir / model_stem
    folder = stem_path.parent
    stem = stem_path.name
    files = []

    exact = folder / f"{stem}.{schema}.ifc"
    if exact.exists():
        files.append(exact)

    prefix = f"{stem}."
    suffix = f".{schema}.ifc"
    for candidate in sorted(folder.glob(f"{stem}.*.{schema}.ifc")):
        variation = candidate.name[len(prefix) : -len(suffix)]
        if variation and "." not in variation:
            files.append(candidate)

    return files
```

---

## Running Expanded Variations

By default, the repository commits the 1:1 baseline `.ifc` files (`<stem>.<schema>.ifc`). To stress-test an IDS checker against all combinatorial IFC variations locally or in CI:

```powershell
.\RepositoryAutomation\build.ps1 GenerateIfcModels --expand-variations
```

Then run your test harness using the same `resolve_model_files` logic above — no changes to `test-suite.json` are required.

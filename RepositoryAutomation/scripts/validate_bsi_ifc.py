#!/usr/bin/env python3
"""
Run buildingSMART ifc-gherkin-rules validation locally or in CI against generated IFC test cases.

Usage (with uv):
    uv run --with-requirements <ifc-gherkin-rules>/requirements.txt --with ifcopenshell \
        python RepositoryAutomation/scripts/validate_bsi_ifc.py \
        --rules-dir <path-to-ifc-gherkin-rules> \
        --filter "classification/*" \
        --output-md bsi-validation-report.md

Or let the buildingSMART Validation Service do the checks through its API (no other packages needed):
    BSI_VALIDATION_API_TOKEN=... python RepositoryAutomation/scripts/validate_bsi_ifc.py --api \
        --filter "classification/*" \
        --output-md bsi-validation-report.md
"""

from __future__ import annotations

import argparse
import base64
import concurrent.futures
import fnmatch
import html
import http.client
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from collections import defaultdict, deque
from pathlib import Path
from typing import Any, Iterable


RULE_TYPE_TAGS = {
    "ALL": [],
    "INFORMAL_PROPOSITION": ["@informal-proposition"],
    "IMPLEMENTER_AGREEMENT": ["@implementer-agreement"],
    "CRITICAL": ["@critical"],
    "INDUSTRY_PRACTICE": ["@industry-practice"],
}


def decode_embedded(element: dict[str, Any], key: str) -> list[Any]:
    entries = element.get(key)
    if not entries:
        return []
    raw = entries[0].get("data", "")
    if not raw:
        return []
    return json.loads(base64.b64decode(raw).decode("utf-8"))


def validate_single_file(
    ifc_path: Path,
    testcases_dir: Path,
    rules_dir: Path,
    rule_type: str,
    max_outcomes: int,
    timeout_seconds: int,
) -> dict[str, Any]:
    rel = ifc_path.relative_to(testcases_dir).as_posix()
    fd, json_path = tempfile.mkstemp(suffix=".json", prefix="bsi_val_")
    os.close(fd)

    cmd = [
        sys.executable,
        "-m",
        "behave",
        "--tags=-disabled",
    ]
    tags = RULE_TYPE_TAGS.get(rule_type, [])
    if tags:
        cmd.append("--tags=" + " and ".join(tags))

    cmd.extend([
        "--define", f"input={ifc_path.resolve()}",
        "--define", "execution_mode=ExecutionMode.TESTING",
        "--define", f"max_outcomes_per_rule={max_outcomes}",
        "--define", "purepythonparser=False",
        "-f", "outcome_embedding_json",
        "-o", json_path,
    ])

    try:
        proc = subprocess.run(
            cmd,
            cwd=str(rules_dir),
            capture_output=True,
            text=True,
            timeout=timeout_seconds,
        )
        with open(json_path, "r", encoding="utf-8") as f:
            content = f.read().strip()

        if not content:
            return {
                "file": rel,
                "status": "runner_error",
                "error": (proc.stderr or proc.stdout or f"behave exited with {proc.returncode}").strip()[:1000],
                "rules": [],
            }

        log = json.loads(content)
        rules: list[dict[str, Any]] = []
        for feature in log:
            feature_name = feature.get("name", "unknown")
            feature_tags = feature.get("tags", [])
            if "disabled" in feature_tags:
                continue
            feature_location = feature.get("location", "").split(":")[0].replace("\\", "/")

            outcomes: list[dict[str, Any]] = []
            errors: list[Any] = []
            for el in feature.get("elements", []):
                # protocol_errors only checks ifc-gherkin-rules' internal unit-test filename conventions;
                # only caught_exceptions represent real runtime errors during rule evaluation.
                errors.extend(decode_embedded(el, "caught_exceptions"))
                outcomes.extend(decode_embedded(el, "validation_outcomes"))

            # Determine feature status for this file using ifc-gherkin-rules severities:
            # ERROR -> fail, WARNING -> warning, EXECUTED -> pass, NOT_APPLICABLE -> not_applicable.
            # Runtime caught_exceptions are tracked separately so they don't obscure real validation findings.
            severities = {
                str(o.get("severity", "")).upper()
                for o in outcomes
            }
            if "ERROR" in severities:
                status = "fail"
            elif "WARNING" in severities:
                status = "warning"
            elif "EXECUTED" in severities or "PASSED" in severities:
                status = "pass"
            elif errors:
                status = "exception"
            else:
                status = "not_applicable"

            rules.append({
                "feature": feature_name,
                "location": feature_location,
                "status": status,
                "outcomes": outcomes,
                "errors": errors,
            })

        return {
            "file": rel,
            "status": "ok",
            "rules": rules,
        }
    except subprocess.TimeoutExpired:
        return {
            "file": rel,
            "status": "timeout",
            "error": f"Timed out after {timeout_seconds}s",
            "rules": [],
        }
    except Exception as exc:
        return {
            "file": rel,
            "status": "runner_error",
            "error": str(exc),
            "rules": [],
        }
    finally:
        if os.path.exists(json_path):
            try:
                os.unlink(json_path)
            except OSError:
                pass


# --- Validation Service API -------------------------------------------------------------------------

API_PAGE_SIZE = 500  # the largest page the API returns
API_CALL_TIMEOUT = 120  # seconds to wait for the answer to one call
API_PAUSE = 60  # seconds to leave the API alone after a failed call, unless it says how long (Retry-After)
API_ERRORS = (OSError, http.client.HTTPException)  # an error status, no connection or no complete answer
# The API gives the severity as it is stored, before the service applies its allowlist: the same as a local run.
API_SEVERITIES = {0: "NOT_APPLICABLE", 1: "EXECUTED", 2: "PASSED", 3: "WARNING", 4: "ERROR"}
# Validation Service task type -> rule type of this script (None: not a gherkin rule, only reported with --rule-type ALL)
API_TASK_TYPES = {
    "PREREQ": "CRITICAL",
    "NORMATIVE_IA": "IMPLEMENTER_AGREEMENT",
    "NORMATIVE_IP": "INFORMAL_PROPOSITION",
    "INDUSTRY": "INDUSTRY_PRACTICE",
    "SYNTAX": None,
    "HEADER_SYNTAX": None,
    "SCHEMA": None,
}


class ApiClient:
    """Every method makes its calls once: validate_with_api() decides when to try again after a failure."""

    def __init__(self, base_url: str, token: str):
        self.base_url = base_url.rstrip("/")
        self.token = token

    def request(self, path: str, data: bytes | None = None, content_type: str | None = None) -> Any:
        headers = {"Authorization": f"Token {self.token}", "Accept": "application/json"}
        if content_type:
            headers["Content-Type"] = content_type
        try:
            with urllib.request.urlopen(
                urllib.request.Request(self.base_url + path, data=data, headers=headers), timeout=API_CALL_TIMEOUT
            ) as response:
                return json.load(response)
        except urllib.error.HTTPError as exc:
            if exc.code in (401, 403):
                print(f"Error: the API refused the token (HTTP {exc.code})", file=sys.stderr)
                raise SystemExit(2)
            raise

    def get_all(self, resource: str, **params: str) -> list[dict[str, Any]]:
        rows: list[dict[str, Any]] = []
        while True:
            query = urllib.parse.urlencode({**params, "limit": API_PAGE_SIZE, "offset": len(rows)})
            page = self.request(f"/{resource}?{query}")
            rows.extend(page["results"])
            if not page["results"] or len(rows) >= page["metadata"]["result_set"]["total"]:
                return rows

    def submit(self, path: Path) -> str:
        boundary = uuid.uuid4().hex
        body = (
            f'--{boundary}\r\nContent-Disposition: form-data; name="file_name"\r\n\r\n{path.name}\r\n'
            f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{path.name}"\r\n'
            "Content-Type: application/octet-stream\r\n\r\n"
        ).encode() + path.read_bytes() + f"\r\n--{boundary}--\r\n".encode()
        return self.request("/validationrequest", body, f"multipart/form-data; boundary={boundary}")["public_id"]

    def fetch_finished(self, request_ids: Iterable[str]) -> list[dict[str, Any]]:
        """Return the requests that are finished, each with its model and its outcomes.

        A few calls for all requests together: the API also limits the number of GET requests per hour.
        """
        finished = {
            r["public_id"]: r
            for r in self.get_all("validationrequest", public_id=",".join(request_ids))
            if r["status"] in ("COMPLETED", "FAILED")
        }
        if finished:
            ids = ",".join(finished)
            models = {m["public_id"]: m for m in self.get_all("model", request_public_id=ids)}
            for request in finished.values():
                request["model"] = models.get(request["model_public_id"]) or {}
                request["outcomes"] = []
            tasks = {t["public_id"]: t for t in self.get_all("validationtask", request_public_id=ids)}
            for outcome in self.get_all("validationoutcome", request_public_id=ids):
                task = tasks[outcome["validation_task_public_id"]]
                finished[task["request_public_id"]]["outcomes"].append({**outcome, "task_type": task["type"]})
        return list(finished.values())


def pause_after(exc: Exception) -> int:
    """Seconds to leave the API alone after a failed call: as long as it asks for (it does with HTTP 429), else a minute."""
    asked = exc.headers.get("Retry-After") if isinstance(exc, urllib.error.HTTPError) else None
    return max(1, int(asked)) if asked and asked.isdigit() else API_PAUSE


def build_api_result(request: dict[str, Any], rel: str, rule_type: str) -> dict[str, Any]:
    """Turn a request from fetch_finished() into the same structure as validate_single_file()."""
    request_id = request["public_id"]
    if request["status"] == "FAILED":
        return {"file": rel, "status": "runner_error", "error": f"{request_id}: processing failed", "rules": []}
    if not request["outcomes"]:
        # the file type and virus check rejected the file: the service runs no other check then
        return {"file": rel, "status": "runner_error", "error": f"{request_id}: the service did not check the file", "rules": []}

    by_rule: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for row in request["outcomes"]:
        task_type = row["task_type"]
        if task_type not in API_TASK_TYPES or rule_type not in ("ALL", API_TASK_TYPES[task_type]):
            continue
        name = row["feature"] if API_TASK_TYPES[task_type] else f"IFC {task_type.lower().replace('_', ' ')}"
        by_rule[name].append({**row, "severity": API_SEVERITIES[row["severity_in_db"]]})

    header = request["model"].get("header_validation") or {}
    if rule_type == "ALL" and "validation_errors" in header:
        # the header policy has no outcomes: its findings are stored on the model, and only when that check has run
        fields = header["validation_errors"]
        by_rule["IFC header policy"] = [
            {"severity": "ERROR", "outcome_code": "", "expected": None, "observed": f"invalid: {', '.join(fields)}"}
            if fields else {"severity": "PASSED"}
        ]

    rules = []
    for name, outcomes in sorted(by_rule.items()):
        severities = {o["severity"] for o in outcomes}
        if "ERROR" in severities:
            status = "fail"
        elif "WARNING" in severities:
            status = "warning"
        elif severities & {"EXECUTED", "PASSED"}:
            status = "pass"
        else:
            status = "not_applicable"
        rules.append({"feature": name, "location": "", "status": status, "outcomes": outcomes, "errors": []})
    return {"file": rel, "status": "ok", "request": request_id, "rules": rules}


def validate_with_api(files: list[Path], args: argparse.Namespace) -> list[dict[str, Any]]:
    """Submit the files, with at most --max-pending in progress, and collect the results as they finish.

    The loop never waits inside a call to the API: next_submit and next_poll hold when it may upload or ask again.
    """
    api = ApiClient(args.api_url, os.environ["BSI_VALIDATION_API_TOKEN"])
    todo = deque(files)
    pending: dict[str, tuple[str, float]] = {}  # request id -> (relative path, time of upload)
    results: list[dict[str, Any]] = []
    next_submit = next_poll = 0.0

    def finish(result: dict[str, Any]) -> None:
        results.append(result)
        failing = sum(1 for r in result["rules"] if r["status"] == "fail")
        print(f"[{len(results)}/{len(files)}] {result['file']} -> status={result['status']}, failing_rules={failing}", flush=True)

    while todo or pending:
        now = time.monotonic()
        if todo and len(pending) < args.max_pending and now >= next_submit:
            path = todo.popleft()
            rel = path.relative_to(args.testcases_dir).as_posix()
            try:
                pending[api.submit(path)] = (rel, now)
            except API_ERRORS as exc:
                code = exc.code if isinstance(exc, urllib.error.HTTPError) else None  # None: no answer at all
                if code in (429, 502, 503):
                    # the upload limit is reached or the service is not running: nothing was stored, so the same file again
                    wait = pause_after(exc)
                    print(f"Upload not accepted yet ({exc}), next upload in {wait} s", flush=True)
                    todo.appendleft(path)
                    next_submit = now + wait
                else:
                    # not sent again: the API rejected the file, or the file may have arrived although the call failed
                    detail = exc.read().decode("utf-8", "replace") if code else ""
                    error = " ".join(f"upload failed: {exc} {detail}".split())[:300]
                    finish({"file": rel, "status": "runner_error", "error": error, "rules": []})
                    if code is None or code >= 500:
                        next_submit = now + API_PAUSE  # the API has a problem: no burst of failing uploads
            continue
        if pending and now >= next_poll:
            wait = args.poll_interval
            try:
                for request in api.fetch_finished(pending):
                    rel, _ = pending.pop(request["public_id"])
                    finish(build_api_result(request, rel, args.rule_type))
            except API_ERRORS as exc:
                wait = max(wait, pause_after(exc))
                print(f"Status check failed ({exc}), next check in {wait} s", flush=True)
            for request_id, (rel, since) in list(pending.items()):
                if now - since > args.timeout:
                    del pending[request_id]
                    finish({"file": rel, "status": "timeout", "error": f"{request_id}: no result after {args.timeout}s", "rules": []})
            next_poll = time.monotonic() + wait
        time.sleep(0.5)  # until an upload or a status check may be due
    return results


# ----------------------------------------------------------------------------------------------------


def index_fixture_locations(fixtures_dir: Path, repo_root: Path) -> dict[str, tuple[str, int]]:
    """Map model IDs (e.g. 'classification/wall_overrides_type_classification') to (rel_cs_path, line_no)."""
    index: dict[str, tuple[str, int]] = {}
    if not fixtures_dir.is_dir():
        return index

    pattern = re.compile(r'"([a-z]+/[a-z0-9_]+)"')
    for cs_file in sorted(fixtures_dir.glob("*.cs")):
        rel_cs = cs_file.resolve().relative_to(repo_root.resolve()).as_posix()
        for line_no, line in enumerate(cs_file.read_text(encoding="utf-8").splitlines(), start=1):
            for match in pattern.finditer(line):
                model_id = match.group(1)
                index.setdefault(model_id, (rel_cs, line_no))
    return index


def extract_model_id(rel_ifc_path: str) -> str:
    """Convert 'theme/stem[.variation].SCHEMA.ifc' -> 'theme/stem'."""
    parts = rel_ifc_path.split("/")
    if len(parts) < 2:
        return rel_ifc_path
    theme = parts[0]
    stem = parts[-1].split(".")[0]
    return f"{theme}/{stem}"


def build_markdown_report(
    results: list[dict[str, Any]],
    args: argparse.Namespace,
    fixture_index: dict[str, tuple[str, int]],
) -> str:
    lines: list[str] = []
    lines.append("# buildingSMART IFC Validation Report (`ifc-gherkin-rules`)")
    lines.append("")
    lines.append(f"- **Filter**: `{args.filter}`")
    lines.append(f"- **Schema**: `{args.schema}`")
    lines.append(f"- **Rule Type**: `{args.rule_type}`")
    lines.append(f"- **Files Checked**: **{len(results)}**")

    runner_errors = [r for r in results if r["status"] != "ok"]
    if runner_errors:
        lines.append(f"- **Runner Errors / Timeouts**: **{len(runner_errors)}**")
    lines.append("")

    by_rule: dict[str, dict[str, list[str]]] = defaultdict(
        lambda: {"pass": [], "fail": [], "warning": [], "exception": [], "not_applicable": []}
    )
    rule_locations: dict[str, str] = {}
    sample_messages: dict[str, str] = {}

    for res in results:
        rel = res["file"]
        for rule in res.get("rules", []):
            fname = rule["feature"]
            st = rule["status"]
            by_rule[fname][st].append(rel)
            if rule.get("location") and fname not in rule_locations:
                rule_locations[fname] = rule["location"]
            if st in ("fail", "warning") and fname not in sample_messages:
                matching = [o for o in rule["outcomes"] if str(o.get("severity", "")).upper() in ("ERROR", "WARNING")]
                if matching:
                    o = matching[0]
                    code = o.get("outcome_code", "")
                    exp = o.get("expected")
                    obs = o.get("observed")
                    # schema and syntax messages from the API span several lines, which would end the table row
                    message = " ".join(f"{code}: expected={exp}, observed={obs}".split())
                    sample_messages[fname] = message[:180].replace("|", "/")

    def format_rule_link(name: str) -> str:
        loc = rule_locations.get(name, "")
        if loc:
            url = f"https://github.com/buildingSMART/ifc-gherkin-rules/blob/main/{loc}"
            return f'<a href="{url}" target="_blank" rel="noopener noreferrer"><code>{html.escape(name)}</code></a>'
        return f"`{name}`"

    gh_server = os.environ.get("GITHUB_SERVER_URL", "https://github.com").rstrip("/")
    gh_repo = os.environ.get("GITHUB_REPOSITORY", "")
    gh_ref = os.environ.get("GITHUB_REF_NAME") or os.environ.get("GITHUB_SHA") or ""
    repo_blob_base = f"{gh_server}/{gh_repo}/blob/{gh_ref}" if (gh_repo and gh_ref) else ""

    def format_model_link(rel_ifc: str) -> str:
        if repo_blob_base:
            model_id = extract_model_id(rel_ifc)
            loc = fixture_index.get(model_id)
            if loc:
                rel_cs, line_no = loc
                url = f"{repo_blob_base}/{rel_cs}#L{line_no}"
                return f'<a href="{url}" target="_blank" rel="noopener noreferrer"><code>{html.escape(rel_ifc)}</code></a>'
        return f"`{rel_ifc}`"

    failing_rules = [(n, s) for n, s in sorted(by_rule.items()) if s["fail"]]
    warning_rules = [(n, s) for n, s in sorted(by_rule.items()) if not s["fail"] and s["warning"]]
    passing_rules = [(n, s) for n, s in sorted(by_rule.items()) if not s["fail"] and not s["warning"] and s["pass"]]
    exception_rules = [(n, s) for n, s in sorted(by_rule.items()) if not s["fail"] and not s["warning"] and not s["pass"] and s["exception"]]

    lines.append(
        f"## Summary: {len(failing_rules)} failing rules, {len(warning_rules)} warning rules, "
        f"{len(passing_rules)} passing rules"
        + (f", {len(exception_rules)} rule runner exceptions" if exception_rules else "")
    )
    lines.append("")

    if failing_rules:
        lines.append("### Failing Rules (`ERROR`)")
        lines.append("")
        lines.append("| Rule | Fail | Pass | N/A | Sample Detail | Sample Models (up to 3) |")
        lines.append("| --- | ---: | ---: | ---: | --- | --- |")
        for name, stats in sorted(failing_rules, key=lambda x: -len(x[1]["fail"])):
            affected = stats["fail"]
            sample = ", ".join(format_model_link(m) for m in affected[:3])
            if len(affected) > 3:
                sample += f" *(+{len(affected) - 3} more)*"
            detail = sample_messages.get(name, "")
            lines.append(
                f"| {format_rule_link(name)} | {len(stats['fail'])} | {len(stats['pass'])} | {len(stats['not_applicable'])} | {detail} | {sample} |"
            )
        lines.append("")

    if warning_rules:
        lines.append("### Warning Rules (`WARNING`)")
        lines.append("")
        lines.append("| Rule | Warning | Pass | N/A | Sample Detail | Sample Models (up to 3) |")
        lines.append("| --- | ---: | ---: | ---: | --- | --- |")
        for name, stats in warning_rules:
            sample = ", ".join(format_model_link(m) for m in stats["warning"][:3])
            if len(stats["warning"]) > 3:
                sample += f" *(+{len(stats['warning']) - 3} more)*"
            detail = sample_messages.get(name, "")
            lines.append(
                f"| {format_rule_link(name)} | {len(stats['warning'])} | {len(stats['pass'])} | {len(stats['not_applicable'])} | {detail} | {sample} |"
            )
        lines.append("")

    if passing_rules:
        lines.append("### Passing Rules (`EXECUTED`)")
        lines.append("")
        for name, stats in passing_rules:
            lines.append(f"- {format_rule_link(name)} ({len(stats['pass'])} passed, {len(stats['not_applicable'])} N/A)")
        lines.append("")

    if exception_rules:
        lines.append(f"<details><summary>Rule runner exceptions ({len(exception_rules)} rules)</summary>")
        lines.append("")
        for name, stats in exception_rules:
            lines.append(f"- {format_rule_link(name)} ({len(stats['exception'])} file(s))")
        lines.append("")
        lines.append("</details>")
        lines.append("")

    if runner_errors:
        lines.append("### Runner Errors / Timeouts")
        lines.append("")
        for r in runner_errors[:20]:
            lines.append(f"- `{r['file']}` ({r['status']}): `{r.get('error', '')}`")
        lines.append("")

    return "\n".join(lines) + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description="Validate generated IFC models using buildingSMART ifc-gherkin-rules.")
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--rules-dir", type=Path, help="Path to cloned buildingSMART/ifc-gherkin-rules repo")
    source.add_argument("--api", action="store_true", help="Use the Validation Service API (token in BSI_VALIDATION_API_TOKEN)")
    parser.add_argument("--api-url", default="https://dev.validate.buildingsmart.org/api/v1", help="API: base URL")
    parser.add_argument("--max-pending", type=int, default=10, help="API: maximum number of files in progress at the same time (1-100)")
    parser.add_argument("--poll-interval", type=int, default=30, help="API: seconds between status checks")
    parser.add_argument(
        "--testcases-dir",
        type=Path,
        default=Path("Documentation/ImplementersDocumentation/TestCases"),
        help="Path to TestCases directory",
    )
    parser.add_argument("--filter", default="*", help="Glob filter on relative .ifc path (e.g. 'classification/*')")
    parser.add_argument("--schema", default="ALL", choices=["ALL", "IFC2X3", "IFC4", "IFC4X3_ADD2"])
    parser.add_argument("--rule-type", default="ALL", choices=list(RULE_TYPE_TAGS.keys()))
    parser.add_argument("--max-outcomes", type=int, default=5, help="Local: outcomes kept per rule (the API keeps up to 10)")
    parser.add_argument("--workers", type=int, default=min(4, os.cpu_count() or 2), help="Local: files validated at the same time")
    parser.add_argument("--timeout", type=int, default=None, help="Per-file timeout in seconds (default: 120; with --api 3600 from the upload)")
    parser.add_argument("--limit", type=int, default=0, help="Optional cap on number of files to validate (0 = all)")
    parser.add_argument("--output-md", type=Path, default=None)
    parser.add_argument("--output-json", type=Path, default=None)
    args = parser.parse_args()

    if args.timeout is None:
        args.timeout = 3600 if args.api else 120
    if args.api and not os.environ.get("BSI_VALIDATION_API_TOKEN"):
        print("Error: BSI_VALIDATION_API_TOKEN is not set", file=sys.stderr)
        return 2
    if args.api and not 1 <= args.max_pending <= 100:
        # the ids of all files in progress go into the URL of one status check: about 300 fit
        print("Error: --max-pending must be between 1 and 100", file=sys.stderr)
        return 2
    if not args.api and not args.rules_dir.is_dir():
        print(f"Error: rules-dir not found: {args.rules_dir}", file=sys.stderr)
        return 2

    all_ifcs = sorted(args.testcases_dir.rglob("*.ifc"))
    matched: list[Path] = []
    for p in all_ifcs:
        rel = p.relative_to(args.testcases_dir).as_posix()
        if args.filter != "*" and not fnmatch.fnmatch(rel, args.filter):
            continue
        if args.schema != "ALL" and not rel.endswith(f".{args.schema}.ifc"):
            continue
        matched.append(p)

    if args.limit > 0:
        matched = matched[: args.limit]

    if args.api:
        engine = f"the Validation Service API at {args.api_url} (rule_type={args.rule_type})"
    else:
        engine = f"ifc-gherkin-rules (rule_type={args.rule_type}, workers={args.workers})"
    print(f"Validating {len(matched)} IFC file(s) with {engine}...")
    if not matched:
        print("No matching IFC files found.")
        return 0

    results: list[dict[str, Any]] = []
    if args.api:
        results = validate_with_api(matched, args)
    else:
        with concurrent.futures.ThreadPoolExecutor(max_workers=args.workers) as pool:
            futures = {
                pool.submit(
                    validate_single_file,
                    p,
                    args.testcases_dir,
                    args.rules_dir,
                    args.rule_type,
                    args.max_outcomes,
                    args.timeout,
                ): p
                for p in matched
            }
            completed = 0
            for fut in concurrent.futures.as_completed(futures):
                completed += 1
                res = fut.result()
                results.append(res)
                fail_cnt = sum(1 for r in res.get("rules", []) if r["status"] in ("fail", "error"))
                print(f"[{completed}/{len(matched)}] {res['file']} -> status={res['status']}, failing_rules={fail_cnt}")

    results.sort(key=lambda r: r["file"])
    repo_root = Path.cwd()
    fixture_index = index_fixture_locations(repo_root / "RepositoryAutomation" / "IfcGenerator" / "Fixtures", repo_root)
    md = build_markdown_report(results, args, fixture_index)

    if args.output_md:
        args.output_md.parent.mkdir(parents=True, exist_ok=True)
        args.output_md.write_text(md, encoding="utf-8")
        print(f"Markdown report written to {args.output_md}")
    else:
        print("\n" + md)

    if args.output_json:
        args.output_json.parent.mkdir(parents=True, exist_ok=True)
        args.output_json.write_text(json.dumps(results, indent=2), encoding="utf-8")
        print(f"JSON report written to {args.output_json}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())

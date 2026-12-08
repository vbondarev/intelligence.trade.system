#!/usr/bin/env python3
"""Проверяет zero-permission границу PR-head validation workflow."""

from __future__ import annotations

from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
import os
import re
import shutil
import subprocess
import tempfile
import textwrap
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.parse import parse_qs, urlsplit


WORKFLOW_PATH = (
    Path(__file__).resolve().parent.parent / "workflows" / "build.yml"
)
PR_VALIDATION_JOB = re.compile(
    r"(?ms)^  pr-workflow-validation:\n(?P<job>.*?)(?=^  [A-Za-z0-9_-]+:\n|\Z)"
)


class PullRequestWorkflowSecurityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.workflow = WORKFLOW_PATH.read_text(encoding="utf-8")
        match = PR_VALIDATION_JOB.search(cls.workflow)
        if match is None:
            raise AssertionError("В build.yml отсутствует pr-workflow-validation job.")
        cls.job = match.group("job")

    def _fetch_step_script(self) -> str:
        step_match = re.search(
            r"(?ms)^      - name: Fetch the public pull request head without credentials\n"
            r"(?P<step>.*?)(?=^      - name:|\Z)",
            self.job,
        )
        self.assertIsNotNone(step_match)
        run_match = re.search(
            r"(?ms)^        run: \|\n(?P<script>.*)\Z",
            step_match.group("step"),
        )
        self.assertIsNotNone(run_match)
        return textwrap.dedent(run_match.group("script"))

    @staticmethod
    def _credential_patterns() -> tuple[str, ...]:
        return (
            r"actions/checkout",
            r"\bgithub\s*(?:\.\s*token|\[\s*['\"]token['\"]\s*\])",
            r"\b(?:GITHUB_TOKEN|GH_TOKEN)\b",
            r"\bAuthorization\s*:",
            r"\bsecrets\s*(?:\.|\[\s*['\"][^'\"]+['\"]\s*\])",
        )

    @staticmethod
    def _candidate_execution_pattern() -> re.Pattern[str]:
        return re.compile(
            r"(?im)(?:^|[;&|]\s*|\bthen\s+|\bdo\s+|-\s*run\s*:\s*|\brun\s*:\s*)\s*"
            r"(?:(?:python(?:[0-9]+(?:\.[0-9]+)*)?|bash|sh)\s+"
            r"(?:-[^\s]+\s+)*|(?:source|\.)\s+)?(?:\.?/)?\.github/scripts/\S+"
            r"|(?:^|[;&|]\s*|\bthen\s+|\bdo\s+|-\s*run\s*:\s*|\brun\s*:\s*)\s*"
            r"(?:python(?:[0-9]+(?:\.[0-9]+)*)?|bash|sh)\s+"
            r"(?:-[^\s]+\s+)*[^\s]+\.(?:py|sh|bash)"
            r"(?:\s|[;&|]|$)"
        )

    def test_pr_head_job_has_no_token_permissions_or_checkout_action(self) -> None:
        self.assertRegex(self.job, r"(?m)^\s+permissions: \{\}\s*$")
        for pattern in self._credential_patterns():
            with self.subTest(forbidden_pattern=pattern):
                self.assertNotRegex(self.job, re.compile(pattern, re.IGNORECASE))

    def test_token_scan_covers_dot_and_bracket_expressions(self) -> None:
        token_pattern = re.compile(self._credential_patterns()[1], re.IGNORECASE)
        environment_token_pattern = re.compile(
            self._credential_patterns()[2],
            re.IGNORECASE,
        )
        authorization_pattern = re.compile(
            self._credential_patterns()[3],
            re.IGNORECASE,
        )
        secret_pattern = re.compile(self._credential_patterns()[4], re.IGNORECASE)
        for expression in ("github.token", "github['token']", 'github["token"]'):
            with self.subTest(expression=expression):
                self.assertRegex(expression, token_pattern)
        for expression in ("GITHUB_TOKEN", "GH_TOKEN"):
            with self.subTest(expression=expression):
                self.assertRegex(expression, environment_token_pattern)
        self.assertRegex("Authorization: Bearer", authorization_pattern)
        for expression in (
            "secrets.X",
            "secrets['X']",
            'secrets["X"]',
        ):
            with self.subTest(expression=expression):
                self.assertRegex(expression, secret_pattern)

    def test_public_fetch_disables_credentials(self) -> None:
        self.assertIn("GIT_TERMINAL_PROMPT: 0", self.job)
        self.assertIn("GIT_CONFIG_NOSYSTEM: 1", self.job)
        self.assertIn("GIT_CONFIG_GLOBAL: /dev/null", self.job)
        self.assertIn(
            "git -c credential.helper= -c http.extraheader= fetch",
            self.job,
        )
        self.assertIn(
            '"https://github.com/${GITHUB_REPOSITORY}.git"',
            self.job,
        )
        self.assertIn('"refs/pull/${PR_NUMBER}/head"', self.job)

    def _sha_helper_source(self) -> str:
        match = re.search(
            r"(?ms)^          verify_expected_head\(\) \{\n.*?^          \}\n",
            self.job,
        )
        self.assertIsNotNone(match)
        return textwrap.dedent(match.group(0))

    def _find_bash(self) -> str:
        bash_candidates = [shutil.which("bash")]
        if os.name == "nt":
            for program_files in (
                os.environ.get("ProgramFiles"),
                os.environ.get("ProgramFiles(x86)"),
            ):
                if program_files:
                    bash_candidates.append(
                        str(Path(program_files) / "Git" / "bin" / "bash.exe")
                    )
        bash = None
        for candidate in dict.fromkeys(value for value in bash_candidates if value):
            try:
                probe = subprocess.run(
                    [candidate, "-c", "exit 0"],
                    capture_output=True,
                    text=True,
                    check=False,
                    timeout=5,
                )
            except (OSError, subprocess.TimeoutExpired):
                continue
            if probe.returncode == 0:
                bash = candidate
                break
        if bash is None:
            self.skipTest("Для исполнения регрессионных тестов требуется bash.")
        return bash

    def _run_sha_helper_fixture(
        self,
        fetched_sha: str,
        expected_sha: str,
    ) -> tuple[subprocess.CompletedProcess[str], bool, bool]:
        bash = self._find_bash()
        helper = self._sha_helper_source()
        with tempfile.TemporaryDirectory() as temp_directory:
            sentinel = Path(temp_directory) / "candidate-validation-ran"
            checkout_sentinel = Path(temp_directory) / "candidate-checkout-ran"
            script = (
                f"{helper}\n"
                'git() { if [[ "$1" == "checkout" ]]; then '
                'printf "checkout ran" > candidate-checkout-ran; fi; }\n'
                'verify_expected_head "$FETCHED_SHA" "$EXPECTED_SHA"\n'
                'git checkout --detach "$EXPECTED_SHA"\n'
                'printf "candidate validation ran" > candidate-validation-ran\n'
            )
            environment = {
                **os.environ,
                "FETCHED_SHA": fetched_sha,
                "EXPECTED_SHA": expected_sha,
            }
            result = subprocess.run(
                [bash, "-c", script],
                env=environment,
                cwd=temp_directory,
                capture_output=True,
                text=True,
                check=False,
            )
            return result, checkout_sentinel.exists(), sentinel.exists()

    def test_fetched_head_must_match_event_sha_before_validation(self) -> None:
        sha_check = 'verify_expected_head "$fetched_sha" "$EXPECTED_HEAD_SHA"'
        checkout = 'git checkout --detach "$EXPECTED_HEAD_SHA"'
        self.assertIn(sha_check, self.job)
        self.assertIn(checkout, self.job)
        self.assertNotIn("continue-on-error:", self.job)
        script = self._fetch_step_script()
        self.assertLess(script.index(sha_check), script.index(checkout))
        self.assertLess(
            self.job.index(checkout),
            self.job.index("python3 .github/scripts/test-check-pr-approved-plan.py"),
        )

    def test_sha_mismatch_exits_without_set_e_before_checkout_or_validation(self) -> None:
        result, checkout_ran, candidate_validation_ran = self._run_sha_helper_fixture(
            "a" * 40,
            "b" * 40,
        )

        self.assertNotEqual(0, result.returncode)
        self.assertFalse(checkout_ran)
        self.assertFalse(candidate_validation_ran)

    def test_sha_match_allows_candidate_validation(self) -> None:
        sha = "a" * 40
        result, checkout_ran, candidate_validation_ran = self._run_sha_helper_fixture(
            sha,
            sha,
        )

        self.assertEqual(0, result.returncode, result.stderr)
        self.assertTrue(checkout_ran)
        self.assertTrue(candidate_validation_ran)

    def test_candidate_code_cannot_run_before_exact_sha_gate(self) -> None:
        sha_check = 'verify_expected_head "$fetched_sha" "$EXPECTED_HEAD_SHA"'
        self.assertIn(sha_check, self.job)
        pre_sha_region = self.job.split(sha_check, maxsplit=1)[0]
        self.assertNotRegex(pre_sha_region, re.compile(r"\bgit\s+checkout\b", re.IGNORECASE))
        self.assertNotRegex(
            pre_sha_region,
            re.compile(r"(?im)^\s*uses:\s*\./"),
        )
        self.assertNotRegex(
            pre_sha_region,
            self._candidate_execution_pattern(),
        )

    def test_candidate_script_scan_covers_common_interpreters_and_paths(self) -> None:
        pattern = self._candidate_execution_pattern()
        for candidate_command in (
            "python3 .github/scripts/check-pr-approved-plan.py",
            "python candidate.py",
            "bash candidate.sh",
            "sh candidate.bash",
            "if true; then python3 .github/scripts/candidate.py; fi",
            "- run: python3 .github/scripts/candidate.py",
        ):
            with self.subTest(candidate_command=candidate_command):
                self.assertRegex(candidate_command, pattern)

    def test_pull_request_target_is_not_used(self) -> None:
        self.assertNotIn("pull_request_target:", self.workflow)

    def test_trusted_plan_freshness_test_is_not_called(self) -> None:
        self.assertNotIn("test-trusted-plan-freshness.py", self.workflow)

    def test_trusted_plan_freshness_workflow_is_removed(self) -> None:
        freshness_workflow = WORKFLOW_PATH.with_name("trusted-plan-freshness.yml")
        self.assertFalse(freshness_workflow.exists())

    def test_pr_body_edits_trigger_a_new_build_workflow_run(self) -> None:
        pull_request_events = re.search(
            r"(?ms)^  pull_request:\n(?P<events>.*?)(?=^  [A-Za-z0-9_-]+:\s*$|\Z)",
            self.workflow,
        )
        self.assertIsNotNone(pull_request_events)
        self.assertRegex(
            pull_request_events.group("events"),
            r"(?m)^\s+types:.*\bedited\b",
        )

    def test_checkout_credentials_are_not_persisted(self) -> None:
        checkout_steps = re.findall(
            r"(?ms)^      - name:.*?\n        uses: actions/checkout@.*?(?=^      - name:|\Z)",
            self.workflow,
        )
        self.assertGreater(len(checkout_steps), 0)
        for step in checkout_steps:
            with self.subTest(step=step.splitlines()[0]):
                self.assertIn("persist-credentials: false", step)

    def test_untrusted_ci_workflow_only_grants_content_read_globally(self) -> None:
        match = re.search(
            r"(?ms)^permissions:\n(?P<permissions>.*?)(?=^jobs:)",
            self.workflow,
        )
        self.assertIsNotNone(match)
        permissions = match.group("permissions")
        self.assertRegex(permissions, r"(?m)^\s+contents: read\s*$")
        self.assertNotRegex(permissions, r"(?m)^\s+(?:issues|pull-requests):")

    def test_prior_attempt_lookup_is_read_only_and_has_no_checkout(self) -> None:
        lookup = self.workflow.split("\n  pr-ci-reuse:\n")[1].split("\n  docs-validation:\n")[0]
        self.assertRegex(lookup, r"\n    permissions:\n      actions: read\n    outputs:")
        self.assertNotIn("uses:", lookup)
        self.assertNotIn(".github/scripts/", lookup)

    def test_lookup_skip_cannot_suppress_normal_route(self) -> None:
        self.assertIn("needs: [classify-changes, pr-ci-reuse]", self.workflow)
        for name in ("docs-validation", "backend", "frontend", "docker-build-pr", "docker-build"):
            with self.subTest(job=name):
                job = re.search(rf"(?ms)^  {name}:\n(.*?)(?=^  [\w-]+:\n|\Z)", self.workflow)[1]
                if name == "frontend":
                    self.assertIn("if: *run_full_checks", job)
                else:
                    self.assertIn("!cancelled()", job)
                    self.assertIn("needs['classify-changes'].result == 'success'", job)
                if name in {"docs-validation", "backend"}:
                    self.assertIn("needs['pr-ci-reuse'].result == 'success'", job)
                    self.assertIn("outputs.source_attempt != ''", job)
                elif name in {"docker-build-pr", "docker-build"}:
                    self.assertIn("needs.frontend.result == 'success'", job)
                    self.assertNotIn("pr-ci-reuse", job)
        self.assertIn("needs.backend.result == 'success'", self.workflow)
        self.assertIn("- name: Reject cancelled CI\n        if: cancelled()\n        run: exit 1", self.workflow)

    def _run_inline_python(self, step, env, event=None, open_url=None):
        marker = f"      - name: {step}\n"
        block = self.workflow.split(marker, 1)[1]
        payload = block.split("          python3 - <<'PY'\n", 1)[1].split("          PY\n", 1)[0]
        with tempfile.TemporaryDirectory() as temp:
            event_path = Path(temp) / "event.json"
            output_path = Path(temp) / "output"
            event_path.write_text(json.dumps(event), encoding="utf-8")
            env = {"GITHUB_EVENT_PATH": str(event_path), "GITHUB_OUTPUT": str(output_path), **env}
            with patch.dict(os.environ, env), patch("urllib.request.urlopen", side_effect=open_url):
                exec(compile(textwrap.dedent(payload), step, "exec"), {})
            return output_path.read_text(encoding="utf-8") if output_path.exists() else ""

    @staticmethod
    def _pr_fixture():
        return {
            "number": 243, "state": "open", "body": "описание",
            "head": {"sha": "a" * 40},
            "base": {"ref": "develop", "sha": "b" * 40, "repo": {"id": 100}},
            "merge_commit_sha": "c" * 40,
        }

    @staticmethod
    def _api_json(payload):
        response = BytesIO(json.dumps(payload).encode("utf-8"))
        response.headers = {}
        return response

    def test_snapshot_only_accepts_description_edits(self) -> None:
        env = {"GITHUB_REF": "refs/pull/243/merge", "GITHUB_SHA": "c" * 40, "CI_PATH": "full"}
        body_change = {"body": {"from": None}}
        for action, changes, eligible in (
            ("edited", body_change, True),
            ("edited", {"body": {"from": "описание"}}, False),
            ("edited", {"title": {"from": "old"}}, False),
            ("edited", {"base": {"ref": {"from": "other"}}, **body_change}, False),
            ("edited", {"body": {}}, False),
            ("synchronize", body_change, False),
        ):
            with self.subTest(action=action, changes=changes):
                event = {"action": action, "changes": changes, "repository": {"id": 100},
                         "pull_request": self._pr_fixture()}
                result = self._run_inline_python("Identify the pull request snapshot", env, event)
                self.assertIn(f"eligible={str(eligible).lower()}", result)
                self.assertRegex(result, r"digest=[0-9a-f]{64}")

    def test_lookup_requires_real_successful_jobs_from_one_identical_attempt(self) -> None:
        snapshot, head = "d" * 64, "a" * 40
        run = {"id": 50, "path": ".github/workflows/build.yml", "run_number": 5,
               "event": "pull_request", "head_sha": head, "run_attempt": 2,
               "status": "completed", "conclusion": "success"}
        names = ("classify-changes", "agent-assets-validation", "ci-gate",
                 "Backend · Build, Tests & Coverage", "Frontend · Build & Checks",
                 "Full stack · Containers & E2E (PR)")
        env = {"GITHUB_REPOSITORY": "owner/repo", "GITHUB_RUN_NUMBER": "10", "SNAPSHOT": snapshot,
               "PR_HEAD": head, "CI_PATH": "full", "GH_TOKEN": "fixture"}
        for variant in ("exact", "mixed-history", "other-head", "other-target", "mixed-attempt", "skipped",
                        "duplicate", "in-progress", "failed", "cancelled", "missing", "api-error"):
            with self.subTest(variant=variant):
                candidate = dict(run)
                marker = "e" * 64 if variant == "other-target" else snapshot
                jobs = [{"name": name, "run_id": 50, "run_attempt": 2, "head_sha": head,
                         "status": "completed", "conclusion": "success", "steps": []} for name in names]
                jobs[0]["steps"] = [{"name": f"PR snapshot v1 {marker}", "conclusion": "success"}]
                if variant == "mixed-attempt":
                    jobs[-1]["run_attempt"] = 1
                elif variant == "skipped":
                    jobs[-1]["conclusion"] = "skipped"
                elif variant == "duplicate":
                    jobs.append(dict(jobs[-1]))
                elif variant == "other-head":
                    candidate["head_sha"] = "e" * 40
                elif variant == "in-progress":
                    candidate.update(status="in_progress", conclusion=None)
                elif variant in {"failed", "cancelled"}:
                    candidate["conclusion"] = "failure" if variant == "failed" else "cancelled"

                def api(request, **kwargs):
                    url = urlsplit(request.full_url)
                    if variant == "api-error":
                        raise TimeoutError
                    if url.path.endswith("/workflows/build.yml/runs"):
                        self.assertEqual(["pull_request"], parse_qs(url.query)["event"])
                        self.assertNotIn("status", parse_qs(url.query))
                        candidates = [] if variant == "missing" else [candidate]
                        if variant == "mixed-history":
                            candidates = [
                                dict(run, id=51, run_number=8, status="in_progress", conclusion=None),
                                dict(run, id=52, run_number=7, conclusion="failure"),
                                *candidates,
                            ]
                        return self._api_json({"workflow_runs": candidates})
                    self.assertTrue(url.path.endswith("/runs/50/attempts/2/jobs"))
                    return self._api_json({"jobs": jobs})

                result = self._run_inline_python("Find a completed CI attempt for this snapshot", env,
                                                 open_url=api)
                self.assertEqual(variant in {"exact", "mixed-history"}, "source_run=50" in result)
                if variant in {"exact", "mixed-history"}:
                    self.assertIn("source_attempt=2", result)

    def test_final_gate_rejects_stale_description_and_changed_snapshot(self) -> None:
        event = {"pull_request": self._pr_fixture()}
        env = {"GITHUB_REPOSITORY": "owner/repo", "GITHUB_SHA": "c" * 40,
               "BODY_DIGEST": sha256("описание".encode("utf-8")).hexdigest()}
        step = "Check that validated pull request metadata is current"
        for field, value, error in (
            ("body", "другой текст", "description fingerprint mismatch"),
            ("merge_commit_sha", None, "snapshot changed or is unavailable"),
            ("head", {"sha": "d" * 40}, "snapshot changed or is unavailable"),
        ):
            with self.subTest(field=field):
                current = self._pr_fixture()
                current[field] = value
                with self.assertRaisesRegex(SystemExit, error):
                    self._run_inline_python(step, env, event, lambda *_a, **_kw: self._api_json(current))
        self._run_inline_python(step, env, event, lambda *_a, **_kw: self._api_json(self._pr_fixture()))


    def test_post_merge_lookup_wiring_is_isolated(self) -> None:
        lookup = self.workflow.split("\n  post-merge-e2e-reuse:\n")[1].split("\n  docs-validation:\n")[0]
        self.assertIn("needs: classify-changes", lookup)
        self.assertIn("github.event_name == 'push'", lookup)
        self.assertRegex(lookup, r"\n    permissions:\n      contents: read\n      pull-requests: read\n      actions: read\n    outputs:")
        self.assertNotIn("uses:", lookup)
        push = self.workflow.split("\n  docker-build:\n")[1].split("\n  docker-build-pr:\n")[0]
        pr = self.workflow.split("\n  docker-build-pr:\n")[1].split("\n  ci-gate:\n")[0]
        backend = self.workflow.split("\n  backend:\n")[1].split("\n  frontend:\n")[0]
        frontend = self.workflow.split("\n  frontend:\n")[1].split("\n  docker-build:\n")[0]
        for name, job in (("backend", backend), ("frontend", frontend)):
            self.assertIn("needs: [classify-changes, pr-ci-reuse, post-merge-e2e-reuse]", job)
            self.assertIn(f"PR {name} tree v1 ${{{{ steps.pr-checkout-tree.outputs.identity }}}}", job)
        self.assertIn("if: github.event_name == 'pull_request'", backend)
        self.assertIn("- *identify_pr_tree", frontend)
        backend_rule = backend.split("!(github.event_name == 'push' &&", 1)[1].split("\n\n", 1)[0]
        push_rule = push.split("!(needs['post-merge-e2e-reuse']", 1)[1].split("\n\n", 1)[0]
        self.assertEqual(" ".join(backend_rule.split()), " ".join(
            ("needs['post-merge-e2e-reuse']" + push_rule.removesuffix("))")).split()
        ))
        self.assertIn("outputs.proof_version == '1'", backend_rule)
        self.assertIn("      - post-merge-e2e-reuse\n", push)
        self.assertIn("github.event_name == 'workflow_dispatch' ||", push)
        self.assertIn("needs.backend.result == 'success' && needs.frontend.result == 'success'", push)
        self.assertNotIn("      - backend\n", pr)
        self.assertNotIn("post-merge-e2e-reuse", pr)
        self.assertIn("PR E2E tree v1 ${{ steps.pr-e2e-tree.outputs.identity }}", push)

    def _lookup_fixture(self, variant="match", failed_endpoint=None):
        before, after, head, checkout, tree = (ch * 40 for ch in "abcde")
        ref = "refs/heads/develop"
        event = {
            "before": before, "after": after, "ref": ref, "created": False, "deleted": False,
            "forced": False, "repository": {"id": 100, "full_name": "owner/repo"},
        }
        env = {
            "GITHUB_REPOSITORY": "owner/repo", "GITHUB_REPOSITORY_ID": "100", "GITHUB_RUN_ID": "900",
            "GITHUB_EVENT_NAME": "push", "GITHUB_REF": ref, "GITHUB_SHA": after, "GH_TOKEN": "fixture",
            "PROTECTED_BRANCH": "develop", "PROTECTED_RULESET_ID": "19",
            "PROTECTED_RULESET_UPDATED_AT": "2026-10-20T18:38:25.072Z",
        }
        current = {
            "id": 900, "event": "push", "head_sha": after, "head_branch": "develop", "run_number": 12,
            "workflow_id": 16, "repository": {"id": 100},
            "path": ".github/workflows/build.yml", "created_at": "2026-10-20T18:42:00Z",
        }
        ruleset = {
            "id": 19, "target": "branch", "enforcement": "active", "updated_at": "2026-10-20T21:38:25.072+03:00",
            "conditions": {"ref_name": {"include": [ref], "exclude": []}},
        }
        rules = [{"type": name, "ruleset_id": 19} for name in ("deletion", "non_fast_forward")]
        activity = {
            "id": 321, "ref": ref, "before": before, "after": after,
            "activity_type": "pr_merge", "timestamp": "2026-10-20T18:41:00Z",
        }
        pr = {
            "number": 30, "state": "closed", "merged": True, "merged_at": activity["timestamp"],
            "merge_commit_sha": after, "base": {"ref": "develop", "repo": {"id": 100}}, "head": {"sha": head},
        }
        run = {
            "id": 800, "event": "pull_request", "head_sha": head, "run_number": 11, "run_attempt": 2,
            "workflow_id": 16, "repository": {"id": 100}, "path": ".github/workflows/build.yml",
        }
        other_checkout = "1" * 40
        evidence_target = next((field for field in ("backend", "frontend", "E2E") if variant.endswith(f":{field}")), None)
        scenario = variant.split(":", 1)[0]
        calls = []
        nonces = []

        if variant in ("created", "deleted", "forced"):
            event[variant] = True
        elif variant == "unsupported":
            event["ref"] = env["GITHUB_REF"] = "refs/heads/main"
        elif variant == "changed-revision":
            ruleset["updated_at"] = "2026-10-20T18:38:26Z"
        elif variant == "visible-bypass":
            ruleset["bypass_actors"] = [{"actor_id": 5}]
        elif variant == "disabled":
            ruleset["enforcement"] = "disabled"
        elif variant == "missing-rule":
            rules.pop()
        elif variant in ("direct-push", "api-push"):
            activity["activity_type"] = "push"
        elif variant == "later-activity":
            activity["timestamp"] = "2026-10-20T18:42:01Z"
        elif variant == "stale-activity":
            activity["timestamp"] = "2026-10-20T18:39:59Z"
        elif variant == "revision-second":
            current["created_at"] = "2026-10-20T18:39:00Z"
            activity["timestamp"] = "2026-10-20T18:38:25.099Z"
        elif variant == "missing-pr":
            pr["base"]["ref"] = "main"
        elif variant == "foreign-run":
            run["repository"]["id"] = 101

        def api(request, **kwargs):
            url = urlsplit(request.full_url)
            path = re.sub(r"^/(repos/owner/repo|repositories/100)/", "", url.path)
            query = parse_qs(url.query)
            if path.startswith("rulesets/") or path.startswith("rules/branches/"):
                self.assertIn("no-cache", request.get_header("Cache-control"))
                nonce = query["proof_nonce"][0]
                self.assertNotIn(nonce, nonces)
                nonces.append(nonce)
            pages = None
            if path == "actions/runs/900":
                endpoint, payload = "current-run", current
            elif path == "rulesets/19":
                endpoint, payload = "ruleset", ruleset
                if variant == "rules-changed-after-lookup" and endpoint in calls:
                    payload = dict(ruleset, updated_at="2026-10-20T18:42:03Z")
            elif path == "rules/branches/develop":
                endpoint, payload = "branch-rules", rules
            elif path == "activity":
                endpoint = "activity"
                self.assertEqual(query.get("direction"), ["desc"])
                self.assertEqual(query.get("ref"), [ref])
                self.assertNotIn("activity_type", query)
                payload = [] if variant == "missing-activity" else [activity]
                if variant in ("duplicate-page", "cursor-page", "bad-page"):
                    if "after" in query:
                        payload = [dict(activity, id=322)] if variant == "duplicate-page" else [activity]
                    else:
                        host = "elsewhere.example" if variant == "bad-page" else "api.github.com"
                        pages = f'<https://{host}/repositories/100/activity?after=cursor&direction=desc&ref=refs%2Fheads%2Fdevelop>; rel="next"'
                        if variant == "cursor-page":
                            payload = [dict(activity, id=999, after="f" * 40)]
            elif path == f"commits/{after}/pulls":
                endpoint, payload = "associated-pr", [pr]
            elif path == "pulls/30":
                endpoint, payload = "pr", pr
            elif path == f"git/commits/{after}":
                endpoint, payload = "pushed-tree", {"sha": after, "tree": {"sha": tree}}
            elif path == "actions/workflows/build.yml/runs":
                endpoint = "source-runs"
                self.assertEqual(query.get("event"), ["pull_request"])
                self.assertEqual(query.get("head_sha"), [head])
                self.assertNotIn("status", query)
                payload = {"workflow_runs": [run]}
            elif re.fullmatch(r"actions/runs/800/attempts/[12]/jobs", path):
                endpoint = "source-jobs"
                attempt = int(path.split("/")[-2])
                base_job = {
                    "run_id": 800, "run_attempt": attempt, "head_sha": head, "status": "completed",
                    "completed_at": "2026-10-20T18:40:59Z", "conclusion": "success",
                }
                gate = dict(base_job, name="ci-gate", steps=[])
                if variant == "post-merge-completion":
                    gate["completed_at"] = "2026-10-20T18:41:01Z"
                jobs = [gate]

                for kind, name in (
                    ("backend", "Backend · Build, Tests & Coverage"),
                    ("frontend", "Frontend · Build & Checks"),
                    ("E2E", "Full stack · Containers & E2E (PR)"),
                ):
                    if variant == "e2e-only" and kind != "E2E":
                        continue
                    marker_repo = 101 if scenario == "other-repo" and evidence_target == kind else 100
                    marker_pr = 31 if scenario == "other-pr" and evidence_target == kind else pr["number"]
                    marker_branch = "main" if scenario == "other-branch" and evidence_target == kind else "develop"
                    marker_head = "2" * 40 if scenario == "other-head" and evidence_target == kind else head
                    marker_checkout = checkout
                    if (scenario == "different-actual-tree" and evidence_target == kind
                        or scenario == "same-tree-different-checkout" and kind == "backend"):
                        marker_checkout = other_checkout
                    marker_tree = "f" * 40 if scenario == "different-marker-tree" and evidence_target == kind else tree
                    marker = f"PR {kind} tree v1 {marker_repo} {marker_pr} {marker_branch} {marker_head} {marker_checkout} {marker_tree}"
                    proof = {"name": marker, "status": "completed", "conclusion": "success"}
                    steps = [proof]
                    if (variant == "old-markers" and kind != "E2E"
                        or scenario == "missing-marker" and evidence_target == kind):
                        steps = []
                    elif scenario == "duplicate-marker" and evidence_target == kind:
                        steps.append(dict(proof))
                    elif scenario == "unsuccessful-marker" and evidence_target == kind:
                        proof["conclusion"] = "failure"
                    source_job = dict(base_job, name=name, steps=steps)
                    if (variant == "green-gate-only"
                        or variant == "earlier-attempt" and attempt == 2
                        or variant == "split-attempts" and (kind == "backend") == (attempt == 2)):
                        source_job["conclusion"] = "skipped"
                    if scenario == "mixed-attempt" and evidence_target == kind:
                        source_job["run_attempt"] = attempt + 1
                    if scenario == "mixed-run" and evidence_target == kind:
                        source_job["run_id"] = 801
                    jobs.append(source_job)
                    if scenario == "duplicate-job" and evidence_target == kind:
                        jobs.append(dict(source_job))
                payload = {"jobs": jobs}
            elif path in (f"git/commits/{checkout}", f"git/commits/{other_checkout}"):
                sha = path.rsplit("/", 1)[1]
                actual_tree = "f" * 40 if sha == other_checkout and scenario == "different-actual-tree" else tree
                endpoint, payload = "checkout-tree", {"sha": sha, "tree": {"sha": actual_tree}}
            else:
                self.fail(f"Неожиданный запрос: {request.full_url}")
            calls.append(endpoint)
            if failed_endpoint == endpoint:
                raise HTTPError(request.full_url, 403, "Forbidden", {}, None)
            if variant == "timeout" and endpoint == "activity":
                raise TimeoutError
            response = self._api_json(payload)
            if pages:
                response.headers["Link"] = pages
            if variant == "cached-rules" and endpoint == "ruleset":
                response.headers["Age"] = "3"
            return response

        with patch("time.sleep"):
            stdout = self._run_inline_python("Найти подходящую попытку CI в PR для текущего push", env, event, api)
        return dict(line.split("=", 1) for line in stdout.splitlines()), calls, nonces

    def test_post_merge_lookup_requires_the_exact_pr_tree_and_attempt(self) -> None:
        for variant, attempt in (
            ("match", "2"), ("cursor-page", "2"), ("earlier-attempt", "1"), ("same-tree-different-checkout", "2"),
        ):
            with self.subTest(variant=variant):
                actual, calls, nonces = self._lookup_fixture(variant)
                self.assertEqual(actual, {
                    "verified": "true", "proof_version": "1", "ref": "refs/heads/develop", "before": "a" * 40,
                    "after": "b" * 40, "activity_id": "321", "pr": "30", "source_run": "800",
                    "source_attempt": attempt, "tree": "e" * 40,
                    "reason": "Backend, frontend, E2E и ci-gate прошли в одной попытке CI в PR на итоговом дереве",
                })
                self.assertEqual(calls.count("ruleset"), 2)
                self.assertEqual(len(nonces), 4)
                self.assertEqual(calls.count("activity"), 2 if variant == "cursor-page" else 1)
                self.assertEqual(calls.count("checkout-tree"), 2 if variant == "same-tree-different-checkout" else 1)

    def test_post_merge_lookup_falls_back_without_a_complete_proof(self) -> None:
        variants = (
            "created", "deleted", "forced", "unsupported", "changed-revision", "visible-bypass",
            "disabled", "missing-rule", "cached-rules", "rules-changed-after-lookup", "direct-push",
            "api-push", "later-activity", "stale-activity", "revision-second", "missing-activity",
            "duplicate-page", "bad-page", "missing-pr", "foreign-run", "green-gate-only", "split-attempts",
            "e2e-only", "old-markers", "post-merge-completion", "timeout",
            *(f"{scenario}:{kind}" for kind in ("backend", "frontend", "E2E") for scenario in (
                "other-pr", "other-repo", "other-branch", "other-head", "mixed-attempt", "mixed-run",
                "missing-marker", "duplicate-marker", "unsuccessful-marker", "duplicate-job",
                "different-marker-tree", "different-actual-tree",
            )),
        )
        for variant in variants:
            with self.subTest(variant=variant):
                actual, _, _ = self._lookup_fixture(variant)
                self.assertEqual(set(actual), {"reason"})
                self.assertTrue(actual["reason"])
                if variant == "e2e-only":
                    self.assertEqual(actual["reason"], "Нет успешной попытки CI в PR с backend, frontend и E2E на итоговом дереве")
                elif variant == "unsupported":
                    self.assertEqual(actual["reason"], "Для этого push нельзя переиспользовать результаты CI")

    def test_post_merge_lookup_falls_back_on_forbidden_at_every_endpoint(self) -> None:
        for endpoint in ("current-run", "ruleset", "branch-rules", "activity", "associated-pr",
                         "pr", "pushed-tree", "source-runs", "source-jobs", "checkout-tree"):
            with self.subTest(endpoint=endpoint):
                actual, _, _ = self._lookup_fixture(failed_endpoint=endpoint)
                self.assertEqual(set(actual), {"reason"})

    def test_gate_accepts_complete_routes_and_rejects_partial_routes(self) -> None:
        script = self.workflow.split("      - name: Validate selected CI path\n", 1)[1]
        script = textwrap.dedent(script.split("        run: |\n", 1)[1].split("\n      - name:", 1)[0])
        bash = self._find_bash()
        subprocess.run([bash, "-n", "-c", script], check=True, timeout=5)
        ref, before, after, tree = "refs/heads/develop", "a" * 40, "b" * 40, "e" * 40
        baseline = {
            "EVENT_NAME": "push", "CLASSIFIER_RESULT": "success", "CI_PATH": "full",
            "AGENT_ASSETS_VALIDATION_RESULT": "success", "PR_WORKFLOW_VALIDATION_RESULT": "skipped",
            "DOCS_VALIDATION_RESULT": "skipped", "BACKEND_RESULT": "skipped", "FRONTEND_RESULT": "skipped",
            "PR_E2E_RESULT": "skipped", "PUSH_E2E_RESULT": "skipped",
            "REUSE_RESULT": "skipped", "CI_SNAPSHOT": "", "REUSE_SNAPSHOT": "",
            "SOURCE_RUN": "", "SOURCE_ATTEMPT": "", "REUSE_REASON": "",
            "POST_MERGE_REUSE_RESULT": "success", "POST_MERGE_VERIFIED": "true",
            "POST_MERGE_PROOF_VERSION": "1", "POST_MERGE_REASON": "verified",
            "POST_MERGE_REF": ref, "POST_MERGE_BEFORE": before, "POST_MERGE_AFTER": after,
            "POST_MERGE_ACTIVITY_ID": "321", "POST_MERGE_PR": "30", "POST_MERGE_SOURCE_RUN": "800",
            "POST_MERGE_SOURCE_ATTEMPT": "2", "POST_MERGE_TREE": tree,
            "PUSH_REF": ref, "PUSH_BEFORE": before, "PUSH_AFTER": after, "GITHUB_REF": ref, "GITHUB_SHA": after,
            "GITHUB_SERVER_URL": "https://github.com", "GITHUB_REPOSITORY": "owner/repo",
        }
        full = {job: "success" for job in ("BACKEND_RESULT", "FRONTEND_RESULT", "PUSH_E2E_RESULT")}
        pr = {
            "EVENT_NAME": "pull_request", "PR_WORKFLOW_VALIDATION_RESULT": "success",
            "POST_MERGE_REUSE_RESULT": "skipped", "POST_MERGE_PROOF_VERSION": "",
        }
        dispatch = {
            "EVENT_NAME": "workflow_dispatch", "POST_MERGE_REUSE_RESULT": "skipped",
            "POST_MERGE_PROOF_VERSION": "",
        }
        cases = {
            "proof": ({}, True),
            "normal": (dict(full, POST_MERGE_VERIFIED="", POST_MERGE_REASON="repository activity is not a PR merge"), True),
            "no-proof": ({"POST_MERGE_VERIFIED": ""}, False),
            "e2e-only-proof": ({"POST_MERGE_PROOF_VERSION": ""}, False),
            "bad-ref": ({"POST_MERGE_REF": "refs/heads/main"}, False),
            "bad-before": ({"POST_MERGE_BEFORE": "c" * 40}, False),
            "bad-after": ({"POST_MERGE_AFTER": "c" * 40}, False),
            "event-after-mismatch": ({"PUSH_AFTER": "c" * 40}, False),
            "bad-tree": ({"POST_MERGE_TREE": "bad"}, False),
            "missing-pr": ({"POST_MERGE_PR": ""}, False),
            "missing-attempt": ({"POST_MERGE_SOURCE_ATTEMPT": ""}, False),
            "missing-run": ({"POST_MERGE_SOURCE_RUN": ""}, False),
            "lookup-failed": ({"POST_MERGE_REUSE_RESULT": "failure"}, False),
            "lookup-skipped": ({"POST_MERGE_REUSE_RESULT": "skipped"}, False),
            "lookup-failed-full": (dict(full, POST_MERGE_REUSE_RESULT="failure"), True),
            "lookup-skipped-full": (dict(full, POST_MERGE_REUSE_RESULT="skipped"), True),
            "e2e-skipped-with-proof": (dict(full, PUSH_E2E_RESULT="skipped"), False),
            "only-e2e-ran-with-proof": ({"PUSH_E2E_RESULT": "success"}, False),
            "backend-skipped-with-proof": (dict(full, BACKEND_RESULT="skipped"), False),
            "frontend-skipped-with-proof": (dict(full, FRONTEND_RESULT="skipped"), False),
            "bad-activity": ({"POST_MERGE_ACTIVITY_ID": "-12"}, False),
            "failed-e2e": (dict(full, PUSH_E2E_RESULT="failure"), False),
            "failed-backend": (dict(full, BACKEND_RESULT="failure"), False),
            "cancelled-frontend": (dict(full, FRONTEND_RESULT="cancelled"), False),
            "failed-classifier": ({"CLASSIFIER_RESULT": "failure"}, False),
            "failed-agent-assets": ({"AGENT_ASSETS_VALIDATION_RESULT": "failure"}, False),
            "dispatch-skip": (dispatch, False),
            "dispatch-full": ({**dispatch, **full}, True),
            "docs": (dict(pr, CI_PATH="docs", DOCS_VALIDATION_RESULT="success"), True),
            "docs-partial": (dict(pr, CI_PATH="docs", DOCS_VALIDATION_RESULT="success", BACKEND_RESULT="success"), False),
            "pr-full": ({**full, **pr, "PUSH_E2E_RESULT": "skipped", "PR_E2E_RESULT": "success"}, True),
            "pr-full-missing-e2e": ({**full, **pr, "PUSH_E2E_RESULT": "skipped"}, False),
            "pr-body-only": (dict(pr, REUSE_RESULT="success", SOURCE_RUN="80", SOURCE_ATTEMPT="1",
                                  CI_SNAPSHOT="f" * 64, REUSE_SNAPSHOT="f" * 64), True),
        }
        for name, (changes, success) in cases.items():
            with self.subTest(name=name), tempfile.TemporaryDirectory() as directory:
                environment = {**os.environ, **baseline, **changes, "GITHUB_STEP_SUMMARY": "summary"}
                result = subprocess.run([bash, "-c", script], cwd=directory, env=environment,
                                        capture_output=True, text=True, encoding="utf-8", check=False, timeout=5)
                self.assertEqual(result.returncode == 0, success, result.stderr)
                if name == "e2e-skipped-with-proof":
                    self.assertIn(
                        "Для push все три проверки должны пройти или быть пропущены по подтверждённому доказательству.",
                        result.stderr,
                    )
                elif name == "e2e-only-proof":
                    self.assertIn("Для пропуска проверок требуется полное доказательство для этого push.", result.stderr)
                summary = Path(directory, "summary").read_text(encoding="utf-8")
                self.assertEqual("Переиспользованы результаты backend, frontend и E2E" in summary, name == "proof")
                if name == "proof":
                    self.assertIn(f"Переход push по ref `{ref}`, before `{before}`, after `{after}`", summary)
                    self.assertIn(f"Запись Repository Activity `321` подтверждает слияние PR #30 на Git tree `{tree}`", summary)
                    self.assertIn("https://github.com/owner/repo/actions/runs/800/attempts/2", summary)
                elif name == "normal":
                    self.assertIn("repository activity is not a PR merge", summary)
                    self.assertIn("В полном CI прошли backend, frontend и E2E.", summary)


if __name__ == "__main__":
    unittest.main()

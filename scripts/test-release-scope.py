"""Replay workflow entry conditions offline without starting a job or obtaining a token."""
import hashlib
import json
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1] / ".github"
PROFILE = json.loads((ROOT / "signing/producer-profile.json").read_text(encoding="utf-8-sig"))
REPO = PROFILE["repository"]
ID = PROFILE["repository_id"]
SHA = "a" * 40
MAIN = {
    "github.repository": REPO, "github.repository_owner": REPO.split("/")[0],
    "github.repository_id": str(ID), "github.event.repository.id": ID,
    "github.event.repository.full_name": REPO, "github.event.repository.fork": False,
    "github.event.repository.private": False, "github.event.repository.visibility": "public",
    "github.ref": "refs/heads/main", "github.ref_protected": True, "github.run_attempt": "1",
    "github.sha": SHA, "github.workflow_sha": SHA,
}
RUN = "github.event.workflow_run."
COMPLETION = MAIN | {
    "github.event_name": "workflow_run", "github.event.action": "completed",
    RUN + "name": "CI", RUN + "path": ".github/workflows/ci.yml", RUN + "event": "push",
    RUN + "conclusion": "success", RUN + "run_attempt": 1, RUN + "head_branch": "main",
    RUN + "head_sha": SHA, RUN + "head_repository.id": ID, RUN + "head_repository.full_name": REPO,
    RUN + "head_repository.fork": False, RUN + "head_repository.private": False,
    "needs.release.result": "success", "needs.release.outputs.action": "tag",
    "needs.release.outputs.commit": "b" * 40, "needs.release.outputs.version": "1.2.3",
}
DISPATCH = MAIN | {
    "vars.SIGNED_RELEASES_ONLY": "true",
    "github.event_name": "workflow_dispatch", "inputs.version": "1.2.3", "inputs.expected_commit": SHA,
    "inputs.sign_only": False, "inputs.request_signed_promotion": True,
    "needs.qualify.result": "success", "needs.construct-nuget.result": "success",
    "needs.construct-nuget.outputs.mode": "request-signed-promotion",
    "needs.construct-nuget.outputs.destination": "public", "needs.construct-nuget.outputs.version": "1.2.3",
    "needs.construct-nuget.outputs.profile": hashlib.sha256(
        json.dumps(PROFILE, sort_keys=True, separators=(",", ":")).encode()).hexdigest(),
}


def conditions(workflow):
    text = (ROOT / "workflows" / (workflow + ".yml")).read_text(encoding="utf-8")
    return [" ".join(block.split()) for block in re.findall(r"^ +if: >-\n((?: +[^\n]+\n)+?)(?= +\w[\w-]*:)", text, re.M)]


def matches(condition, context):
    # Only single comparisons and Boolean groups are supported. Reject any new syntax.
    def value(key):
        if key.startswith("'"):
            return key[1:-1]
        if key.startswith("toJSON("):
            return json.dumps(context.get(key[7:-1]))
        return context.get(key, "")

    def compare(match):
        left, operator, right = match.groups()
        return "T" if (value(left) == value(right)) == (operator == "==") else "F"

    def group(expression):
        if not re.fullmatch(r"[TF](?:(?: && | \|\| )[TF])*", expression):
            raise ValueError(expression)
        return "T" if any("F" not in term for term in expression.split(" || ")) else "F"

    atom = r"(?:toJSON\([\w.-]+\)|[\w.-]+|'[^']*')"
    result = re.sub(rf"({atom}) (==|!=) ({atom})", compare, condition)
    while re.search(r"\([^()]*\)", result):
        result = re.sub(r"\(([^()]*)\)", lambda m: group(m[1]), result)
    return group(result) == "T"


class ScopeTests(unittest.TestCase):
    def test_repository_scope(self):
        ci = conditions("ci")
        release = conditions("automatic-release")
        producer = conditions("publish-nuget-packages")
        self.assertEqual((len(ci), len(release), len(producer)), (2, 2, 3))
        for guards, event in [(ci, MAIN | {"github.event_name": "push"}), (release, COMPLETION), (producer, DISPATCH)]:
            for condition in guards:
                self.assertTrue(matches(condition, event))
                for key in MAIN.keys() - {"github.run_attempt"}:
                    with self.subTest(missing=key):
                        self.assertFalse(matches(condition, {k: v for k, v in event.items() if k != key}))
                for key, value in [("github.event.repository.fork", True), ("github.event.repository.fork", "false"),
                                   ("github.event.repository.private", True), ("github.event.repository.private", 0),
                                   ("github.event.repository.visibility", "private"), ("github.repository_id", "1"),
                                   ("github.ref", "refs/tags/v1.2.3"), ("github.ref_protected", False),
                                   ("github.event_name", "pull_request"), ("github.workflow_sha", "b" * 40)]:
                    with self.subTest(field=key, value=value):
                        self.assertFalse(matches(condition, event | {key: value}))
                # Main CI may rebuild its comparison artifact after the baseline moves.
                self.assertEqual(matches(condition, event | {"github.run_attempt": "2"}), guards is ci)

    def test_release_and_tag(self):
        release, tag = conditions("automatic-release")
        for guard in (release, tag):
            for source in ("schedule", "workflow_dispatch"):
                self.assertTrue(matches(guard, COMPLETION | {"github.event_name": source}))
            for key, value in [("event", "pull_request"), ("head_repository.id", 1),
                               ("head_repository.full_name", "other/project"), ("head_repository.fork", True),
                               ("path", "other.yml"), ("head_branch", "feature"), ("run_attempt", 2),
                               ("head_sha", "b" * 40), ("conclusion", "failure")]:
                self.assertFalse(matches(guard, COMPLETION | {RUN + key: value}), key)
        self.assertTrue(matches(tag, COMPLETION | {"needs.release.outputs.action": "notes"}))
        for key, value in [("result", "failure"), ("outputs.action", "request"), ("outputs.commit", ""), ("outputs.version", "")]:
            self.assertFalse(matches(tag, COMPLETION | {"needs.release." + key: value}), key)

    def test_dispatch_modes(self):
        qualify, construct, promote = conditions("publish-nuget-packages")
        for guard in (qualify, construct, promote):
            for key, value in [("github.event_name", "schedule"), ("vars.SIGNED_RELEASES_ONLY", "false"),
                               ("inputs.expected_commit", "b" * 40),
                               ("inputs.sign_only", True), ("inputs.request_signed_promotion", False)]:
                self.assertFalse(matches(guard, DISPATCH | {key: value}), key)
            self.assertEqual(matches(guard, DISPATCH | {"inputs.sign_only": True, "inputs.request_signed_promotion": False}),
                             guard != promote)
        self.assertFalse(matches(promote, DISPATCH | {"needs.construct-nuget.outputs.destination": "sign-only"}))


if __name__ == "__main__":
    unittest.main()

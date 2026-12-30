"""Exercise version selection and the signing boundary without publishing."""
import importlib.util
import io
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import zipfile

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("release", HERE / "automatic-release.py")
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)
HEAD = "a" * 40
OLDER = "b" * 40


class ReleaseTests(unittest.TestCase):
    def test_history(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "scripts").mkdir()
            shutil.copy(HERE / "release.ps1", root / "scripts")

            def git(*args):
                return subprocess.check_output(["git", *args], cwd=root, text=True).strip()

            def commit():
                git("add", "-A")
                git("commit", "-m", "Fixture")
                return git("rev-parse", "HEAD")

            def version(sha="HEAD"):
                import json
                result = subprocess.run(["pwsh", "-NoProfile", "-File", "scripts/release.ps1",
                                         "-Plan", "-Revision", sha], cwd=root, text=True, capture_output=True)
                if result.returncode:
                    raise ValueError(result.stderr)
                return json.loads(result.stdout)["version"]

            git("init", "-b", "main")
            git("config", "user.name", "Release Test")
            git("config", "user.email", "test@example.invalid")
            git("config", "commit.gpgsign", "false")
            git("config", "tag.gpgsign", "false")
            for package in release.PACKAGES:
                folder = root / "src" / package
                folder.mkdir(parents=True)
                api = folder / "PublicAPI.Shipped.txt"
                api.write_text("One\n")
                pending = folder / "PublicAPI.Unshipped.txt"
                pending.touch()
            commit()
            git("tag", "-a", "v2.4.0", "-m", "Baseline")
            self.assertIsNone(version())
            (root / "README.md").write_text("Documentation")
            commit()
            self.assertIsNone(version())
            (folder / "change.cs").write_text("/* fix */")
            fix = commit()
            self.assertEqual(version(), "2.4.1")
            api.write_text("One\nTwo\n")
            commit()
            self.assertEqual(version(), "2.5.0")
            self.assertEqual(version(fix), "2.4.1")
            git("tag", "-a", "v2.5.0", "-m", "Published")
            self.assertIsNone(version())
            with self.assertRaisesRegex(ValueError, "outside"):
                version(fix)
            api.write_text("Two\n")
            commit()
            self.assertEqual(version(), "3.0.0")
            pending.write_text("Pending")
            commit()
            with self.assertRaisesRegex(ValueError, "Unshipped"):
                version()
            self.assertFalse(git("status", "--porcelain"))
            self.assertEqual(git("tag").splitlines(), ["v2.4.0", "v2.5.0"])

    def test_verify(self):
        package = release.PACKAGES[0]
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w") as archive:
            archive.writestr("p.nuspec", f'<package xmlns="urn:test"><metadata><id>{package}</id>'
                             f'<version>1.0.0</version><repository url="https://github.com/{release.REPO}" '
                             f'commit="{OLDER}"/></metadata></package>')
        with tempfile.TemporaryDirectory() as folder, patch.object(
                release.urllib.request, "urlopen", side_effect=lambda *a, **kw: io.BytesIO(data.getvalue())), \
                patch.object(subprocess, "run") as check:
            self.assertEqual(release.verify(package, "1.0.0", Path(folder)), OLDER)
            self.assertIn(release.SIGNER, check.call_args.args[0])
            self.assertTrue(check.call_args.kwargs["check"])
            with self.assertRaisesRegex(ValueError, "identity"):
                release.verify(package, "1.0.1", Path(folder))
            check.side_effect = subprocess.CalledProcessError(1, "verify")
            with self.assertRaises(subprocess.CalledProcessError):
                release.verify(package, "1.0.0", Path(folder))

    @patch.dict(os.environ, GITHUB_SHA=HEAD)
    def test_reconcile(self):
        with patch.object(release, "plan", return_value={"baseline": "1.0.0", "version": "1.1.0"}), \
                patch.object(release, "missing_notes", return_value=False) as notes, \
                patch.object(release, "versions", return_value={"1.0.0"}) as versions, \
                patch.object(release, "requests", return_value=[]) as requests, \
                patch.object(release, "runs", return_value=[]) as ci, \
                patch.object(release, "verify", return_value=OLDER) as verify:
            self.assertIsNone(release.reconcile())
            ci.return_value = [{"conclusion": "success"}]
            self.assertEqual(release.reconcile(), ("request", "1.1.0", HEAD))
            requests.return_value = [{"conclusion": "failure"}]
            self.assertIsNone(release.reconcile())
            versions.side_effect = [{"1.0.0"}, {"1.1.0"}]
            with self.assertRaisesRegex(ValueError, "both packages"):
                release.reconcile()
            versions.side_effect = None
            versions.return_value = {"1.1.0"}
            verify.side_effect = [OLDER, HEAD]
            with self.assertRaisesRegex(ValueError, "commits differ"):
                release.reconcile()
            verify.side_effect = None
            with self.assertRaisesRegex(ValueError, "promotion request"):
                release.reconcile()
            requests.return_value = [{"conclusion": "success"}]
            self.assertEqual(release.reconcile(), ("tag", "1.1.0", OLDER))
            notes.return_value = True
            with patch.object(release, "command", return_value=OLDER):
                self.assertEqual(release.reconcile(), ("notes", "1.0.0", OLDER))


if __name__ == "__main__":
    unittest.main()

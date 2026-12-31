"""Exercise version selection and the signing boundary without publishing."""
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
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
            for package in ("Incursa.OpenAI.Codex", "Incursa.OpenAI.Codex.Extensions"):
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

if __name__ == "__main__":
    unittest.main()

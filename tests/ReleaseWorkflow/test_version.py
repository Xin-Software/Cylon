import subprocess
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[2] / 'scripts' / 'validate-release-version.py'


class ReleaseVersionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.repo = Path(self.temp.name)
        self.git('init', '-q')
        self.git('config', 'user.email', 'test@example.com')
        self.git('config', 'user.name', 'Test')
        self.git('commit', '--allow-empty', '-qm', 'first')
        self.git('tag', '-a', 'v0.50.0', '-m', 'previous')
        self.git('commit', '--allow-empty', '-qm', 'next')

    def git(self, *args):
        return subprocess.run(['git', *args], cwd=self.repo, check=True, capture_output=True, text=True).stdout.strip()

    def check_version(self, version, *args):
        return subprocess.run(['python3', str(SCRIPT), version, *args], cwd=self.repo, capture_output=True, text=True)

    def test_new_version_passes(self):
        result = self.check_version('0.50.1')
        self.assertEqual(0, result.returncode)
        self.assertEqual('v0.50.1\n', result.stdout)

    def test_latest_flag_ignores_unrelated_tags_and_compares_numbers(self):
        for tag in ['v0.9.0', 'v1.0.0-rc1', 'v01.0.0', '2.0.0']:
            self.git('tag', tag)
        result = self.check_version('0.50.1', '--retry', '--latest-flag')
        self.assertEqual(0, result.returncode)
        self.assertEqual('\n', result.stdout)

    def test_annotated_retry_keeps_newer_release_latest(self):
        self.git('tag', '-a', 'v0.50.1', '-m', 'retry')
        self.git('tag', 'v0.100.0')
        result = self.check_version('0.50.1', '--retry', '--latest-flag')
        self.assertEqual(0, result.returncode)
        self.assertEqual('--latest=false\n', result.stdout)

    def test_invalid_stale_and_duplicate_versions_fail(self):
        for version in ['0.50.0', '0.49.99', '0.050.1', '1.0.0-rc1', 'bad']:
            with self.subTest(version=version):
                self.assertNotEqual(0, self.check_version(version).returncode)

    def test_retry_accepts_only_matching_annotated_tag_on_head(self):
        self.git('tag', '-a', 'v0.50.1', '-m', 'release')
        self.assertNotEqual(0, self.check_version('0.50.1').returncode)
        self.assertEqual(0, self.check_version('0.50.1', '--retry').returncode)
        self.git('commit', '--allow-empty', '-qm', 'different')
        self.assertNotEqual(0, self.check_version('0.50.1', '--retry').returncode)

    def test_main_release_can_finish_after_a_newer_tag(self):
        self.git('tag', '-a', 'v0.51.0', '-m', 'newer')
        self.assertNotEqual(0, self.check_version('0.50.1').returncode)
        self.assertEqual(0, self.check_version('0.50.1', '--retry').returncode)

    def test_retry_rejects_lightweight_tag(self):
        self.git('tag', 'v0.50.1')
        self.assertNotEqual(0, self.check_version('0.50.1', '--retry').returncode)


if __name__ == '__main__':
    unittest.main()

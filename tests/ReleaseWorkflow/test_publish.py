import os
import subprocess
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[2] / 'scripts' / 'publish-release.sh'
VALIDATOR = SCRIPT.with_name('validate-release-version.py')


class PublishReleaseTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name)
        self.repo = root / 'repo'
        self.repo.mkdir()
        self.git('init', '-q')
        self.git('config', 'user.email', 'test@example.com')
        self.git('config', 'user.name', 'Test')
        self.git('commit', '--allow-empty', '-qm', 'first')
        subprocess.run(['git', 'init', '--bare', '-q', str(root / 'remote')], check=True)
        self.git('remote', 'add', 'origin', str(root / 'remote'))
        self.git('tag', '-a', 'v0.50.0', '-m', 'previous')
        self.git('push', '-q', 'origin', 'v0.50.0')
        self.git('commit', '--allow-empty', '-qm', 'next')
        (self.repo / 'scripts').mkdir()
        (self.repo / 'scripts' / VALIDATOR.name).write_text(VALIDATOR.read_text())
        bin_dir = root / 'bin'
        bin_dir.mkdir()
        gh = bin_dir / 'gh'
        gh.write_text('#!/bin/sh\nprintf "%s\\n" "$*" >> "$GH_LOG"\nif [ "$2" = view ]; then exit "${VIEW_EXIT:-1}"; fi\nexit "${CREATE_EXIT:-0}"\n')
        gh.chmod(0o755)
        self.log = root / 'gh.log'
        self.env = {**os.environ, 'PATH': f'{bin_dir}:{os.environ["PATH"]}', 'GH_LOG': str(self.log)}

    def git(self, *args):
        return subprocess.run(['git', *args], cwd=self.repo, check=True, capture_output=True, text=True).stdout.strip()

    def publish(self, tag='v0.50.1', **env):
        return subprocess.run(['bash', str(SCRIPT), tag], cwd=self.repo, env={**self.env, **env}, capture_output=True, text=True)

    def test_publication_creates_annotated_tag_and_release(self):
        self.assertEqual(0, self.publish().returncode)
        self.assertEqual('tag', self.git('cat-file', '-t', 'v0.50.1'))
        self.assertIn('release create v0.50.1 --verify-tag', self.log.read_text())

    def test_existing_release_or_invalid_version_never_creates_tag(self):
        self.assertNotEqual(0, self.publish(VIEW_EXIT='0').returncode)
        self.assertNotEqual(0, self.publish('vbad').returncode)
        self.assertNotIn('v0.50.1', self.git('tag', '--list'))
        self.assertNotIn('release create', self.log.read_text())

    def test_tag_on_another_commit_stops_publication_before_github(self):
        self.git('tag', '-a', 'v0.50.1', 'HEAD~1', '-m', 'other commit')
        result = self.publish()
        self.assertNotEqual(0, result.returncode)
        self.assertIn('Tag v0.50.1 already exists.', result.stderr)
        self.assertFalse(self.log.exists())

    def test_retries_tag_after_failed_release(self):
        self.assertNotEqual(0, self.publish(CREATE_EXIT='1').returncode)
        self.assertEqual(0, self.publish().returncode)
        self.assertEqual('tag', self.git('cat-file', '-t', 'v0.50.1'))

    def test_older_release_does_not_override_latest(self):
        self.git('tag', '-a', 'v0.51.0', '-m', 'newer')
        self.git('push', '-q', 'origin', 'v0.51.0')
        self.assertEqual(0, self.publish().returncode)
        self.assertIn('--latest=false', self.log.read_text())


if __name__ == '__main__':
    unittest.main()

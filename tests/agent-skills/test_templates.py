import os
from pathlib import Path
import shutil
import stat
import subprocess
import time
import unittest
import uuid


ROOT = Path(__file__).resolve().parents[2]
DIAGNOSTIC = ROOT / ".agents/skills/diagnosing-bugs/scripts/hitl-loop.template.sh"
WIZARD = ROOT / ".agents/skills/wizard/template.sh"


class DiagnosticTemplateTests(unittest.TestCase):
    def test_verdict_and_aborted_prompts(self):
        cases = [
            ("", 2),
            ("\n", 2),
            ("\ny\n", 2),
            ("\ny\nredacted\n", 1),
            ("\nn\nnone\n", 0),
            ("\nmaybe\nnone\n", 2),
        ]
        for inputs, expected in cases:
            with self.subTest(inputs=inputs):
                result = subprocess.run(
                    ["bash", str(DIAGNOSTIC)], input=inputs, text=True,
                    capture_output=True, timeout=3,
                )
                self.assertEqual(expected, result.returncode, result.stderr)


class WizardTemplateTests(unittest.TestCase):
    def setUp(self):
        self.directory = ROOT / f".agent-skill-test-{uuid.uuid4().hex}"
        self.directory.mkdir(mode=0o700)

    def tearDown(self):
        shutil.rmtree(self.directory)

    def save(self, destination, approval="y"):
        return subprocess.run(
            ["timeout", "--kill-after=1s", "2s", "bash", "-c",
             'source "$1"; save_public_values "$2" NAME example',
             "wizard-test", str(WIZARD), str(destination)],
            input=f"y\n{approval}\n", text=True, capture_output=True, timeout=5,
        )

    def test_creates_new_private_file(self):
        destination = self.directory / "public.env"
        result = self.save(destination)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("NAME=example\n", destination.read_text())
        self.assertEqual(0o600, stat.S_IMODE(destination.stat().st_mode))

    def test_rejects_existing_file_and_symlinks(self):
        destination = self.directory / "existing"
        destination.write_text("unchanged")
        for path in [destination, self.directory / "link", self.directory / "dangling"]:
            if path.name == "link":
                path.symlink_to(destination)
            elif path.name == "dangling":
                path.symlink_to(self.directory / "missing")
            with self.subTest(path=path.name):
                self.assertEqual(1, self.save(path).returncode)
                self.assertEqual("unchanged", destination.read_text())
        self.assertFalse((self.directory / "missing").exists())

    def test_rejects_devices_and_pipes_without_blocking(self):
        fifo = self.directory / "fifo"
        os.mkfifo(fifo)
        for path in [Path("/dev/null"), fifo]:
            with self.subTest(path=str(path)):
                self.assertEqual(1, self.save(path).returncode)

    def test_declined_write_creates_nothing(self):
        destination = self.directory / "declined"
        self.assertEqual(0, self.save(destination, approval="n").returncode)
        self.assertFalse(destination.exists())

    def test_invalid_public_value_creates_nothing(self):
        destination = self.directory / "invalid"
        result = subprocess.run(
            ["bash", "-c", 'source "$1"; save_public_values "$2" NAME "bad value"',
             "wizard-test", str(WIZARD), str(destination)],
            input="y\n", text=True, capture_output=True, timeout=3,
        )
        self.assertEqual(1, result.returncode)
        self.assertFalse(destination.exists())

    def test_competing_creations_have_one_winner(self):
        destination = self.directory / "concurrent"
        gate = self.directory / "release"
        values = ("first", "second")
        ready = [self.directory / f"ready-{value}" for value in values]
        command = [
            "timeout", "--kill-after=1s", "5s", "bash", "-c",
            'source "$1"; : > "$4"; while [[ ! -e "$5" ]]; do sleep 0.01; done; '
            'save_public_values "$2" NAME "$3"',
            "wizard-test", str(WIZARD), str(destination),
        ]
        processes = [
            subprocess.Popen(
                command + [value, str(marker), str(gate)],
                stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                stderr=subprocess.PIPE, text=True,
            )
            for value, marker in zip(values, ready)
        ]
        try:
            for process in processes:
                process.stdin.write("y\ny\n")
                process.stdin.close()
                process.stdin = None
            deadline = time.monotonic() + 3
            while not all(marker.exists() for marker in ready) and time.monotonic() < deadline:
                time.sleep(0.01)
            self.assertTrue(all(marker.exists() for marker in ready), "Both processes must reach the barrier")
            self.assertFalse(destination.exists())
            gate.touch()
            for process in processes:
                process.communicate(timeout=7)
            self.assertEqual([0, 1], sorted(p.returncode for p in processes))
            winner = values[next(index for index, p in enumerate(processes) if p.returncode == 0)]
            self.assertEqual(f"NAME={winner}\n", destination.read_text())
        finally:
            gate.touch(exist_ok=True)
            for process in processes:
                if process.poll() is None:
                    process.communicate(timeout=7)


if __name__ == "__main__":
    unittest.main()

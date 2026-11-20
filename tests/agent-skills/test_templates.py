from pathlib import Path
import subprocess
import unittest


ROOT = Path(__file__).resolve().parents[2]
DIAGNOSTIC = ROOT / ".agents/skills/engineering/diagnosing-bugs/scripts/hitl-loop.template.sh"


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


if __name__ == "__main__":
    unittest.main()

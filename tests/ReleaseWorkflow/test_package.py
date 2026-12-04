import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import unittest


REPO = Path(__file__).resolve().parents[2]


class PackageTests(unittest.TestCase):
    def test_package_rejects_corrupt_arm64_collector(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            shutil.copytree(REPO / "scripts", root / "scripts")
            (root / "otelcol_0.166.0_linux_arm64.tar.gz").write_bytes(b"invalid archive")
            dotnet = root / "dotnet"
            dotnet.write_text('#!/usr/bin/env bash\n[[ "$1" == msbuild ]] && echo 1.2.3\n')
            dotnet.chmod(0o755)
            environment = dict(
                os.environ, PATH=f"{root}:{os.environ['PATH']}",
                CYLON_COLLECTOR_ARCHIVES=str(root), GITHUB_REF_TYPE="",
            )
            result = subprocess.run(
                ["bash", "scripts/package-release.sh", "linux-arm64", "artifacts"],
                cwd=root, env=environment, capture_output=True, text=True,
            )
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Collector archive checksum failed: otelcol_0.166.0_linux_arm64.tar.gz", result.stderr)
            self.assertEqual(list((root / "artifacts").iterdir()), [])

    def test_package_targets(self):
        for rid, collector, suffix, sqlite in (
            ("linux-arm64", "linux-arm64/otelcol", "", "libe_sqlite3.so"),
            ("linux-x64", "linux-amd64/otelcol", "", "libe_sqlite3.so"),
            ("win-x64", "windows-amd64/otelcol.exe", ".exe", "e_sqlite3.dll"),
        ):
            with self.subTest(rid=rid), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                shutil.copytree(REPO / "scripts", root / "scripts")
                shutil.copy(REPO / "LICENSE", root)
                (root / "scripts/prepare-collector.sh").write_text(
                    '#!/usr/bin/env bash\nset -eu\n'
                    '[[ "$1" == "$FIXTURE_RID" ]]\n'
                    'path="src/Cylon.Cli/collector/$FIXTURE_COLLECTOR"\n'
                    'mkdir -p "$(dirname "$path")"\n'
                    'printf "%s" "$1" > "$path"\n'
                )
                dotnet = root / "dotnet"
                dotnet.write_text(
                    '#!/usr/bin/env bash\nset -eu\n'
                    'if [[ "$1" == msbuild ]]; then echo 1.2.3; exit; fi\n'
                    '[[ "$1" == publish && "$3" == -c && "$4" == Release ]]\n'
                    '[[ "$5" == -r && "$6" == "$FIXTURE_RID" ]]\n'
                    '[[ "$7" == --self-contained && "$8" == true ]]\n'
                    'case "$2" in\n'
                    '  */Cylon.Cli.csproj) [[ "$9" == -p:CylonStandalone=true ]]; name=cylon ;;\n'
                    '  */Cylon.Api.csproj) name=Cylon.Api ;;\n'
                    '  */Cylon.Telemetry.csproj) name=Cylon.Telemetry ;;\n'
                    '  *) exit 2 ;;\n'
                    'esac\n'
                    'out="${@: -1}"\n'
                    'mkdir -p "$out"\n'
                    'touch "$out/$name$FIXTURE_SUFFIX" "$out/$FIXTURE_SQLITE"\n'
                )
                dotnet.chmod(0o755)
                environment = dict(
                    os.environ, PATH=f"{root}:{os.environ['PATH']}",
                    FIXTURE_RID=rid, FIXTURE_COLLECTOR=collector,
                    FIXTURE_SUFFIX=suffix, FIXTURE_SQLITE=sqlite,
                    GITHUB_REF_TYPE="", GITHUB_REF_NAME="",
                )
                result = subprocess.run(
                    ["bash", "scripts/package-release.sh", rid, "artifacts"],
                    cwd=root, env=environment, capture_output=True, text=True,
                )
                self.assertEqual(result.returncode, 0, result.stderr)
                archive = root / "artifacts" / f"cylon-{rid}.tar.gz"
                digest = hashlib.sha256(archive.read_bytes()).hexdigest()
                self.assertEqual(
                    archive.with_suffix(".gz.sha256").read_text().strip(),
                    f"{digest} *{archive.name}",
                )
                with tarfile.open(archive) as package:
                    for name in ("cylon", "api/Cylon.Api", "telemetry/Cylon.Telemetry"):
                        self.assertTrue(package.getmember(f"./{name}{suffix}").isfile())
                    for folder in ("", "api/", "telemetry/"):
                        self.assertTrue(package.getmember(f"./{folder}{sqlite}").isfile())
                    collector_path = f"./collector/{collector}"
                    self.assertTrue(package.getmember(collector_path).mode & 0o111)
                    self.assertEqual(package.extractfile(collector_path).read(), rid.encode())

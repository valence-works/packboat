import copy
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from validate import Invalid, load, validate

HERE = Path(__file__).parent
EXAMPLE = HERE / "fixtures" / "example.json"


class SyntheticIndexTests(unittest.TestCase):
    def setUp(self):
        self.packet = load(EXAMPLE.read_text(encoding="utf-8"))

    def test_valid_synthetic_example(self):
        validate(self.packet)

    def test_reject_inconsistent_or_incomplete_indices(self):
        def subject(p):
            return p["subjects"][0]

        cases = {
            "real mode": lambda p: p.update(mode="qualified"),
            "unknown field": lambda p: p.update(accepted=True),
            "boolean schema": lambda p: p.update(schema=True),
            "source tag": lambda p: p["source"].update(recipe="latest"),
            "missing gate": lambda p: p["gates"].pop(),
            "passed gate": lambda p: p["gates"][0].update(status="PASS"),
            "missing reason": lambda p: p["gates"][0].update(reason=" "),
            "missing subject": lambda p: p["subjects"].pop(),
            "duplicate role": lambda p: p["subjects"][1].update(role=subject(p)["role"]),
            "duplicate digest": lambda p: p["subjects"][1].update(digest=subject(p)["digest"]),
            "wrong platform": lambda p: subject(p).update(platform="linux/arm64"),
            "malformed role": lambda p: subject(p).update(role=[]),
            "no materials": lambda p: subject(p).update(materials=[]),
            "mutable pin": lambda p: subject(p)["materials"][0].update(expected="latest"),
            "digest drift": lambda p: subject(p)["materials"][0].update(observed="sha256:" + "f"*64),
            "duplicate material": lambda p: subject(p)["materials"].append(subject(p)["materials"][0]),
            "unknown material type": lambda p: subject(p)["materials"][0].update(classification="other"),
            "missing evidence": lambda p: subject(p)["evidence"].pop(),
            "wrong evidence subject": lambda p: subject(p)["evidence"][0].update(subject=p["subjects"][1]["digest"]),
            "bad checksum": lambda p: subject(p)["evidence"][0].update(checksum="sha256:bad"),
            "actual path": lambda p: subject(p)["evidence"][0].update(locator="../private.json"),
            "duplicate locator": lambda p: subject(p)["evidence"][1].update(locator=subject(p)["evidence"][0]["locator"]),
            "missing criterion": lambda p: subject(p)["criteria"].pop(),
            "passed criterion": lambda p: subject(p)["criteria"][0].update(status="PASS"),
            "unowned criterion": lambda p: subject(p)["criteria"][0].update(owner=""),
        }
        for name, edit in cases.items():
            with self.subTest(name=name):
                packet = copy.deepcopy(self.packet)
                edit(packet)
                with self.assertRaises(Invalid):
                    validate(packet)

    def test_json_duplicate_and_nonstandard_constants(self):
        for value in ('{"schema": 1, "schema": 2}', '{"schema": NaN}', '{"schema": Infinity}'):
            with self.subTest(value=value), self.assertRaises(Invalid):
                load(value)

    def test_cli_status_and_limit(self):
        command = [sys.executable, "-B", str(HERE / "validate.py")]
        result = subprocess.run(command + [str(EXAMPLE)], capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("no real evidence verified; all gates remain open", result.stdout)
        self.packet["mode"] = "qualified"
        with tempfile.TemporaryDirectory() as directory:
            fixture = Path(directory) / "invalid.json"
            fixture.write_text(json.dumps(self.packet), encoding="utf-8")
            result = subprocess.run(command + [str(fixture)], capture_output=True, text=True)
            self.assertEqual(result.returncode, 1)
            self.assertIn("synthetic-only mode required", result.stderr)


if __name__ == "__main__":
    unittest.main()

"""Reproduce the reviewed Keelchart manifest from the already-built Phase 5.3 image."""
import json
from pathlib import Path
import sys
import tempfile

sys.path.insert(0, str(Path(sys.argv[1]).resolve() / "conformance/essentials-postgresql"))
import projection
from qualify import docker

if sys.argv[3:] not in ([], ["--split"]):
    raise ValueError("Expected ACS path, output file and optional --split")
split = sys.argv[3:] == ["--split"]
receipt = json.loads((projection.HERE / "native-receipt.json").read_bytes())
with tempfile.TemporaryDirectory() as work:
    # Metadata preparation checks that a connection exists but has no network access.
    facts = projection.enrollment(docker, Path(work), "Host=localhost;Database=metadata", receipt)
    manifest = projection.review(Path(work), facts, split, receipt)
if (manifest["planDigest"] != receipt["override" if split else "shared"]["planDigest"] or
        manifest["mapping"] != receipt["mapping"] or
        manifest["targets"][0]["imageDigest"] != receipt["imageManifest"]):
    raise ValueError("Phase 5.3 receipt mismatch")
Path(sys.argv[2]).write_text(json.dumps(manifest, indent=2) + "\n")

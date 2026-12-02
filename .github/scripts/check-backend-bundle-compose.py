"""Check that already-created Compose containers used the selected image set."""
import json
import os
from pathlib import Path
import subprocess
import sys

manifest = json.loads(Path(os.environ["BACKEND_BUNDLE_MANIFEST"]).read_text(encoding="utf-8"))
command = sys.argv[1:]
if not command:
    raise SystemExit("Expected Compose command")
required = {"api", "bff", "identity", "identity-migrations"}
if "--profile" in command and command[command.index("--profile") + 1] == "ci":
    required.add("auth-test-seeder")
for service, image in manifest["images"].items():
    ids = subprocess.check_output([*command, "ps", "--all", "--quiet", service], text=True).split()
    if service in required and len(ids) != 1:
        raise SystemExit(f"Expected one Compose container for {service}")
    for container in ids:
        actual = subprocess.check_output(
            ["docker", "inspect", "--format", "{{.Image}}", container], text=True
        ).strip()
        if actual != image["id"]:
            raise SystemExit(f"Unexpected Compose image for {service}")
print(f"Verified backend images in {command[-1]}", flush=True)

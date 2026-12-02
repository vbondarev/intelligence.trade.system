"""Check that already-created Compose containers used the selected image set."""
import json
import os
from pathlib import Path
import subprocess
import sys

manifest = json.loads(Path(os.environ["BACKEND_BUNDLE_MANIFEST"]).read_text(encoding="utf-8"))
stack, *command = sys.argv[1:]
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
        actual, = json.loads(subprocess.check_output(["docker", "container", "inspect", container], text=True))
        expected = image.get("platform_manifest", image["id"])
        if "platform_manifest" in image:
            found = (actual.get("ImageManifestDescriptor") or {}).get("digest")
        else:
            found = actual["Image"]
        if found != expected:
            raise SystemExit(f"{stack}/{service}: expected manifest {expected} linux/amd64, got {found}")
        print(f"ITS278 running-image {stack} {service} {actual['Id']} {found}", flush=True)
print(f"Verified backend images in {stack}", flush=True)

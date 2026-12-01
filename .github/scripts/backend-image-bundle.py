"""Prepare and publish the six images tested by the protected full-stack job."""
import argparse
import hashlib
import json
import os
import re
import subprocess
from pathlib import Path

PLATFORM = "linux/amd64"
SERVICES = {
    "api": "Api",
    "bff": "Bff",
    "identity": "Identity",
    "identity-migrations": "Identity.Migrations",
    "auth-test-seeder": "Authentication.TestSeeder",
    "realtime-e2e-driver": "Realtime.E2eDriver",
}
DIGEST = re.compile(r"sha256:[0-9a-f]{64}")
FROM = re.compile(r"(?m)^(FROM\s+)(mcr\.microsoft\.com/dotnet/[a-z]+:[0-9.]+)(?=\s|$)")


def command(*args):
    return subprocess.check_output(args, text=True, encoding="utf-8").strip()


def dockerfiles():
    return [Path(f"backend/src/Intelligence.TradeSystem.{project}/Dockerfile")
            for project in SERVICES.values()]


def resolve_inputs():
    texts = {path: path.read_text(encoding="utf-8") for path in dockerfiles()}
    refs = sorted({match[1] for text in texts.values() for match in FROM.findall(text)})
    if len(refs) != 2 or any(not FROM.search(text) for text in texts.values()):
        raise ValueError("Unexpected backend base-image inputs")
    bases = {ref: command("docker", "buildx", "imagetools", "inspect", "--format",
                          "{{.Manifest.Digest}}", ref) for ref in [*refs, "postgres:16-alpine"]}
    if any(not DIGEST.fullmatch(digest) for digest in bases.values()):
        raise ValueError("Invalid upstream manifest digest")
    params = {
        "backend_tree": command("git", "rev-parse", "HEAD:backend"),
        "platform": PLATFORM,
        "settings": "compose-ci-release-v1",
        "bases": bases,
    }
    key = hashlib.sha256(json.dumps(params, sort_keys=True).encode()).hexdigest()
    return texts, params, key


def prepare(output):
    if command("docker", "info", "--format", "{{.OSType}}/{{.Architecture}}") != "linux/x86_64":
        raise ValueError("Image producer requires Linux x86-64")
    texts, params, key = resolve_inputs()
    for path, text in texts.items():
        pinned = FROM.sub(lambda match: f"{match[1]}{match[2]}@{params['bases'][match[2]]}", text)
        path.write_text(pinned, encoding="utf-8", newline="\n")
    postgres = "postgres@" + params["bases"]["postgres:16-alpine"]
    subprocess.run(["docker", "pull", "--platform", PLATFORM, postgres], check=True)
    subprocess.run(["docker", "tag", postgres, "postgres:16-alpine"], check=True)
    payload = {"schema": 1, "inputs": params, "fingerprint": key, "build_sha": command("git", "rev-parse", "HEAD")}
    output.write_text(json.dumps(payload, sort_keys=True, indent=2), encoding="utf-8")
    print("Backend bundle input fingerprint:", key, flush=True)


def publish(output):
    payload = json.loads(output.read_text(encoding="utf-8"))
    run_id = os.environ["GITHUB_RUN_ID"]
    attempt = os.environ["GITHUB_RUN_ATTEMPT"]
    sha = os.environ["GITHUB_SHA"]
    if not run_id.isdecimal() or not attempt.isdecimal() or sha != payload["build_sha"]:
        raise ValueError("Unexpected CI producer metadata")
    repo = f"ghcr.io/{os.environ['GITHUB_REPOSITORY'].lower()}-ci-backend"
    images = {}
    for service in SERVICES:
        source = f"backend-{service}:latest"
        target = f"{repo}:{run_id}-{attempt}-{service}"
        image_id = command("docker", "image", "inspect", "--format", "{{.Id}}", source)
        if not DIGEST.fullmatch(image_id):
            raise ValueError("Expected tested local image for " + service)
        subprocess.run(["docker", "tag", source, target], check=True)
        result = command("docker", "push", target)
        matches = re.findall(r"\bdigest:\s+(sha256:[0-9a-f]{64})\b", result)
        if len(matches) != 1:
            raise ValueError("No unique pushed digest for " + service)
        images[service] = {"ref": f"{repo}@{matches[0]}", "id": image_id}
        print(f"Published {service} {matches[0]}", flush=True)
    payload.update({"run_id": int(run_id), "run_attempt": int(attempt), "images": images})
    output.write_text(json.dumps(payload, sort_keys=True, indent=2), encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("prepare", "publish"))
    parser.add_argument("manifest", type=Path)
    args = parser.parse_args()
    {"prepare": prepare, "publish": publish}[args.action](args.manifest)

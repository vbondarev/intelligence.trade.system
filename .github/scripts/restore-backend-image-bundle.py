"""Verify and restore a backend image set for a fresh ui-only PR attempt."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory
from time import monotonic
from verify_a06_backend_metadata import (
    FINGERPRINT, PRODUCER_RUN, PROOF_FILE, producer_manifest, read_proof,
    registry_platform_image, registry_token, verify_registry,
)

PLATFORM = "linux/amd64"
SERVICES = ("api", "bff", "identity", "identity-migrations", "auth-test-seeder", "realtime-e2e-driver")
DIGEST = re.compile(r"sha256:[a-f0-9]{64}")
BASES = ("mcr.microsoft.com/dotnet/aspnet:10.0.13", "mcr.microsoft.com/dotnet/sdk:10.0.400", "postgres:16-alpine")


def command(*args, timeout=45):
    return subprocess.check_output(args, text=True, encoding="utf-8", timeout=timeout).strip()


def api(path):
    return json.loads(command("gh", "api", path))


def upstream_digest(ref):
    value = command("docker", "buildx", "imagetools", "inspect", "--format", "{{.Manifest.Digest}}", ref)
    if not DIGEST.fullmatch(value):
        raise ValueError("Invalid upstream image digest")
    return value


def inputs():
    with ThreadPoolExecutor(max_workers=len(BASES)) as pool:
        bases = dict(zip(BASES, pool.map(upstream_digest, BASES)))
    return {"backend_tree": command("git", "rev-parse", "HEAD:backend"), "platform": PLATFORM,
            "settings": "compose-ci-release-v1", "bases": bases}


def trusted_source(run, repository, diagnostic):
    return (
        run["head_repository"]["full_name"] == repository
        and run["path"] == ".github/workflows/build.yml"
        and run["event"] == "push"
        and run["status"] == "completed"
        and run["conclusion"] == "success"
        and (
            (run["id"] == 46880468510 and run["run_attempt"] == 1 and run["head_branch"] == "validation/278-a05-bundle-source"
             and run["head_sha"] == "c39ec3f0abea064b1d99db236ef408cfbf60b8b7")
            if diagnostic else run["head_branch"] == "develop"
        )
    )


def load_manifest(run, repository):
    with TemporaryDirectory(prefix="backend-bundle-") as tmp:
        name = f"backend-image-bundle-{run['run_attempt']}"
        command("gh", "run", "download", str(run["id"]), "-R", repository, "-n", name, "-D", tmp)
        return json.loads((Path(tmp) / "backend-image-bundle.json").read_text(encoding="utf-8"))


def validate_manifest(manifest, run, expected, repository):
    key = hashlib.sha256(json.dumps(expected, sort_keys=True).encode()).hexdigest()
    if not (
        manifest["schema"] == 1 and manifest["build_sha"] == run["head_sha"]
        and manifest["run_id"] == run["id"] and manifest["run_attempt"] == run["run_attempt"]
        and manifest["inputs"] == expected and manifest["fingerprint"] == key
        and set(manifest["images"]) == set(SERVICES)
    ):
        raise ValueError("Incomplete or incompatible image manifest")
    prefix = f"ghcr.io/{repository.lower()}-ci-backend@"
    for image in manifest["images"].values():
        if not image["ref"].startswith(prefix) or not DIGEST.fullmatch(image["ref"][len(prefix):]):
            raise ValueError("Image reference is outside the trusted package")
        if not DIGEST.fullmatch(image["id"]):
            raise ValueError("Invalid image config digest")
    return key


def pick_manifest(repository, expected, diagnostic):
    root = f"repos/{repository}/actions"
    if diagnostic:
        source = api(f"{root}/runs/{PRODUCER_RUN}/attempts/1")
        if not trusted_source(source, repository, True):
            raise ValueError("Untrusted A-06 producer")
        original = producer_manifest(repository)
        key = validate_manifest(original, source, expected, repository)
        if key != FINGERPRINT:
            raise ValueError("Unexpected A-06 backend inputs")
        return read_proof(repository, original), key
    sources = api(f"{root}/workflows/build.yml/runs?branch=develop&event=push&status=success&per_page=25")["workflow_runs"]
    for run in sources:
        if not trusted_source(run, repository, diagnostic):
            continue
        try:
            manifest = load_manifest(run, repository)
            key = validate_manifest(manifest, run, expected, repository)
        except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError):
            continue
        return manifest, key
    raise ValueError("No compatible trusted backend image manifest")


def pull_image(service, image, package, token):
    root_digest = image["ref"].split("@", 1)[1]
    platform_manifest, config_digest = registry_platform_image(package, root_digest, token)
    if config_digest != image["id"]:
        raise ValueError(f"{service}: expected config {image['id']}, got {config_digest} for {PLATFORM}")
    command("docker", "pull", "--platform", PLATFORM, image["ref"], timeout=100)
    local, = json.loads(command("docker", "image", "inspect", "--platform", PLATFORM, image["ref"]))
    descriptor = local.get("Descriptor") or {}
    actual_manifest = descriptor.get("digest")
    platform = f"{local.get('Os')}/{local.get('Architecture')}"
    if actual_manifest != platform_manifest or platform != PLATFORM:
        raise ValueError(f"{service}: expected manifest {platform_manifest} {PLATFORM}, got {actual_manifest} {platform}")
    print(f"ITS278 loaded-image {service} {root_digest} {platform_manifest} {config_digest} {platform} {local['Id']}",
          flush=True)
    return service, {**image, "platform_manifest": platform_manifest}


def pull_legacy(image):
    command("docker", "pull", "--platform", PLATFORM, image["ref"], timeout=100)
    actual = command("docker", "image", "inspect", "--format", "{{.Id}} {{.Os}}/{{.Architecture}}", image["ref"])
    if actual != f"{image['id']} {PLATFORM}":
        raise ValueError("Pulled image does not match the recorded image ID and platform")


def verify_diagnostic_source():
    repository = os.environ["GITHUB_REPOSITORY"]
    source = api(f"repos/{repository}/actions/runs/{PRODUCER_RUN}/attempts/1")
    if not trusted_source(source, repository, True):
        raise ValueError("Untrusted A-06 producer")
    original = producer_manifest(repository)
    key = validate_manifest(original, source, inputs(), repository)
    if key != FINGERPRINT:
        raise ValueError("Unexpected A-06 backend inputs")
    evidence = verify_registry(repository, original)
    evidence["fallback_snapshot"] = {
        "run": int(os.environ["GITHUB_RUN_ID"]), "attempt": int(os.environ["GITHUB_RUN_ATTEMPT"]),
        "head": os.environ["FALLBACK_HEAD"], "base": os.environ["FALLBACK_BASE"], "merge": os.environ["GITHUB_SHA"],
    }
    target = Path(os.environ["RUNNER_TEMP"]) / PROOF_FILE
    target.write_text(json.dumps(evidence, sort_keys=True, indent=2), encoding="utf-8")


def run():
    repository = os.environ["GITHUB_REPOSITORY"]
    environment = Path(os.environ["GITHUB_ENV"])
    runner_temp = Path(os.environ["RUNNER_TEMP"])
    diagnostic = os.environ.get("BUNDLE_DIAGNOSTIC") == "true"
    if os.environ.get("BUNDLE_FORCE_FALLBACK") == "true":
        source = 46874379266
        root = f"repos/{repository}/actions/runs/{source}"
        if not trusted_source(api(root), repository, False):
            raise ValueError("Untrusted missing-manifest source")
        if any(item["name"].startswith("backend-image-bundle-") for item in api(f"{root}/artifacts")["artifacts"]):
            raise ValueError("Expected fixed fallback source without backend artifacts")
        print(f"A-06 fallback source {source} has no backend-image-bundle-1", flush=True)
        print("Backend image mode: local fallback (missing manifest)", flush=True)
        return

    start = monotonic()
    try:
        expected = inputs()
        manifest, key = pick_manifest(repository, expected, diagnostic)
        print(f"Bundle lookup and inputs: {monotonic() - start:.3f}s", flush=True)
        start = monotonic()
        with ThreadPoolExecutor(max_workers=3) as pool:
            if diagnostic:
                package = f"{repository.lower()}-ci-backend"
                token = registry_token(package)

                def load(entry):
                    return pull_image(*entry, package, token)

                manifest["images"] = dict(pool.map(load, manifest["images"].items()))
            else:
                list(pool.map(pull_legacy, manifest["images"].values()))
        for service, image in manifest["images"].items():
            command("docker", "tag", image["ref"], f"backend-{service}:latest")
        command("docker", "tag", manifest["images"]["bff"]["ref"], "intelligence-trade-system-bff:ci")
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        if diagnostic:
            raise
        print("Backend image mode: local fallback (" + type(exc).__name__ + ")")
        return

    overlay = runner_temp / "backend-image-bundle.compose.json"
    manifest_path = runner_temp / "backend-image-bundle.json"
    overlay.write_text(json.dumps({"services": {
        service: {"image": f"backend-{service}:latest"} for service in (*SERVICES, "frontend")
    }}), encoding="utf-8")
    manifest_path.write_text(json.dumps(manifest), encoding="utf-8")
    if diagnostic:
        driver_overlay = runner_temp / "backend-a06-driver.compose.yaml"
        driver_overlay.write_text(
            "services:\n  realtime-e2e-driver:\n    image: backend-realtime-e2e-driver:latest\n"
            "    build: !reset null\n    pull_policy: never\n    platform: linux/amd64\n", encoding="utf-8",
        )
        with environment.open("a", encoding="utf-8") as handle:
            handle.write(f"A06_DRIVER_OVERLAY={driver_overlay}\n")
    with environment.open("a", encoding="utf-8") as handle:
        handle.write(f"BACKEND_BUNDLE_OVERLAY={overlay}\nBACKEND_BUNDLE_MANIFEST={manifest_path}\n")
    with Path(os.environ["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as handle:
        handle.write(f"proof=ready {key} {manifest['run_id']} {manifest['run_attempt']}\n")
    print(f"Bundle pull, verify and load: {monotonic() - start:.3f}s", flush=True)
    print(f"Backend image mode: ready {key} source={manifest['run_id']}/{manifest['run_attempt']}", flush=True)


if __name__ == "__main__":
    if os.environ.get("VERIFY_A06_METADATA") == "true":
        verify_diagnostic_source()
    else:
        run()

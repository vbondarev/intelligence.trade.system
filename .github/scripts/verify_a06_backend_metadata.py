"""Verify and pin the A-06 diagnostic image proof without pulling image layers."""

import base64
import hashlib
import io
import json
import os
import re
import subprocess
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen
from zipfile import ZipFile

PRODUCER_RUN = 46880468510
PRODUCER_JOB = 143460910672
ORIGINAL_ARTIFACT = 15604726123
ORIGINAL_SHA256 = "68c6587e18f7f3ad21534fa48d21a9fde1ede9d9b3004067ae2bfe8c77a37119"
FINGERPRINT = "1995a737865de4d49bfb037dfc82473aee86cc096a07848fc85136ff58a31094"
PROOF_FILE = "backend-a06-verified-ids.json"
DIGEST = re.compile(r"sha256:[a-f0-9]{64}")
ACCEPT_MANIFEST = ", ".join((
    "application/vnd.oci.image.manifest.v1+json",
    "application/vnd.oci.image.index.v1+json",
    "application/vnd.docker.distribution.manifest.v2+json",
    "application/vnd.docker.distribution.manifest.list.v2+json",
))


def raw_api(path):
    return subprocess.check_output(["gh", "api", "--allow-escape-sequences", path], timeout=60)


def actions(repository, route):
    return f"repos/{repository}/actions/{route}"


def read_artifact(repository, run_id, artifact_id, sha, filename):
    root = actions(repository, f"artifacts/{artifact_id}")
    record = json.loads(raw_api(root))
    if (record["workflow_run"]["id"] != run_id or record["expired"]
            or record["digest"] != f"sha256:{sha}"):
        raise ValueError("Artifact identity or metadata digest mismatch")
    zipped = raw_api(f"{root}/zip")
    if hashlib.sha256(zipped).hexdigest() != sha:
        raise ValueError("Artifact archive digest mismatch")
    with ZipFile(io.BytesIO(zipped)) as archive:
        if archive.namelist() != [filename]:
            raise ValueError("Unexpected content in pinned artifact")
        return json.loads(archive.read(filename))


def producer_manifest(repository):
    return read_artifact(repository, PRODUCER_RUN, ORIGINAL_ARTIFACT, ORIGINAL_SHA256,
                         "backend-image-bundle.json")


def producer_config(log, service, manifest_digest):
    prefix = r"(?:^|\n)(?:\d{4}-[^\s]+\s+)?"
    published = re.findall(prefix + rf"Published {re.escape(service)} ({DIGEST.pattern})\s*(?=\n|$)", log)
    exported = re.findall(
        prefix + rf"(#\d+) exporting manifest {re.escape(manifest_digest)}[^\r\n]*"
        + prefix + rf"\1 exporting config ({DIGEST.pattern})\b", log,
    )
    if published != [manifest_digest] or len(exported) != 1:
        raise ValueError(f"No unique tested config digest for {service}")
    return exported[0][1]


def registry_token(package):
    query = urlencode({"service": "ghcr.io", "scope": f"repository:{package}:pull"})
    credentials = f"{os.environ['GITHUB_ACTOR']}:{os.environ['GH_TOKEN']}"
    header = base64.b64encode(credentials.encode()).decode("ascii")
    request = Request(f"https://ghcr.io/token?{query}")
    request.add_unredirected_header("Authorization", f"Basic {header}")
    with urlopen(request, timeout=30) as response:
        return json.load(response)["token"]


def registry_document(package, media, digest, token):
    if not DIGEST.fullmatch(digest):
        raise ValueError("Invalid registry descriptor digest")
    request = Request(f"https://ghcr.io/v2/{package}/{media}/{digest}")
    request.add_unredirected_header("Authorization", f"Bearer {token}")
    if media == "manifests":
        request.add_header("Accept", ACCEPT_MANIFEST)
    with urlopen(request, timeout=45) as response:
        raw = response.read()
    if "sha256:" + hashlib.sha256(raw).hexdigest() != digest:
        raise ValueError("Registry object bytes do not match requested digest")
    return json.loads(raw)


def registry_platform_image(package, digest, token):
    platform_manifest = digest
    manifest = registry_document(package, "manifests", digest, token)
    if "manifests" in manifest:
        descriptors = [
            descriptor for descriptor in manifest["manifests"]
            if descriptor.get("platform", {}).get("os") == "linux"
            and descriptor.get("platform", {}).get("architecture") == "amd64"
        ]
        if len(descriptors) != 1:
            raise ValueError("Expected exactly one Linux amd64 image")
        platform_manifest = descriptors[0]["digest"]
        manifest = registry_document(package, "manifests", platform_manifest, token)
    image_id = manifest["config"]["digest"]
    config = registry_document(package, "blobs", image_id, token)
    if (config["os"], config["architecture"]) != ("linux", "amd64"):
        raise ValueError("Unexpected image platform")
    return platform_manifest, image_id


def registry_image_id(package, digest, token):
    return registry_platform_image(package, digest, token)[1]


def verify_registry(repository, original):
    log = raw_api(actions(repository, f"jobs/{PRODUCER_JOB}/logs")).decode("utf-8")
    package = f"{repository.lower()}-ci-backend"
    token = registry_token(package)

    def verify(entry):
        service, image = entry
        manifest_digest = image["ref"].split("@", 1)[1]
        expected = producer_config(log, service, manifest_digest)
        actual = registry_image_id(package, manifest_digest, token)
        if actual != expected:
            raise ValueError(f"Registry config disagrees with the producer log for {service}")
        print(f"Verified registry metadata {service} {manifest_digest} {actual}", flush=True)
        return service, {"ref": image["ref"], "id": actual}

    with ThreadPoolExecutor(max_workers=3) as pool:
        images = dict(pool.map(verify, original["images"].items()))
    return proof(original, images)


def proof(original, images):
    return {
        "producer_run": original["run_id"], "producer_attempt": original["run_attempt"],
        "producer_sha": original["build_sha"], "original_artifact": ORIGINAL_ARTIFACT,
        "original_sha256": ORIGINAL_SHA256, "fingerprint": original["fingerprint"],
        "platform": original["inputs"]["platform"], "images": images,
    }


def read_proof(repository, original):
    pin = json.loads(Path(".github/scripts/a06-backend-proof-pin.json").read_text(encoding="utf-8"))
    run = json.loads(raw_api(actions(repository, f"runs/{pin['run']}/attempts/{pin['attempt']}")))
    expected_pr = {"number": pin["pr"], "head": pin["head"], "base": pin["base"]}
    pr_matches = any(
        {"number": pr["number"], "head": pr["head"]["sha"], "base": pr["base"]["sha"]} == expected_pr
        for pr in run["pull_requests"]
    )
    if (run["head_repository"]["full_name"] != repository
            or run["path"] != ".github/workflows/build.yml" or run["event"] != "pull_request"
            or run["head_branch"] != "validation/278-a06-fallback"
            or run["status"] != "completed" or run["conclusion"] != "success"
            or run["head_sha"] != pin["head"] or run["run_attempt"] != pin["attempt"] or not pr_matches):
        raise ValueError("Fallback run did not match the pinned review snapshot")
    jobs = json.loads(raw_api(actions(repository, f"runs/{pin['run']}/attempts/{pin['attempt']}/jobs")))["jobs"]
    if [job["conclusion"] for job in jobs if job["name"] == "ci-gate"] != ["success"]:
        raise ValueError("Pinned fallback gate is not green")
    artifact = read_artifact(repository, pin["run"], pin["artifact"], pin["sha256"], PROOF_FILE)
    images = artifact["images"]
    snapshot = {key: pin[key] for key in ("run", "attempt", "head", "base", "merge")}
    if (artifact != {**proof(original, images), "fallback_snapshot": snapshot}
            or set(images) != set(original["images"])):
        raise ValueError("Incompatible proof of tested image identities")
    for service, image in images.items():
        if image["ref"] != original["images"][service]["ref"] or not DIGEST.fullmatch(image["id"]):
            raise ValueError("Image proof did not preserve the original pinned reference")
    return {**original, "images": images}

"""Render a single offline job. The only external configuration is a trusted recipe-to-digest map."""
import argparse
import json
import re
import sys
from pathlib import Path
from uuid import UUID

NAMESPACE = "ayrport-artifact-builds"
PROFILES = {"web-v1": 180, "godot-v1": 480, "play-v1": 210}
# Relative to the kubelet's folder for filters. Chromium's own sandbox needs calls that the runtime's filter holds back.
PLAY_FILTER = {"type": "Localhost", "localhostProfile": "ayrport/play-seccomp.json"}
IMAGE = re.compile(r"[a-z0-9][a-z0-9.-]*(?::[0-9]+)?(?:/[a-z0-9]+(?:[._-][a-z0-9]+)*)+@sha256:[0-9a-f]{64}")


def _unique(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate image approval")
    return result


def approvals(path):
    pins = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=_unique)
    if not isinstance(pins, dict) or not pins or set(pins).difference(PROFILES):
        raise ValueError("Only approved recipes may be configured")
    for image in pins.values():
        if not isinstance(image, str) or not IMAGE.fullmatch(image):
            raise ValueError("Supply a complete image address pinned by SHA-256, without tags")
    return pins


def render(pins, recipe, attempt):
    if recipe not in PROFILES or recipe not in pins or not IMAGE.fullmatch(pins[recipe]):
        raise ValueError("No image approved for this recipe")
    uid = UUID(attempt)
    if uid.version != 4 or str(uid) != attempt:
        raise ValueError("Use a new canonical UUIDv4 for every attempt")
    key = uid.hex
    labels = {"app.kubernetes.io/name": "artifact-runner",
              "ayrport.io/attempt": key, "ayrport.io/recipe": recipe}
    container = {
        "name": "runner",
        "image": pins[recipe],
        "imagePullPolicy": "IfNotPresent",
        "command": ["python3", "-I", "/opt/ayrport/tools/build/run.py"],
        "args": [recipe, "/input", "/output"],
        "workingDir": "/tmp",
        "env": [{"name": k, "value": "/tmp"} for k in ("HOME", "TMPDIR")],
        "securityContext": {
            "privileged": False, "allowPrivilegeEscalation": False,
            "readOnlyRootFilesystem": True, "capabilities": {"drop": ["ALL"]},
            **({"seccompProfile": PLAY_FILTER} if recipe == "play-v1" else {}),
        },
        "resources": {
            "requests": {"cpu": "500m", "memory": "1Gi", "ephemeral-storage": "1Gi"},
            "limits": {"cpu": "2", "memory": "2Gi", "ephemeral-storage": "3Gi"},
        },
        "volumeMounts": [
            {"name": "source", "mountPath": "/input", "readOnly": True},
            {"name": "destination", "mountPath": "/output"},
            {"name": "scratch", "mountPath": "/tmp"},
        ],
    }
    pod = {
        "runtimeClassName": "gvisor",
        "restartPolicy": "Never",
        "terminationGracePeriodSeconds": 5,
        "serviceAccountName": "artifact-runner",
        "automountServiceAccountToken": False,
        "enableServiceLinks": False,
        "dnsPolicy": "None",
        "dnsConfig": {"nameservers": ["127.0.0.1"]},
        "hostNetwork": False, "hostPID": False, "hostIPC": False,
        "securityContext": {
            "runAsNonRoot": True, "runAsUser": 10001, "runAsGroup": 10001,
            "fsGroup": 10001, "seccompProfile": {"type": "RuntimeDefault"},
        },
        "containers": [container],
        "volumes": [
            {"name": "source", "persistentVolumeClaim": {"claimName": "input-" + key, "readOnly": True}},
            {"name": "destination", "persistentVolumeClaim": {"claimName": "output-" + key}},
            {"name": "scratch", "emptyDir": {"sizeLimit": "2Gi"}},
        ],
    }
    return {
        "apiVersion": "batch/v1",
        "kind": "Job",
        "metadata": {"namespace": NAMESPACE, "name": "build-" + key, "labels": labels},
        "spec": {
            "backoffLimit": 0, "parallelism": 1, "completions": 1,
            "activeDeadlineSeconds": PROFILES[recipe],
            "ttlSecondsAfterFinished": 300,
            "template": {"metadata": {"labels": labels}, "spec": pod},
        },
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pins", type=Path)
    parser.add_argument("recipe", choices=PROFILES)
    parser.add_argument("attempt")
    args = parser.parse_args()
    try:
        job = render(approvals(args.pins), args.recipe, args.attempt)
    except (ValueError, OSError) as error:
        parser.error(str(error))
    json.dump(job, sys.stdout, indent=2)
    print()


if __name__ == "__main__":
    main()

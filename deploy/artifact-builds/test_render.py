"""Offline regression tests. Neither Kubernetes nor a container runtime is contacted."""
import json
import runpy
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from uuid import uuid4

import yaml

ROOT = Path(__file__).resolve().parent
module = runpy.run_path(str(ROOT / "render.py"))
render = module["render"]
approvals = module["approvals"]
PROFILES = module["PROFILES"]
PIN = "registry.example.org/ayrport/web-v1@sha256:" + "a" * 64


class BuildPolicyTests(unittest.TestCase):
    def test_trusted_pins_are_required(self):
        with TemporaryDirectory() as directory:
            path = Path(directory) / "images.json"
            for raw in [
                '{}', '[]', '{"other": "ignored"}', '{"web-v1":null}',
                json.dumps({"web-v1": "registry.example.org/export:latest"}),
                json.dumps({"web-v1": PIN + "\n"}),
                json.dumps({"web-v1": PIN.replace("@", ":latest@")}),
                '{"web-v1":"' + PIN + '","web-v1":"' + PIN + '"}',
            ]:
                path.write_text(raw)
                with self.subTest(raw=raw), self.assertRaises(ValueError):
                    approvals(path)
            path.write_text(json.dumps({"web-v1": PIN}))
            pins = approvals(path)
            with self.assertRaises(ValueError):
                render(pins, "smoke-v1", str(uuid4()))
            with self.assertRaises(ValueError):
                render(pins, "web-v1", "../../input")
            with self.assertRaises(ValueError):
                render(pins, "web-v1", "00000000-0000-0000-0000-000000000000")

    def test_closed_job_shape(self):
        for recipe in PROFILES:
            with self.subTest(recipe=recipe):
                attempt = uuid4()
                job = render({recipe: PIN}, recipe, str(attempt))
                spec = job["spec"]
                self.assertEqual((spec["backoffLimit"], spec["parallelism"], spec["completions"]), (0, 1, 1))
                self.assertLessEqual(spec["activeDeadlineSeconds"], 480)
                self.assertLessEqual(spec["ttlSecondsAfterFinished"], 300)
                pod = spec["template"]["spec"]
                self.assertEqual(pod["runtimeClassName"], "gvisor")
                self.assertEqual(pod["serviceAccountName"], "artifact-runner")
                self.assertEqual(pod["restartPolicy"], "Never")
                self.assertFalse(any(pod[k] for k in (
                    "automountServiceAccountToken", "enableServiceLinks", "hostNetwork", "hostPID", "hostIPC")))
                self.assertTrue(pod["securityContext"]["runAsNonRoot"])
                self.assertEqual(pod["securityContext"]["seccompProfile"]["type"], "RuntimeDefault")
                self.assertFalse({"initContainers", "ephemeralContainers", "imagePullSecrets"} & pod.keys())
                [runner] = pod["containers"]
                self.assertEqual(runner["image"], PIN)
                self.assertEqual(runner["args"], ([] if recipe == "smoke-v1" else [recipe]) + ["/input", "/output"])
                self.assertEqual(runner["command"][:2], ["python3", "-I"])
                self.assertNotIn("envFrom", runner)
                self.assertTrue(all(env["value"] == "/tmp" for env in runner["env"]))
                self.assertEqual(set(runner["resources"]["limits"]), {"cpu", "memory", "ephemeral-storage"})
                security = runner["securityContext"]
                self.assertEqual(security["capabilities"], {"drop": ["ALL"]})
                self.assertFalse(security["allowPrivilegeEscalation"])
                self.assertFalse(security["privileged"])
                self.assertTrue(security["readOnlyRootFilesystem"])
                source, destination, scratch = pod["volumes"]
                self.assertEqual(source["persistentVolumeClaim"],
                                 {"claimName": "input-" + attempt.hex, "readOnly": True})
                self.assertEqual(destination["persistentVolumeClaim"]["claimName"], "output-" + attempt.hex)
                self.assertTrue(runner["volumeMounts"][0]["readOnly"])
                self.assertEqual(scratch["emptyDir"], {"sizeLimit": "2Gi"})

    def test_namespace_is_offline(self):
        docs = list(yaml.safe_load_all((ROOT / "isolation.yaml").read_text()))
        resources = {doc["kind"]: doc for doc in docs}
        self.assertEqual(len(resources), len(docs))
        namespace = resources["Namespace"]["metadata"]
        self.assertEqual(namespace["name"], module["NAMESPACE"])
        self.assertEqual(namespace["labels"]["pod-security.kubernetes.io/enforce"], "restricted")
        self.assertTrue(all(doc["metadata"]["namespace"] == namespace["name"]
                            for doc in docs if doc["kind"] != "Namespace"))
        self.assertEqual(resources["NetworkPolicy"]["spec"],
                         {"podSelector": {}, "policyTypes": ["Ingress", "Egress"], "ingress": [], "egress": []})
        self.assertFalse(resources["ServiceAccount"]["automountServiceAccountToken"])
        self.assertNotIn("RoleBinding", resources)
        self.assertEqual(resources["Role"]["rules"], [
            {"apiGroups": ["batch"], "resources": ["jobs"], "verbs": ["get", "create", "delete"]}])
        self.assertEqual(resources["ResourceQuota"]["spec"]["hard"]["count/secrets"], "0")
        self.assertTrue(resources["LimitRange"]["spec"]["limits"])


if __name__ == "__main__":
    unittest.main()

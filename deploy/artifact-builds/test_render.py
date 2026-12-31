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
                render(pins, "play-v1", str(uuid4()))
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
                self.assertEqual(runner["args"], [recipe, "/input", "/output"])
                self.assertEqual(runner["command"][:2], ["python3", "-I"])
                self.assertNotIn("envFrom", runner)
                self.assertTrue(all(env["value"] == "/tmp" for env in runner["env"]))
                self.assertEqual(set(runner["resources"]["limits"]), {"cpu", "memory", "ephemeral-storage"})
                security = runner["securityContext"]
                self.assertEqual(security["capabilities"], {"drop": ["ALL"]})
                self.assertFalse(security["allowPrivilegeEscalation"])
                self.assertFalse(security["privileged"])
                self.assertTrue(security["readOnlyRootFilesystem"])
                self.assertEqual(security.get("seccompProfile"), {
                    "type": "Localhost", "localhostProfile": "ayrport/play-seccomp.json"} if recipe == "play-v1" else None)
                source, destination, scratch = pod["volumes"]
                self.assertEqual(source["persistentVolumeClaim"],
                                 {"claimName": "input-" + attempt.hex, "readOnly": True})
                self.assertEqual(destination["persistentVolumeClaim"]["claimName"], "output-" + attempt.hex)
                self.assertTrue(runner["volumeMounts"][0]["readOnly"])
                self.assertEqual(scratch["emptyDir"], {"sizeLimit": "2Gi"})

    def test_filter_for_playing_adds_three_calls(self):
        rules = json.loads((ROOT / "play-seccomp.json").read_text())
        self.assertEqual(rules["defaultAction"], "SCMP_ACT_ERRNO")
        # Kubernetes ignores Docker's conditions, so one would allow what it holds back.
        self.assertEqual(set(rules), {"defaultAction", "defaultErrnoRet", "architectures", "syscalls"})
        for rule in rules["syscalls"]:
            self.assertLessEqual(set(rule), {"names", "action", "errnoRet", "args"})

        def none_of(flags):
            return [{"index": 0, "value": flags, "valueTwo": 0, "op": "SCMP_CMP_MASKED_EQ"}]
        new = {"mount": 0x20000, "cgroup": 0x2000000, "uts": 0x4000000, "ipc": 0x8000000, "user": 0x10000000}
        *rest, clone, unshare, chroot = rules["syscalls"]
        self.assertEqual(clone, {"names": ["clone"], "action": "SCMP_ACT_ALLOW",
                                 "args": none_of(new["mount"] | new["cgroup"] | new["uts"] | new["ipc"])})
        self.assertEqual(unshare, {"names": ["unshare"], "action": "SCMP_ACT_ALLOW", "args": none_of(0xFFFFFFFF ^ new["user"])})
        self.assertEqual(chroot, {"names": ["chroot"], "action": "SCMP_ACT_ALLOW"})
        # What a container without capabilities may not call stays out, and clone without new namespaces is all that Docker allows.
        free = [name for rule in rest if rule["action"] == "SCMP_ACT_ALLOW" and "args" not in rule for name in rule["names"]]
        self.assertFalse({"clone", "clone3", "unshare", "setns", "chroot", "pivot_root", "mount", "umount", "umount2", "fsopen", "fsmount",
                          "move_mount", "open_tree", "bpf", "perf_event_open", "keyctl", "add_key", "request_key", "init_module",
                          "finit_module", "kexec_load", "open_by_handle_at", "io_uring_setup", "userfaultfd", "syslog", "reboot",
                          "socket"} & set(free))
        self.assertEqual([rule["action"] for rule in rest if "clone3" in rule["names"]], ["SCMP_ACT_ERRNO"])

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

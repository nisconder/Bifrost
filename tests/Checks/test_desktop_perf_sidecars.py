import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import unittest
import uuid

import desktop_perf_sidecars as sidecars


@unittest.skipUnless(os.name == "nt", "Windows drive URI registration")
class DesktopWorkspaceTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.config = Path(tmp.name)
        self.project = str(uuid.uuid4())
        self.service = str(uuid.uuid4())
        self.workspace = self.config / "空 白 #1"
        self.workspace.mkdir()
        (self.config / "projects").mkdir()
        # The incoming registration can still have the short name provided by TEMP.
        self.canonical = self.workspace.resolve(strict=True).as_uri()
        self.legacy = self.workspace.as_uri().replace("file:///", "file://", 1)
        self.source = self.record(self.project, self.legacy)
        self.child = self.record(self.service, self.legacy, f"bifrost-perf-{self.project}-candidate")

    def record(self, project, uri, sidecar=None):
        document = {"id": project, "projectResources": {"resources": [{"folderUri": uri}]},
                    "permissionGrants": ["fixture-only"], "description": uri}
        if sidecar:
            document["sidecar"] = {"sidecarId": sidecar}
        path = self.config / "projects" / (project + ".json")
        path.write_text(json.dumps(document, indent=4) + "\n", encoding="utf-8-sig")
        return path

    def run_check(self, apply=False):
        return sidecars.repair_workspace_uris(self.workspace, self.project, [self.service], self.config, apply)

    def test_preflight_and_scoped_idempotent_repair(self):
        original = [p.read_bytes() for p in (self.source, self.child)]
        self.assertEqual(self.run_check()["wouldChange"], 2)
        with self.assertRaisesRegex(ValueError, "file URI authority"):
            sidecars.configure(self.workspace, self.project, self.config, False)
        self.assertEqual([p.read_bytes() for p in (self.source, self.child)], original)
        self.assertEqual(self.run_check(True)["changed"], 2)
        for raw, p in zip(original, (self.source, self.child)):
            self.assertEqual(p.read_bytes(), raw.replace(self.legacy.encode(), self.canonical.encode(), 1))
        self.assertEqual(self.run_check(True)["changed"], 0)

    def test_rejects_unrelated_project_and_remote_or_different_folder(self):
        original = self.source.read_bytes()
        self.record(self.service, self.legacy, "unrelated-service")
        with self.assertRaisesRegex(ValueError, "Unrelated sidecar"):
            self.run_check(True)
        self.assertEqual(self.source.read_bytes(), original)
        for uri in ("file://other/work", "file:relative", self.canonical + "/elsewhere", self.canonical + "/../x", self.canonical + "?x=1"):
            self.assertIsNone(sidecars.folder_uri_kind(uri, self.workspace))

    def test_service_projects_do_not_replace_the_chat_destination(self):
        self.run_check(True)
        binary = self.config / "bin" / "HarnessBridge.Mcp.exe"
        binary.parent.mkdir()
        binary.touch()
        specs = self.workspace / ".agents/plugins/bifrost-perf/sidecars"
        for version in ("baseline", "candidate"):
            path = specs / version / "sidecar.json"
            path.parent.mkdir(parents=True)
            path.write_text(json.dumps({"command": str(binary), "args": [
                "--antigravity-sidecar", "--data", str(self.workspace / "data" / version)]}))
        source = {"sidecars": {"unrelated": {"projectId": "existing"}}, "permissionGrants": ["fixture-only"]}
        registry = self.config / "config.json"
        registry.write_text(json.dumps(source))
        sidecars.configure(self.workspace, self.project, self.config, False, [self.service])
        self.assertEqual(sidecars.check_targets(self.workspace, self.project, self.config)["state"], "ready")
        registered = sidecars.read_json(registry)
        for version in ("baseline", "candidate"):
            name = f"bifrost-perf-{self.project}-{version}"
            self.assertEqual(registered["sidecars"][name]["projectId"], self.project)
            spec = sidecars.read_json(self.config / "sidecars" / name / "sidecar.json")
            self.assertEqual(spec["env"]["HARNESSBRIDGE_ANTIGRAVITY_PROJECT_ID"], self.project)
        # Cleanup recognizes the earlier runner's child-project registration and single-name manifest.
        name = f"bifrost-perf-{self.project}-candidate"
        registered["sidecars"][name]["projectId"] = self.service
        registry.write_text(json.dumps(registered))
        drift = sidecars.check_targets(self.workspace, self.project, self.config)
        self.assertEqual(drift["targets"]["candidate"], {"state": "different-project", "projectId": self.service})
        self.assertEqual(drift["state"], "blocked")
        path = self.config / "sidecars" / name / "sidecar.json"
        legacy = sidecars.read_json(path)
        del legacy["env"]["HARNESSBRIDGE_ANTIGRAVITY_PROJECT_ID"]
        path.write_text(json.dumps(legacy))
        sidecars.configure(self.workspace, self.project, self.config, True, [self.service])
        self.assertEqual(sidecars.read_json(registry), source)

    def test_independent_boards_get_stable_names_across_hosts_and_upgrades(self):
        self.run_check(True)
        binaries = []
        for build in ("baseline", "candidate", "next"):
            path = self.config / build / "HarnessBridge.Mcp.exe"
            path.parent.mkdir()
            path.touch()
            binaries.append(path)
        prepare = Path(__file__).with_name("Prepare-DesktopPerf.ps1")
        shell = shutil.which("pwsh") or shutil.which("powershell")

        def generate(folder, candidate, *extra):
            subprocess.run([shell, "-NoProfile", "-File", prepare, "-Workspace", folder,
                            "-BaselineExe", binaries[0], "-CandidateExe", candidate, *extra],
                           check=True, capture_output=True)
            return sidecars.read_json(folder / ".agents/mcp_config.json")["mcpServers"]

        first = generate(self.workspace, binaries[1])
        second = generate(self.config / "other workspace", binaries[1])
        self.assertTrue(first.keys().isdisjoint(second.keys()))
        rotated = generate(self.workspace, binaries[2], "-PreviousCandidateExe", binaries[1])
        self.assertEqual(first.keys(), rotated.keys())
        self.assertEqual(generate(self.workspace, binaries[2]), rotated)
        (self.config / "config.json").write_text("{}")
        sidecars.configure(self.workspace, self.project, self.config, False)
        toml = (self.workspace / ".codex/config.toml").read_text(encoding="utf-8")
        for name, entry in rotated.items():
            version = Path(entry["args"][3]).name
            self.assertRegex(name, "^bifrost_perf_" + version + "_[0-9a-f]{16}$")
            self.assertEqual(entry["env"]["HARNESSBRIDGE_MCP_SERVER"], name)
            self.assertIn(f'[mcp_servers.{name}.env]\nHARNESSBRIDGE_MCP_SERVER = "{name}"', toml)
            service = f"bifrost-perf-{self.project}-{version}"
            spec = sidecars.read_json(self.config / "sidecars" / service / "sidecar.json")
            self.assertEqual(spec["env"]["HARNESSBRIDGE_MCP_SERVER"], name)
        self.assertEqual(sidecars.check_targets(self.workspace, self.project, self.config)["state"], "ready")
        direct = self.workspace / ".agents/mcp_config.json"
        next(iter(rotated.values()))["args"][3] = str(self.config / "wrong-board")
        direct.write_text(json.dumps({"mcpServers": rotated}), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "same server, executable and data directory"):
            sidecars.configure(self.workspace, self.project, self.config, False)

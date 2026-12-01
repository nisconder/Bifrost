import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
import unittest


REPO = Path(__file__).resolve().parents[2]
MCP = REPO / "src/Mcp/bin/Release/net10.0"


@unittest.skipUnless(os.name == "nt" and (MCP / "HarnessBridge.Mcp.exe").is_file(),
                     "requires the Windows Release build")
class DispatchInstallTests(unittest.TestCase):
    def test_upgrade_keeps_project_routing_and_operator_permissions(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            package = root / "package"
            for source, dest in ((MCP, "Mcp"), (REPO / "skills/harness-dispatch", "skills/harness-dispatch"),
                                 (REPO / "plugins/harness-bridge", "plugins/harness-bridge")):
                shutil.copytree(source, package / dest)
            adapter = package / "Mcp/HarnessBridge.Mcp.exe"
            profile = root / "profile"
            args = [adapter, "--install-dispatch", "--user-dir", profile]
            subprocess.run(args, check=True, capture_output=True)
            config = profile / ".gemini/config"
            service = "harness-bridge-dispatch"
            registry = config / "config.json"
            manifest = config / "sidecars" / service / "sidecar.json"
            settings = json.loads(registry.read_bytes())
            self.assertTrue(settings["sidecars"][service]["enabled"])
            settings["sidecars"] = {service: {"enabled": False, "projectId": "local-project"}, "other": {"enabled": True}}
            registry.write_text(json.dumps(settings), encoding="utf-8")
            spec = json.loads(manifest.read_bytes())
            self.assertNotIn("agent_permissions", spec)
            spec.update(command="prior/Mcp/HarnessBridge.Mcp.exe", restart_policy="on-failure",
                        args=["--antigravity-sidecar", "--data", str(root / "board")],
                        agent_permissions={"allow": ["mcp(project_worker/work_start)"]})
            spec["env"] = {"HARNESSBRIDGE_MCP_SERVER": "project_worker", "HARNESSBRIDGE_RELEASE": "previous"}
            manifest.write_text(json.dumps(spec), encoding="utf-8")
            runner = profile / ".agents/skills/harness-dispatch/runner.json"
            runner.write_text(json.dumps({"dataRoot": "old-board", "description": "custom"}), encoding="utf-8")
            subprocess.run(args, check=True, capture_output=True)
            spec["command"] = str(adapter)
            spec["env"]["HARNESSBRIDGE_RELEASE"] = hashlib.sha256((package / "Mcp/HarnessBridge.Core.dll").read_bytes()).hexdigest().upper()
            self.assertEqual(json.loads(manifest.read_bytes()), spec)
            self.assertEqual(json.loads(registry.read_bytes()), settings)
            self.assertEqual(json.loads(runner.read_bytes()),
                             {"command": str(adapter), "dataRoot": str(root / "board"), "description": "custom"})
            before = manifest.read_bytes()
            subprocess.run(args, check=True, capture_output=True)
            self.assertEqual(manifest.read_bytes(), before)
            legacy = {**spec, "command": "dotnet", "args": ["HarnessBridge.Mcp.dll", *spec["args"]]}
            manifest.write_text(json.dumps(legacy), encoding="utf-8")
            subprocess.run(args, check=True, capture_output=True)
            self.assertEqual(json.loads(manifest.read_bytes()), spec)

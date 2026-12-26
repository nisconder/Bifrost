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

    def test_foreign_registrations_are_never_replaced(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            for source, dest in ((MCP, "Mcp"), (REPO / "skills/harness-dispatch", "skills/harness-dispatch"),
                                 (REPO / "plugins/harness-bridge", "plugins/harness-bridge")):
                shutil.copytree(source, root / dest)
            command = [root / "Mcp/HarnessBridge.Mcp.exe", "--install-dispatch", "--user-dir"]
            config = Path(".gemini/config")
            sidecar = config / "sidecars/harness-bridge-dispatch/sidecar.json"
            cases = [
                (sidecar, '{"args":["--foreign"]}'),
                (sidecar, '{"args":["--antigravity-sidecar"],"builtin":true}'),
                (config / "plugins/harness-bridge/plugin.json", '{"name":"other"}'),
                (config / "plugins/harness-bridge/private.txt", "local files only"),
                (Path(".agents/skills/harness-dispatch/SKILL.md"), "name: different-skill"),
            ]
            for i, (relative, content) in enumerate(cases):
                with self.subTest(relative=relative, case=i):
                    profile = root / f"用户 {i}"
                    target = profile / relative
                    target.parent.mkdir(parents=True)
                    target.write_text(content, encoding="utf-8")
                    result = subprocess.run([*command, profile], capture_output=True)
                    self.assertEqual(result.returncode, 1)
                    self.assertEqual([p for p in profile.rglob("*") if p.is_file()], [target])
                    self.assertEqual(target.read_text(encoding="utf-8"), content)

            profile = root / "custom MCP"
            base = profile / config
            base.mkdir(parents=True)
            original = base / "config.json"
            original.write_bytes(b'{"unchanged": true}')
            unrelated = base / "mcp_config.json"
            contents = b'{"mcpServers": {"harness_bridge": {"command": "other-package"}}}'
            unrelated.write_bytes(contents)
            for _ in range(2):
                subprocess.run([*command, profile], check=True, capture_output=True)
                self.assertEqual(unrelated.read_bytes(), contents)
                self.assertEqual((base / "config.json.before-harness-dispatch.bak").read_bytes(), b'{"unchanged": true}')
                self.assertFalse(list(profile.rglob("*.tmp")))

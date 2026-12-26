"""Exercise command-line exit codes and stdout framing without a user profile or a live host."""
import json
import subprocess
import tempfile
import unittest
from pathlib import Path


MCP = Path(__file__).resolve().parents[2] / "src/Mcp/bin/Release/net10.0/HarnessBridge.Mcp.exe"


@unittest.skipUnless(MCP.is_file(), "requires the Windows Release build")
class CliContract(unittest.TestCase):
    def invoke(self, code, *args, data=""):
        result = subprocess.run([MCP, *args], input=data, capture_output=True,
                                encoding="utf-8", timeout=20)
        self.assertEqual(result.returncode, code, result.stderr)
        return result

    def test_invalid_arguments_do_not_install_or_open_a_board(self):
        for args in (("--install-dispatch", "--user-dir"), ("--plan-query",),
                     ("--plan-file", "runs", "-", "--data", "relative")):
            result = self.invoke(2, *args)
            self.assertEqual((result.stdout, result.stderr), ("", ""))

    def test_status_only_queries_do_not_create_missing_catalogs(self):
        with tempfile.TemporaryDirectory() as root:
            for side in ("codex", "antigravity"):
                common = ["--data", root, "--side", side]
                runs = self.invoke(0, "--plan-query", "runs", root, *common)
                self.assertEqual(json.loads(runs.stdout), [])
                status = self.invoke(1, "--plan-query", "status", "unknown", *common)
                self.assertEqual(status.stdout, "")
                self.assertIn("找不到该发起方的计划数据库", status.stderr)
            self.assertFalse(list(Path(root).iterdir()))

    def test_hook_failures_always_emit_json(self):
        with tempfile.TemporaryDirectory() as root:
            grok = self.invoke(1, "--grok-hook", root, root, "test", "agent", "3601")
            self.assertEqual(json.loads(grok.stdout), {})
            self.assertTrue(grok.stderr.startswith("Bifrost Grok hook: "))
            observer = self.invoke(0, "--observe-antigravity", "--data", root, data="invalid")
            self.assertEqual(json.loads(observer.stdout), {})
            self.assertIn("Harness Bridge workspace discovery:", observer.stderr)

    def test_rejected_input_does_not_look_like_a_plan(self):
        with tempfile.TemporaryDirectory() as root:
            for args in (("--plan-preview",), ("--plan-file", "draft", "-", "--data", root)):
                rejected = self.invoke(1, *args, data="null")
                self.assertEqual(rejected.stdout, "")
                self.assertIn("缺少计划输入", rejected.stderr)


if __name__ == "__main__":
    unittest.main()

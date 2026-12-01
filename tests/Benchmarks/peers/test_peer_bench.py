"""Unit and integration tests for tests/Benchmarks/peers/peer_bench.py."""
import json
import os
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
import peer_bench as pb


class PeerBenchTests(unittest.TestCase):
    def setUp(self):
        self.trace_mod = pb.load_perf_trace()

    def test_unanswered_request_has_deadline_even_if_process_stays_open(self):
        child = "import sys; sys.stdin.readline(); sys.stdin.read()"
        rpc = pb.StdioMcpClient([sys.executable, "-c", child], os.environ.copy(), Path(__file__).parent, timeout=.25)
        self.addCleanup(rpc.close)
        with self.assertRaisesRegex(TimeoutError, "No MCP reply to initialize"):
            rpc.call("initialize")

    def test_large_stderr_and_a_notification_do_not_obscure_the_response(self):
        child = """
import json
import sys
request = json.loads(sys.stdin.readline())
sys.stderr.write("x" * (256 * 1024))
sys.stderr.flush()
print(json.dumps({"jsonrpc": "2.0", "method": "notifications/message"}), flush=True)
print(json.dumps({"jsonrpc": "2.0", "id": request["id"], "result": {"ready": True}}), flush=True)
"""
        rpc = pb.StdioMcpClient([sys.executable, "-c", child], os.environ.copy(), Path(__file__).parent, timeout=5)
        self.addCleanup(rpc.close)
        self.assertEqual(rpc.call("initialize"), {"ready": True})

    def test_init_profile_isolation_and_identical_prompt_length(self):
        with TemporaryDirectory() as tmp:
            manifest = pb.init_isolated_profile(Path(tmp) / "profile", rounds=5)
            self.assertEqual(len(manifest["tasks"]), 10)
            by_dir = {}
            for task in manifest["tasks"]:
                by_dir.setdefault(task["direction"], []).append(task["promptLength"])
            self.assertEqual(set(by_dir.keys()), {"codex-to-agy", "agy-to-codex"})
            for lengths in by_dir.values():
                self.assertEqual(len(set(lengths)), 1, "All prompts in a direction must have fixed length")
            nexus_cfg = json.loads((Path(tmp) / "profile" / "nexus-relay.isolated.json").read_text(encoding="utf-8"))
            self.assertNotIn(".nexus\\relay", nexus_cfg["env"]["NEXUS_RELAY_HOME"].lower())
            self.assertEqual(nexus_cfg["env"]["NEXUS_RELAY_UPDATE_CHECK"], "0")

    def test_parse_nexus_room_events(self):
        with TemporaryDirectory() as tmp:
            events_dir = Path(tmp) / "events"
            events_dir.mkdir()
            (events_dir / "001.json").write_text(json.dumps({"message_id": "m1", "kind": "posté", "at": 1}), encoding="utf-8")
            (events_dir / "002.json").write_text(json.dumps({"message_id": "m1", "kind": "livré", "at": 2, "via": "sidecar"}), encoding="utf-8")
            (events_dir / "003.json").write_text(json.dumps({"message_id": "m2", "kind": "livré", "at": 3}), encoding="utf-8")
            parsed = pb.parse_nexus_room_events(Path(tmp), "m1")
            self.assertIsNotNone(parsed["dispatch"])
            self.assertIsNotNone(parsed["hostAck"])
            self.assertEqual(parsed["hostAck"]["via"], "sidecar")
            self.assertEqual(len(parsed["raw"]), 2)

    def test_record_unavailable_never_simulates_or_scores_zero_percent(self):
        with TemporaryDirectory() as tmp:
            report = pb.record_unavailable_routes(Path(tmp), planned_slots_per_direction=5)
            self.assertEqual(report["syntheticTraceEventsGenerated"], 0)
            self.assertFalse((Path(tmp) / "unavailable-routes.sqlite").exists())
            self.assertEqual(len(report["routes"]), 4)
            for route in report["routes"]:
                self.assertEqual(route["plannedSlots"], 5)
                self.assertEqual(route["attemptedSamples"], 0)
                self.assertIn(route["status"], ("not_tested", "not_applicable"))
                self.assertIsNone(route["successRate"])
                self.assertIsNone(route["p95Ms"])
                self.assertIsNone(route["deadlineScoredP95Ms"])

    def test_intercom_cli_mailbox_smoke_when_checkout_provided(self):
        checkout = os.environ.get("HB_TEST_INTERCOM_DIR")
        if not checkout or not Path(checkout).is_dir():
            self.skipTest("Set HB_TEST_INTERCOM_DIR to run real agent-intercom MCP stdio smoke test")
        with TemporaryDirectory() as tmp:
            res = pb.run_intercom_cli_mailbox_smoke(self.trace_mod, Path(checkout), Path(tmp), rounds=2, batch="unit")
            self.assertTrue(res["noModelTurn"])
            groups = res["summary"]["groups"]
            self.assertEqual(len(groups), 4)  # 2 directions x (cold + hot)
            for g in groups:
                self.assertEqual(g["surface"], "cli")
                self.assertEqual(g["scenario"], "mcp_mailbox_polling_only_no_model")
                self.assertEqual(g["successRate"], 1.0)


if __name__ == "__main__":
    unittest.main()

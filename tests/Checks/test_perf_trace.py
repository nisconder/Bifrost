import json
import os
from pathlib import Path
import stat
from tempfile import TemporaryDirectory
import unittest
from types import SimpleNamespace
from unittest.mock import patch

import perf_trace as trace


class RecorderTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.db = trace.connect(self.root / "trace.sqlite", True)
        self.addCleanup(self.db.close)

    def begin(self, run):
        args = SimpleNamespace(run=run, workspace=self.root, source_thread="source", target_thread="owner",
                               tool="tool", build="v", surface="desktop", direction="A-B",
                               task=run, temperature="hot", scenario="roundtrip", batch="A")
        with self.db:
            return trace.begin(self.db, args)

    def mark(self, run, phase, thread, artifact=None):
        args = SimpleNamespace(run=run, phase=phase, thread=thread, artifact=artifact,
                               attempt=1, outcome="ok", calls=None, tokens=None)
        with self.db:
            return trace.record(self.db,args)

    def test_requires_owner_and_origin_with_matching_bytes(self):
        self.begin("a")
        self.mark("a","host_ack","fixture")
        artifact = self.root/"handoff.txt"
        artifact.write_bytes(b"a\n")
        with self.assertRaises(ValueError):
            self.mark("a","source_received","source",artifact)
        with self.assertRaises(ValueError):
            self.mark("a","target_mark","unrelated")
        first = self.mark("a","target_mark","owner")
        self.assertEqual(first,self.mark("a","target_mark","owner"))
        self.mark("a","artifact_ready","owner",artifact)
        artifact.write_bytes(b"other\n")
        with self.assertRaises(ValueError):
            self.mark("a","source_received","source",artifact)
        artifact.write_bytes(b"a\n")
        self.mark("a","source_received","source",artifact)
        with self.db:
            group=trace.report(self.db,self.root/"report",120)["groups"][0]
        self.assertEqual(group["outcomes"]["complete"],1)
        self.assertIsNotNone(group["deadlineScoredRoundTripMs"])

    def test_ack_alone_times_out_without_a_claim(self):
        with patch.object(trace.time,"monotonic_ns",return_value=10_000_000_000):
            self.begin("no-claim")
            self.mark("no-claim","host_ack","fixture")
        with patch.object(trace.time,"monotonic_ns",return_value=131_000_000_000), self.db:
            result=trace.report(self.db,self.root,120)["groups"][0]
        row=json.loads((self.root/"samples.jsonl").read_text(encoding="utf-8"))
        self.assertEqual(result["outcomes"]["timeout"],1)
        self.assertEqual(result["deadlineScoredRoundTripMs"]["p95"],120000)
        self.assertIn("target_mark",row["missing"])
        self.assertIsNone(result["successfulRoundTripMs"])

    @unittest.skipUnless(os.name == "nt", "Windows final-path behavior")
    def test_denied_final_path_allows_plain_workspace_files_and_rejects_redirection(self):
        artifact = self.root / "sample.txt"
        artifact.write_bytes(b"sample\n")
        denied = PermissionError("final path unavailable")
        denied.winerror = 5
        with patch.object(Path, "resolve", side_effect=denied):
            self.begin("sample")
            self.mark("sample", "target_mark", "owner")
            self.mark("sample", "artifact_ready", "owner", artifact)
            self.mark("sample", "source_received", "source", artifact)
            outside = Path(__file__).absolute()
            with self.assertRaisesRegex(ValueError, "registered workspace"):
                self.mark("sample", "artifact_ready", "owner", outside)
            with self.assertRaises(PermissionError):
                trace.existing_path(self.root / ".." / self.root.name / artifact.name)
            with patch.object(Path, "lstat", return_value=SimpleNamespace(st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT)):
                with self.assertRaises(PermissionError):
                    trace.existing_path(artifact)

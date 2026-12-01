import unittest
from compare_desktop import compare


class CrossoverTest(unittest.TestCase):
    def test_complete_paired_design_and_missing_leg(self):
        design = dict(candidate=["Bifrost", "a"], peer=["Relay", "b"], batches=["AB", "BA"], pairs=[],
                      conditions=dict.fromkeys(["hostVersions","models","effort","permissions","promptSha256"],"test-only"))
        samples = []
        for batch in design["batches"]:
            for direction in ("codex-to-agy", "agy-to-codex"):
                for i in range(25):
                    case = dict(direction=direction,batch=batch)
                    for side, ms in (("candidate", 50), ("peer", 100)):
                        run = f"{side}/{batch}/{direction}/{i}"
                        tool, build = design[side]
                        samples.append(dict(runId=run, tool=tool, build=build, surface="desktop",
                            scenario="roundtrip", temperature="hot", direction=direction, batch=batch,
                            outcome="complete", spansMs={"roundTripMs":ms, "claimMs":10}))
                        case[side]=run
                    design["pairs"].append(case)
        self.assertTrue(compare(samples, design, 32)["clearLead"])
        self.assertFalse(compare(samples[:-1], design, 32)["eligible"])
        samples[0]["outcome"]="timeout"
        self.assertFalse(compare(samples, design, 32)["clearLead"])
        samples[0]["surface"]="fixture"
        with self.assertRaises(ValueError):
            compare(samples, design, 32)

import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";
import assert from "node:assert/strict";

const read = name => readFileSync(new URL(name, import.meta.url));
const { rework, workday } = JSON.parse(read("receipts.json"));
function check(input, marker) {
    assert.equal(input[0], marker);
    const time = text => {
        assert.match(text, /^(?:[01]\d|2[0-3]):[0-5]\d$/);
        const [h,m] = text.split(":").map(Number);
        return h*60+m;
    };
    return input.slice(1).reduce((total, pair) => {
        const [start, end] = pair.split("-").map(time);
        return total + (end-start+1440)%1440;
    }, 0);
}
assert.deepEqual(rework.map(r=>r.task), ["T1","T3","T3"]);
let previous = 0;
for (const r of rework) {
    assert.equal(r.host,"pi");
    assert.equal(r.session,rework[0].session);
    assert(previous < r.ready && r.ready < r.claimed && r.claimed < r.completed);
    const [marker,total] = r.result.split(" ");
    assert.equal(check(r.input, marker),Number(total));
    console.log(r.task, "#"+r.completed, total+" min");
    previous=r.completed;
}
const file = read("pi-result.json"), report = JSON.parse(file);
assert.equal(createHash("sha256").update(file).digest("hex"),workday.sha256);
assert.equal(workday.host,"pi");
assert.equal(workday.verifiedBy,"codex");
assert(workday.answerRead && workday.claimed < workday.question && workday.question < workday.answer &&
       workday.answer < workday.completed && workday.completed < workday.verified);
assert.equal(check(read("shifts.txt").toString().trim().split(/\r?\n/), report.marker), report.elapsedMinutes);
assert.equal(report.breakMinutes,workday.breakMinutes);
assert.equal(report.netMinutes,report.elapsedMinutes-workday.breakMinutes);
console.log("PASS", report.netMinutes+" min · original output hash and recorded handoffs verified");

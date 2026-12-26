// Windows integration test. A real Pi process loads the real extension and talks to its own
// MCP child. Only the OpenAI-compatible model endpoint is a scripted loopback fixture.
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, writeFileSync } from "node:fs";
import { createHash, randomUUID } from "node:crypto";
import { pathToFileURL } from "node:url";
import { createServer } from "node:http";
import { homedir, tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { setTimeout as delay } from "node:timers/promises";

assert(process.argv[2],"node tests/acceptance/pi_local.mjs <HarnessBridge.Mcp.exe> [codex|antigravity] [pi-launcher.js]");
const command=resolve(process.argv[2]);
const side=process.argv[3]??"codex";
assert(["codex","antigravity"].includes(side));
const launcher=process.argv[4] ? resolve(process.argv[4]) : join(homedir(),".pi","agent","bin","pi-launcher.js");
const rawRoot=mkdtempSync(join(tmpdir(),"Bifrost-Pi-test-"));
const root=realpathSync.native(rawRoot);
const piCwd=join(rawRoot,"issuer","项目 Pi #1");
const space=join(root,"issuer","项目 Pi #1"), other=join(root,"other","项目 Pi #1");
const agentDir=join(root,"agent"), data=join(root,"board");
for(const folder of [space,other,agentDir,data]) mkdirSync(folder,{recursive:true});
const marker=randomUUID(), replyPath=join(space,"pi-reply.txt");
writeFileSync(join(space,"issuer.txt"),marker);
writeFileSync(join(other,"issuer.txt"),"wrong-workspace");
let roots=[space], otherUris=[];
const packaged=resolve(dirname(command),"../Pi/index.ts");
copyFileSync(existsSync(packaged)?packaged:new URL("../../src/Pi/index.ts",import.meta.url),join(root,"index.ts"));
writeFileSync(join(root,"bridge.json"),JSON.stringify({command,data}));
const prefix="mcp__bifrost_pi__";
const toolNames=["project_join","work_next","work_finish"];
const sequence=[prefix+"project_join",prefix+"work_next","read","write",prefix+"work_finish"];
let round=0, project, member, failed;
const server=createServer(async (req,res)=>{
    try {
        assert.equal(req.url,"/v1/chat/completions");
        let text="";
        for await (const chunk of req) text+=chunk;
        const input=JSON.parse(text);
        assert.equal(input.model,"worker");
        for(const t of toolNames) assert(input.tools.some(x=>x.function?.name===prefix+t),"Missing active MCP tool "+t);
        if(round===0) assert(text.includes(project) && text.includes("Bifrost approved work"),"Missing native Pi notice");
        if(round===1) {
            const body=input.messages.at(-1);
            assert.equal(body.role,"tool");
            member=JSON.stringify(body.content).match(/[a-f0-9]{32}\.[a-f0-9]{48}/i)?.[0];
            assert(member,"Pi did not receive the project membership");
        }
        if(round===2) assert(JSON.stringify(input.messages.at(-1)).includes("VERIFY_PI_LOCAL"),"Assignment missing");
        if(round===3) assert(JSON.stringify(input.messages.at(-1)).includes(marker),"Pi read a different folder");
        if(round===4) {
            assert.equal(readFileSync(replyPath,"utf8"),"ACK "+marker);
            assert(!existsSync(join(other,"pi-reply.txt")),"Pi wrote to the same-named folder");
        }
        assert(round<=5,"Unexpected extra model request");
        const args=[
            {project,agent:"pi"},
            {member,waitSeconds:0},
            {path:"issuer.txt"},
            {path:"pi-reply.txt",content:"ACK "+marker},
            {member,taskId:"T1",result:"LOCAL_RECEIPT",evidence:{files:[{path:replyPath,
                sha256:createHash("sha256").update("ACK "+marker).digest("hex")}] }},
        ][round];
        const call=args && {index:0,id:"call_"+round,type:"function",function:{name:sequence[round],arguments:JSON.stringify(args)}};
        res.writeHead(200,{"Content-Type":"text/event-stream"});
        function send(delta,finish_reason=null) {
            const chunk={id:"chatcmpl-"+round,object:"chat.completion.chunk",created:Math.floor(Date.now()/1000),
                model:input.model,choices:[{index:0,delta,finish_reason}]};
            res.write("data: "+JSON.stringify(chunk)+"\n\n");
        }
        send({role:"assistant",...(call?{tool_calls:[call]}:{content:"Fixture completed."})});
        send({},call?"tool_calls":"stop");
        round++;
        res.end("data: [DONE]\n\n");
    } catch(e) {
        failed=e;
        res.writeHead(400).end("Invalid test request");
    }
});
server.listen(0,"127.0.0.1");
await once(server,"listening");
const provider={api:"openai-completions",apiKey:"local-fixture",baseUrl:"http://127.0.0.1:"+server.address().port+"/v1",
    models:["initial","worker"].map(id=>({id,reasoning:true,contextWindow:64000,maxTokens:4000}))};
writeFileSync(join(agentDir,"models.json"),JSON.stringify({providers:{"bifrost-local":provider}}));
function child(bin,args,cwd) {
    const proc=spawn(bin,args,{cwd,stdio:["pipe","pipe","inherit"],windowsHide:true,env:{...process.env,PI_OFFLINE:"1",
        NO_PROXY:"localhost,127.0.0.1",NO_COLOR:"1",Logging__LogLevel__Default:"Warning",
        // Negative workspace probes assert the returned MCP errors below.
        "Logging__LogLevel__ModelContextProtocol.Server.McpServer":"Critical"}});
    proc.on("error",e=>{failed=e});
    return proc;
}
// The host may start its stdio server from an unrelated directory.
const bridge=child(command,["--side",side,"--data",data],other);
const inflight=new Map();
let seq=0, pi;
createInterface({input:bridge.stdout}).on("line",line=>{
    const msg=JSON.parse(line);
    if(msg.method==="roots/list") {
        bridge.stdin.write(JSON.stringify({jsonrpc:"2.0",id:msg.id,result:{
            roots:[...roots.map(path=>pathToFileURL(path).href),...otherUris].map(uri=>({uri}))}})+"\n");
        return;
    }
    inflight.get(msg.id)?.(msg);
});
function request(method,params) {
    return new Promise((resolve,reject)=>{
        const id=++seq;
        const timer=setTimeout(()=>reject(new Error("MCP timeout "+method)),8000);
        inflight.set(id,r=>{
            clearTimeout(timer);
            inflight.delete(id);
            if(r.error) reject(new Error(r.error.message));
            else resolve(r.result);
        });
        bridge.stdin.write(JSON.stringify({jsonrpc:"2.0",method,params,id})+"\n");
    });
}
async function call(name,args) {
    const reply=await request("tools/call",{name,arguments:args});
    assert(!reply.isError, "Failed MCP "+name+" "+(reply.isError?reply.content?.[0]?.text:""));
    return reply.structuredContent??JSON.parse(reply.content[0].text);
}
async function until(fn,label) {
    for(let i=0;i<120;i++) {
        if(failed) throw failed;
        if(pi?.exitCode!=null) throw new Error("Pi exited before "+label);
        if(await fn()) return;
        await delay(150);
    }
    throw new Error("Timeout waiting for "+label+" after "+round+" local requests");
}
try {
    await request("initialize",{protocolVersion:"2025-06-18",capabilities:{roots:{}},clientInfo:{name:"PiTest",version:"1"}});
    bridge.stdin.write(JSON.stringify({jsonrpc:"2.0",method:"notifications/initialized"})+"\n");
    const targets=()=>call("plan_targets",{workspace:space,agent:"pi",host:"pi"});
    const implicit=()=>call("plan_targets",{host:"pi",agent:"pi"});
    const selected=await implicit();
    assert.equal(selected.pi.workspace,space);
    const chat=selected.target.conversationId;
    await assert.rejects(call("plan_targets",{workspace:other,host:"pi",agent:"pi"}),/不一致/);
    const nested=join(space,"outputs");
    mkdirSync(nested);
    await assert.rejects(call("plan_targets",{workspace:nested,host:"pi"}),/不一致/);
    await assert.rejects(call("plan_targets",{workspace:"outputs",host:"pi"}),/绝对目录/);
    const normal=await call("plan_targets",{workspace:space+"\\.\\",host:"pi",agent:"pi"});
    assert.equal(normal.pi.workspace,space);
    // Only unique, unadorned local folders are valid root candidates.
    otherUris=["https://invalid.example/repository", pathToFileURL(other).href+"?branch=main",
        pathToFileURL(other).href+"#section",pathToFileURL(join(root,"missing")).href];
    roots=[space,space];
    assert.equal((await implicit()).target.conversationId,chat);
    roots=[];
    await assert.rejects(implicit(),/没有挂载/);
    otherUris=[];
    roots=[other,space];
    await assert.rejects(implicit(),/多个目录/);
    assert.equal((await targets()).target.conversationId,chat);
    roots=[];
    await assert.rejects(implicit(),/没有挂载/);
    roots=[space];
    await assert.rejects(call("plan_draft",{project:"wrong-path",workspace:other,plan:"wrong",context:"test",
        tasks:[{id:"T1",assignee:"pi",instruction:"verify",acceptance:"marker"}]}),/不一致/);
    assert.match(chat,/^bifrost-[a-f0-9]{24}$/);
    const tools=sequence;
    pi=child(process.execPath,[launcher,"--agent-dir",agentDir,"--mode","rpc","--session-id",chat,
        "--no-extensions","-e","builtin:mcp","-e",join(root,"index.ts"),"--no-context-files","--no-skills",
        "--no-prompt-templates","--tools",tools.join(","),"--provider","bifrost-local","--model","initial","--thinking","low"],piCwd);
    let restored=false, settled=false;
    const used=[];
    createInterface({input:pi.stdout}).on("line",line=>{
        let msg;
        try { msg=JSON.parse(line); } catch { return; }
        if(msg.type==="extension_error") failed=new Error("Pi extension error: "+msg.error);
        if(msg.type==="tool_execution_end") {
            used.push(msg.toolName);
            if(msg.isError) failed=new Error("Pi tool failed: "+msg.toolName);
        }
        if(msg.type==="agent_settled") settled=true;
        if(msg.type==="response" && msg.id==="after") restored=msg.data?.model?.id==="initial" && msg.data?.thinkingLevel==="low";
    });
    await until(async()=> (await targets()).pi?.online,"Pi ready");
    const draft=await call("plan_draft",{project:"Pi loopback",plan:"Verify model request",context:"Local fixture",
        tasks:[{id:"T1",assignee:"pi",instruction:"VERIFY_PI_LOCAL",acceptance:"LOCAL_RECEIPT"}],targets:[{host:"pi",agent:"pi"}],
        model:"bifrost-local/worker",reasoningEffort:"high"});
    project="HB-"+draft.draftId;
    assert.equal(round,0);
    assert.equal(draft.content.workspace,space);
    roots=[other];
    await assert.rejects(call("plan_execute",draft.afterConfirmation.arguments),/不一致/);
    assert.equal((await call("plan_status",{draftId:draft.draftId})).state,"draft");
    await assert.rejects(call("plan_resume",{draftId:draft.draftId,agent:"pi"}),/不一致/);
    await assert.rejects(call("plan_retry",{draftId:draft.draftId,agent:"pi"}),/不一致/);
    assert.equal(round,0);
    roots=[space];
    await call("plan_execute",draft.afterConfirmation.arguments);
    await until(()=>settled,"turn completion");
    await until(async()=>{
        pi.stdin.write(JSON.stringify({id:"after",type:"get_state"})+"\n");
        return restored;
    },"original model restoration");
    const status=await call("plan_status",{draftId:draft.draftId});
    assert.equal(status.coordinatorHost,side);
    assert.equal(status.state,"complete");
    assert.equal(status.originalHandoff.allSubmittedByOwners,true);
    assert.equal(status.tasks[0].result,"LOCAL_RECEIPT");
    assert.equal(status.deliveries[0].conversationId,chat);
    assert.equal(status.deliveries[0].reportedModel,"bifrost-local/worker");
    assert.equal(status.deliveries[0].reportedEffort,"high");
    assert.deepEqual(used,tools);
    assert.equal(status.chat.work[0].piWorkspace,space);
    assert.equal(status.deliveries[0].pi.receipts.T1.reportedWorkspace,space);
    const item=status.chat.work[0];
    assert.equal(item.files[0].path,replyPath);
    assert.equal(item.files[0].sha256,createHash("sha256").update(readFileSync(replyPath)).digest("hex"));
    assert.equal(round,6);
    writeFileSync(join(root,"receipt.json"),JSON.stringify({
        side,mode:"Pi RPC with local model fixture",chat,expected:space,adapterCwd:other,piCwd,
        piWorkspace:item.piWorkspace,files:item.files,ownerVerified:status.originalHandoff.allSubmittedByOwners,
        result:item.result,model:status.deliveries[0].reportedModel,effort:status.deliveries[0].reportedEffort,restored
    },null,2));
    console.log("PASS issuer root = Pi cwd = artifact folder; wrong root, ambiguous roots and changed directory refused. "+space);
    console.log("PASS "+side+" adapter → real Pi extension + native MCP, local model fixture · initial/low → worker/high → initial/low · owner delivery");
} finally {
    server.close();
    server.closeAllConnections();
    for(const child of [bridge,pi]) {
        if(!child || child.exitCode!==null) continue;
        child.stdin.end();
        const timer=setTimeout(()=>child.kill(),5000);
        timer.unref();
        child.once("exit",()=>clearTimeout(timer));
    }
}

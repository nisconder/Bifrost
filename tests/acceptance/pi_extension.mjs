// Isolated Windows extension protocol test, Node 24+. No Pi configuration or model access.
import assert from "node:assert/strict";
import { once } from "node:events";
import { copyFileSync, mkdtempSync, rmdirSync, unlinkSync, writeFileSync } from "node:fs";
import { registerHooks } from "node:module";
import { createConnection } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import { pathToFileURL } from "node:url";

if (process.platform !== "win32") throw new Error("Windows named pipes required");
const root=mkdtempSync(join(tmpdir(),"bifrost-ext-"));
const extension=join(root,"index.mts");
const hooks=registerHooks({resolve(name, ctx, next){
    return name==="@earendil-works/pi-ai/models"
        ? {shortCircuit:true, url:"data:text/javascript,export const getSupportedThinkingLevels=m=>m.levels"}
        : next(name,ctx);
}});
try {
    copyFileSync(new URL("../../src/Pi/index.ts",import.meta.url),extension);
    writeFileSync(join(root,"bridge.json"),"\uFEFF"+JSON.stringify({command:process.execPath,data:root,workspaces:[root]}));
    const {default: install}=await import(pathToFileURL(extension));
    await exercise(install,false);
    await exercise(install,true);
    console.log("PASS scoped startup, reconnect on the existing pipe, manual binding, Pi model restoration, user override, refused and deferred offers");
} finally {
    hooks.deregister();
    unlinkSync(extension);
    unlinkSync(join(root,"bridge.json"));
    rmdirSync(root);
}

async function exercise(install,dedicated) {
    const fast={provider:"fixture",id:"fast",levels:["off","low"]};
    const deep={provider:"fixture",id:"deep",levels:["medium","high"]};
    const events={}, messages=[];
    let effort="low", socket, pipe, busy=false, throwOnSend=false;
    const disconnected=Promise.withResolvers();
    const ctx={
        cwd:root, mode:dedicated?"rpc":"tui", model:fast, hasUI:true,
        ui:{setStatus(name,text) {
            assert.equal(name,"bifrost");
            if (text.includes("disconnected")) disconnected.resolve();
        }},
        modelRegistry:{getAvailable:()=>[fast,deep]},
        sessionManager:{getSessionId:()=>dedicated?"bifrost-"+"a".repeat(24):"manual"},
        isIdle:()=>!busy,hasPendingMessages:()=>false
    };
    const pi={
        on:(event,fn)=>events[event]=fn,registerCommand(){},getAllTools:()=>[],
        getActiveTools:()=>["project_join","work_next","work_finish"].map(t=>"mcp__bifrost_pi__"+t),
        registerMcpServer(name,options) {
            assert.equal(name,"bifrost_pi");
            assert.equal(options.cwd,root);
            assert.equal(options.exposure,"direct");
            const nonce=options.args[options.args.indexOf("--pi-pipe")+1];
            assert.equal(pipe,undefined,"session_start registered a second server");
            pipe="\\\\.\\pipe\\Bifrost-Pi-"+nonce;
            socket=createConnection(pipe);
        },
        getThinkingLevel:()=>effort,setThinkingLevel:value=>effort=value,
        async setModel(next) { ctx.model=next;return true; },
        sendMessage(message,options) {
            assert.equal(options.triggerTurn,true);
            if (throwOnSend) throw new Error("fixture refusal");
            messages.push(message);
            events.before_agent_start({messageType:"custom",message},ctx);
        }
    };
    const timeout=setTimeout(()=>socket?.destroy(new Error("Pi fixture timed out")),10000);
    install(pi);
    try {
        if (!dedicated) {
            await events.session_start({}, {...ctx,mode:"rpc"});
            assert.equal(socket,undefined);
        }
        await events.session_start({},ctx);
        await events.session_start({},ctx);
        let frames=createInterface({input:socket})[Symbol.asyncIterator]();
        const send=frame=>socket.write(JSON.stringify(frame)+"\n");
        const expect=async type=>{
            let frame;
            do {
                const {done,value}=await frames.next();
                assert(!done,"unexpected disconnect");
                frame=JSON.parse(value);
            } while(frame.type==="state");
            assert.equal(frame.type,type);
            return frame;
        };
        await expect("ready");
        send({type:"connected"});
        assert.deepEqual((await expect("models")).models.map(m=>m.id),["fixture/fast","fixture/deep"]);
        const closed=once(socket,"close");
        socket.end();
        await Promise.all([closed,disconnected.promise]);
        socket=createConnection(pipe);
        frames=createInterface({input:socket})[Symbol.asyncIterator]();
        const ready=await expect("ready");
        assert.equal(ready.model,"fixture/fast");
        assert.equal(ready.busy,false);
        send({type:"connected"});
        await expect("models");
        let seq=0;
        async function offer(type,extra={}) {
            const key=String(++seq);
            send({type:"offer",notice:{project:"HB-"+"2".repeat(32),key,agent:"p",task:"T",workspace:root,...extra}});
            const frame=await expect(type);
            assert.equal(frame.key,key);
            return frame;
        }
        assert.equal((await offer("refused",{workspace:join(root,"other")})).reason,"workspace");
        busy=true;
        await offer("deferred");
        busy=false;
        const selection={model:"fixture/deep",effort:"high"};
        if (!dedicated) {
            assert.equal((await offer("refused",selection)).reason,"manual");
            assert.equal(messages.length,0);
            return;
        }
        assert.equal((await offer("refused",{model:"bogus"})).reason,"model");
        assert.equal((await offer("refused",{effort:"high"})).reason,"effort");
        throwOnSend=true;
        await offer("deferred",selection);
        assert.equal(ctx.model,fast);
        assert.equal(effort,"low");
        throwOnSend=false;
        for (const override of [false,true]) {
            const accepted=await offer("accepted",selection);
            assert.equal(accepted.model,selection.model);
            assert.equal(accepted.effort,"high");
            assert.match(messages.at(-1).content,/mcp__bifrost_pi__work_finish/);
            if (override) effort="medium";
            await events.agent_settled({},ctx);
            await expect("settled");
            assert.equal(ctx.model,override?deep:fast);
            assert.equal(effort,override?"medium":"low");
        }
    } finally {
        clearTimeout(timeout);
        socket?.destroy();
        events.session_shutdown();
    }
}

// Loaded by Pi's extension runtime. No npm packages or terminal automation required.
import type { ExtensionAPI, ExtensionContext } from "@earendil-works/pi-coding-agent";
import { getSupportedThinkingLevels } from "@earendil-works/pi-ai/models";
import { once } from "node:events";
import { randomUUID } from "node:crypto";
import { existsSync, readFileSync, realpathSync } from "node:fs";
import { createServer, type Socket, type Server } from "node:net";
import { dirname, isAbsolute, join, resolve } from "node:path";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";

const serverName = "bifrost_pi";
const prefix = "mcp__" + serverName + "__";
const required = ["project_join", "work_next", "work_finish"];
type Notice = { key: string; project: string; agent: string; task: string; workspace?: string; return?: boolean; model?: string; effort?: string };
type Config = { command: string; data: string; workspaces?: string[] };

// A manually opened Pi can inherit an 8.3 path from a Windows shell. Match its long
// directory name without broadening ordinary paths to other checkouts or links.
function workspacePath(value: string) {
    const path = resolve(value);
    if (/^[a-z]:[\\/]/i.test(path) && /~\d/.test(path)) {
        try {
            const full = realpathSync.native(path);
            const original = path.split("\\");
            const expanded = full.split("\\");
            if (expanded.length === original.length && original.every((part, i) =>
                /~\d/.test(part) || part.toLowerCase() === expanded[i].toLowerCase())) return full;
        } catch { /* Preserve the exact path if Windows cannot resolve the alias. */ }
    }
    return path;
}
function sameFolder(a: string, b: string) {
    return isAbsolute(a) && isAbsolute(b) && workspacePath(a).toLowerCase() === workspacePath(b).toLowerCase();
}

const modelId = (m: {provider: string; id: string}) => m.provider + "/" + m.id;
const dedicatedChat = (ctx: ExtensionContext) => /^bifrost-[a-f0-9]{24}$/.test(ctx.sessionManager.getSessionId());
const occupied = (ctx: ExtensionContext) => !ctx.isIdle() || ctx.hasPendingMessages();

function prompt(n: Notice) {
    const join = prefix + "project_join with " + JSON.stringify({project:n.project, agent:n.agent});
    if (n.return) return [
        "Bifrost has a response for the project you coordinate. Call " + join + ", then " + prefix + "work_next with its member and waitSeconds=0.",
        "Handle open questions with work_answer. Report the actual owner's result, artifacts and tests in this chat.",
        "Do not start a second plan, repeat delegation or take over the other agent's work.",
    ].join(" ");
    return [
        "Bifrost approved work in this workspace. Work directly in this folder. Use only the " + prefix + " tools for coordination.",
        "Call " + join + ".",
        "Pass its member to " + prefix + "work_next with waitSeconds=0. Answer open questions with work_answer.",
        "Do only your returned assignment. For rework, use assignment.rework.requestEvent as reworkEvent.",
        "Submit your result via " + prefix + "work_finish (member, taskId, result), or use work_block if blocked.",
        "For file deliverables, include evidence.files with the absolute path and verified sha256 of each output. Report actual tests.",
        "Keep code in the project. Stop after sending the receipt, or if there is no work. Do not poll or take over other roles.",
    ].join(" ");
}

export default function bifrost(pi: ExtensionAPI) {
    const configPath = join(dirname(fileURLToPath(import.meta.url)), "bridge.json");
    const config = (): Config => JSON.parse(readFileSync(configPath,"utf8").replace(/^\uFEFF/, ""));
    let socket: Socket | undefined;
    let server: Server | undefined;
    let timer: ReturnType<typeof setInterval> | undefined;
    let current: Notice | undefined;
    let restore: (() => Promise<void>) | undefined;
    let active = false, ready = false, online = false;
    let status = "offline";

    function send(type: string, extra: Record<string, unknown> = {}) {
        if (socket?.writable) socket.write(JSON.stringify({ type, key: current?.key, ...extra }) + "\n");
    }
    function show(ctx: ExtensionContext, text: string) {
        status = text;
        if (ctx.hasUI) ctx.ui.setStatus("bifrost", "Bifrost · " + text);
    }
    const model = (ctx: ExtensionContext) => ({ model: ctx.model ? modelId(ctx.model) : "", effort: pi.getThinkingLevel() });
    function enabled() {
        const tools = new Set(pi.getActiveTools());
        return required.every(t => tools.has(prefix + t));
    }
    function models(ctx: ExtensionContext) {
        // Do not copy model definitions, provider URLs, headers, settings or credentials to the bridge.
        return ctx.modelRegistry.getAvailable().slice(0,4096)
            .map(m => ({ id: modelId(m), efforts: getSupportedThinkingLevels(m) })).filter(m => m.id.length <= 200);
    }
    async function restoreModel() {
        const previous = restore;
        restore = undefined;
        try { await previous?.(); return true; }
        catch { return false; }
    }
    async function selectModel(n: Notice,ctx: ExtensionContext): Promise<string | undefined> {
        if (!n.model && !n.effort) return;
        const initial = ctx.model, previous = model(ctx);
        if (!initial) return "model";
        if ((!n.model || previous.model === n.model) && (!n.effort || previous.effort === n.effort)) return;
        if (!dedicatedChat(ctx)) return "manual";
        const next = n.model ? ctx.modelRegistry.getAvailable().find(m => modelId(m) === n.model) : initial;
        if (!next) return "model";
        const level = getSupportedThinkingLevels(next).find(l => l === n.effort);
        if (n.effort && !level) return "effort";
        if (n.model && n.model !== previous.model && !await pi.setModel(next)) return "model";
        restore = async () => {
            // Keep an explicit user change made during this turn.
            if (ctx.model?.provider !== next.provider || ctx.model?.id !== next.id) return;
            if (level && pi.getThinkingLevel() !== level) return;
            if (model(ctx).model !== previous.model && !await pi.setModel(initial)) return;
            pi.setThinkingLevel(previous.effort);
        };
        if (level) pi.setThinkingLevel(level);
        if (n.model && model(ctx).model !== n.model) return "model";
        if (n.effort && pi.getThinkingLevel() !== n.effort) return "effort";
    }
    function close() {
        active = ready = online = false;
        if (timer) clearInterval(timer);
        timer = undefined;
        socket?.destroy();
        if (server?.listening) server.close();
        server = socket = current = undefined;
    }

    async function connect(ctx: ExtensionContext, cfg = config()) {
        if (active) return;
        if (!isAbsolute(cfg.command) || !existsSync(cfg.command) || !isAbsolute(cfg.data)) return show(ctx, "check bridge.json");
        if (typeof pi.registerMcpServer !== "function") return show(ctx, "Pi MCP support required");
        const chat = ctx.sessionManager.getSessionId();
        const nonce = randomUUID().replaceAll("-", "");
        const pipe = "\\\\.\\pipe\\Bifrost-Pi-" + nonce;
        active = true;
        show(ctx, "connecting");
        server = createServer(client => {
            if (socket || !active) { client.destroy(); return; }
            socket = client;
            client.unref();
            client.on("error", () => client.destroy());
            client.once("close", () => {
                if (socket !== client) return;
                socket = undefined;
                online = ready = false;
                if (active) show(ctx, "disconnected · /reload");
            });
            createInterface({ input: client, crlfDelay: Infinity }).on("line", async line => {
                if (!active || line.length > 8192) return;
                let msg: { type: string; notice?: Notice };
                try { msg = JSON.parse(line); } catch { return; }
                if (msg.type === "conflict") return show(ctx, "already connected in another window");
                if (msg.type === "connected") {
                    online = true;
                    show(ctx, "ready");
                    try { send("models",{models:models(ctx)}); }
                    catch { show(ctx, "ready · model catalog unavailable"); }
                    return;
                }
                const n = msg.notice;
                if (!online || msg.type !== "offer" || !n || !/^HB-[a-f0-9]{32}$/.test(n.project)) return;
                if (n.workspace && !sameFolder(n.workspace, ctx.cwd)) {
                    send("refused", { key: n.key, reason: "workspace" });
                    return show(ctx, "workspace mismatch · /bifrost");
                }
                if (occupied(ctx) || current || !enabled() || !ctx.model) return send("deferred", { key:n.key });
                current = n;
                show(ctx, n.return ? "project reply" : "dispatch " + n.task);
                const reason = await selectModel(n,ctx).catch(() => "model");
                if (!active || current !== n) return;
                let failed = false;
                try {
                    if (!reason && !occupied(ctx)) {
                        pi.sendMessage({
                            customType: "bifrost", content: prompt(n), display: true, details: { key: n.key, task: n.task },
                        }, { triggerTurn: true });
                        return;
                    }
                } catch { failed = true; }
                await restoreModel();
                if (reason) { send("refused",{reason}); show(ctx,"check model / thinking level"); }
                else send("deferred");
                current = undefined;
                if (failed) show(ctx, "could not start · /reload");
            });
        });
        server.on("error", () => { close(); show(ctx, "connection failed"); });
        await once(server.listen(pipe), "listening");
        server.unref();
        pi.registerMcpServer(serverName, {
            command: cfg.command,
            args: ["--side", "pi", "--data", cfg.data, "--pi-workspace", workspacePath(ctx.cwd), "--pi-chat", chat, "--pi-pipe", nonce],
            cwd: ctx.cwd, timeout: 65,
            exposure: pi.getAllTools().some(t => t.name === "tool_search" && t.reachesTools) ? "deferred" : "direct",
            toolExposure: Object.fromEntries([...required,"work_block","work_answer","plan_targets","plan_preview",
                "plan_draft","plan_execute","plan_status"].map(t => [t,"direct"])),
            description: "Bifrost local project collaboration: receive tasks, coordinate with other agents and submit results.",
        });
        let lastState = "", lastHeartbeat = 0, attempts = 0;
        timer = setInterval(() => {
            if (!active) return;
            if (!ready && ++attempts === 60) show(ctx, "waiting for Pi MCP tools · /mcp");
            if (!socket?.writable) return;
            const available = enabled() && !!ctx.model;
            if (!ready && !available) return;
            const state = { ...model(ctx), busy: occupied(ctx) || !!current || !available };
            const signature = JSON.stringify(state);
            if (!ready || signature !== lastState || Date.now() - lastHeartbeat >= 4000) {
                send(ready ? "state" : "ready", state);
                ready = true;
                lastHeartbeat = Date.now();
                lastState = signature;
            }
        }, 300);
        timer.unref();
    }

    pi.on("session_start", async (_,ctx) => {
        if (process.platform !== "win32" || !["tui","rpc"].includes(ctx.mode) || !existsSync(configPath)) return;
        const cfg = config();
        if (dedicatedChat(ctx) || (ctx.mode === "tui" && cfg.workspaces?.some(p => sameFolder(p, ctx.cwd)))) await connect(ctx, cfg);
    });
    pi.registerCommand("bifrost", {
        description: "Connect this Pi chat to Bifrost, or show its project and session ID",
        handler: async (_,ctx) => {
            if (!active && process.platform === "win32") await connect(ctx);
            ctx.ui.notify("Bifrost · " + status + "\n" + ctx.cwd + "\n" + ctx.sessionManager.getSessionId(),"info");
        },
    });
    pi.on("before_agent_start",(event,ctx) => {
        if (online && event.messageType === "user" && /bifrost|codex|antigravity|协作|派工|执行|退回修/i.test(event.prompt)) {
            return { systemPrompt: event.systemPrompt + "\n\n" +
                "For requested cross-agent collaboration use the " + prefix + " MCP tools in this exact workspace: " + JSON.stringify(ctx.cwd) + ". " +
                "Preview the target and division with plan_targets and plan_preview. Save plan_draft with the same target and task list. " +
                "Only after explicit user confirmation (such as 执行), call the returned afterConfirmation tool and arguments. " +
                "Wait using work_next, report actual receipts and artifacts from plan_status and preserve the original owner. " +
                "Never use a terminal or UI automation to communicate with another agent." };
        }
        if (!current || event.messageType !== "custom" || event.message.customType !== "bifrost" ||
            (event.message.details as {key?:string})?.key !== current.key) return;
        send("accepted",{ ...model(ctx), workspace: workspacePath(ctx.cwd) });
        show(ctx,"received " + current.task);
    });
    pi.on("agent_start",() => { if (online) send("state",{busy:true}); });
    pi.on("tool_execution_start",(event,ctx) => {
        if (!current) return;
        const tool = event.toolName.replace(prefix, "");
        send("action",{tool});
        show(ctx,current.task + " · " + tool);
    });
    pi.on("agent_settled",async (_,ctx) => {
        const restored = await restoreModel();
        if (!online) return;
        send(current ? "settled" : "state", {busy:false});
        current = undefined;
        show(ctx,restored ? "ready" : "check restored model");
    });
    pi.on("session_shutdown",close);
}

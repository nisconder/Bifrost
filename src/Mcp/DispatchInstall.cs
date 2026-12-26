using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace HarnessBridge.Mcp;

internal static class DispatchInstall
{
    internal static void Run(string profile)
    {
        string package = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
        string adapter = Path.Combine(package,"Mcp","HarnessBridge.Mcp.exe");
        string skill = Path.Combine(package,"skills","harness-dispatch","SKILL.md");
        if (!File.Exists(adapter) || !File.Exists(skill)) throw new IOException("请从完整的 Windows 发布目录运行安装程序。");
        string settingsDir = Path.Combine(profile,".gemini","config");
        const string serviceName="harness-bridge-dispatch";
        string sidecar=Path.Combine(settingsDir,"sidecars",serviceName);
        var manifest=new AtomicTextFile(Path.Combine(sidecar,"sidecar.json"));
        var service = manifest.Original is null ? new JsonObject
        {
            ["display_name"] = "Harness Bridge Dispatch",
            ["description"] = "Dispatch approved tasks between project-matched Codex and Antigravity chats.",
            ["args"] = new JsonArray("--antigravity-sidecar"),
            ["restart_policy"] = "always"
        } : JsonNode.Parse(manifest.Original) as JsonObject;
        if (service?["args"] is not JsonArray serviceArgs || service["builtin"] is not null)
            throw new IOException("该 sidecar 名称已经被其他程序使用。");
        // Older framework-dependent installs can launch through dotnet and the adapter DLL.
        if (serviceArgs.Count>1 && string.Equals(Path.GetFileNameWithoutExtension((string?)service["command"]),"dotnet",StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName((string?)serviceArgs[0]),"HarnessBridge.Mcp.dll",StringComparison.OrdinalIgnoreCase))
            serviceArgs.RemoveAt(0);
        if (serviceArgs.Count==0 || (string?)serviceArgs[0]!="--antigravity-sidecar")
            throw new IOException("该 sidecar 名称已经被其他程序使用。");
        var sidecarOptions = LaunchOptions.Parse(serviceArgs.Skip(1).Select(arg=>arg!.GetValue<string>()).ToArray());
        string configFile = Path.Combine(settingsDir,"config.json");
        var registry=new AtomicTextFile(configFile);
        var config=string.IsNullOrWhiteSpace(registry.Original) ? new JsonObject() : JsonNode.Parse(registry.Original)!.AsObject();
        var services=(config["sidecars"]??=new JsonObject()).AsObject();
        (services[serviceName]??=new JsonObject())["enabled"]??=true;
        var style = new JsonSerializerOptions { WriteIndented=true };
        string skillDirectory=Path.Combine(profile,".agents","skills","harness-dispatch");
        var runner=new AtomicTextFile(Path.Combine(skillDirectory,"runner.json"));
        var runnerConfig=runner.Original is null ? new JsonObject() : JsonNode.Parse(runner.Original)!.AsObject();
        runnerConfig["command"] = adapter;
        if (sidecarOptions.Data is { } dataRoot) runnerConfig["dataRoot"] = dataRoot;
        else runnerConfig["dataRoot"] ??= Path.Combine(profile,"AppData","Local","HarnessBridge");
        var skillTarget=new AtomicTextFile(Path.Combine(skillDirectory,"SKILL.md"));
        if (skillTarget.Original is {} oldSkill && !oldSkill.Split('\n').Any(l => l.TrimEnd('\r')=="name: harness-dispatch"))
            throw new IOException("同名技能目录中已有其他内容。");
        string revision=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(package,"Mcp","HarnessBridge.Core.dll"))));
        string pluginSource=Path.Combine(package,"plugins","harness-bridge");
        string pluginTarget=Path.Combine(settingsDir,"plugins","harness-bridge");
        string[] pluginFiles=["hooks.json","scripts/observe.cmd","skills/harness-worker/SKILL.md","plugin.json"];
        if (pluginFiles.Any(f=>!File.Exists(Path.Combine(pluginSource,f)))) throw new IOException("发布包缺少 Antigravity 插件文件。");
        var oldPlugin=new AtomicTextFile(Path.Combine(pluginTarget,"plugin.json")).Original;
        if (Directory.Exists(pluginTarget) && (oldPlugin is null || (string?)JsonNode.Parse(oldPlugin)?["name"]!="harness-bridge"))
            throw new IOException("同名插件目录中已有其他内容。");
        // The project binding, host-approved permissions and custom routing survive an adapter upgrade.
        service["command"] = adapter;
        (service["env"]??=new JsonObject()).AsObject()["HARNESSBRIDGE_RELEASE"]=revision;
        manifest.Write(service.ToJsonString(style));
        skillTarget.Write(File.ReadAllText(skill));
        new AtomicTextFile(Path.Combine(sidecar,"adapter-path.txt")).Write(adapter+Environment.NewLine);
        // Publish the manifest last so a fresh plugin is visible only after its components are installed.
        foreach (string relative in pluginFiles)
            new AtomicTextFile(Path.Combine(pluginTarget,relative)).Write(File.ReadAllText(Path.Combine(pluginSource,relative)));
        runner.Write(runnerConfig.ToJsonString(style));
        // A running desktop may otherwise keep serving the old MCP process after the DLLs are upgraded.
        var mcpFile=new AtomicTextFile(Path.Combine(settingsDir,"mcp_config.json"));
        if (mcpFile.Original is { } oldMcp && JsonNode.Parse(oldMcp) is JsonObject mcp &&
            mcp["mcpServers"]?["harness_bridge"] is JsonObject entry &&
            string.Equals((string?)entry["command"],adapter,StringComparison.OrdinalIgnoreCase))
        {
            var env=entry["env"]??=new JsonObject();
            if ((string?)env["HARNESSBRIDGE_RELEASE"]!=revision)
            {
                env["HARNESSBRIDGE_RELEASE"]=revision;
                mcpFile.Write(mcp.ToJsonString(style)+Environment.NewLine);
            }
        }
        string backup=configFile+".before-harness-dispatch.bak";
        if (registry.Original is not null && !File.Exists(backup)) File.Copy(configFile,backup,false);
        registry.Write(config.ToJsonString(style)+Environment.NewLine);
    }
}

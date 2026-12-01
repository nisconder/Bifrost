using System.Text;
using System.Text.Json;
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
        string manifest = Path.Combine(settingsDir,"sidecars","harness-bridge-dispatch","sidecar.json");
        string? oldManifest = Read(manifest);
        var service = oldManifest is null ? new JsonObject
        {
            ["display_name"] = "Harness Bridge Dispatch",
            ["description"] = "Dispatch approved tasks between project-matched Codex and Antigravity chats.",
            ["args"] = new JsonArray("--antigravity-sidecar"),
            ["restart_policy"] = "always"
        } : JsonNode.Parse(oldManifest) as JsonObject;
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
        string? oldConfig = Read(configFile);
        var config = string.IsNullOrWhiteSpace(oldConfig) ? new JsonObject() : JsonNode.Parse(oldConfig)!.AsObject();
        config["sidecars"] ??= new JsonObject();
        var services = config["sidecars"]!.AsObject();
        services["harness-bridge-dispatch"] ??= new JsonObject();
        services["harness-bridge-dispatch"]!["enabled"] ??= true;
        var style = new JsonSerializerOptions { WriteIndented=true };
        string skillTarget = Path.Combine(profile,".agents","skills","harness-dispatch","SKILL.md");
        string runner = Path.Combine(Path.GetDirectoryName(skillTarget)!,"runner.json");
        string? oldRunner = Read(runner);
        var runnerConfig = oldRunner is null ? new JsonObject() : JsonNode.Parse(oldRunner)!.AsObject();
        runnerConfig["command"] = adapter;
        if (sidecarOptions.Data is { } dataRoot) runnerConfig["dataRoot"] = dataRoot;
        else runnerConfig["dataRoot"] ??= Path.Combine(profile,"AppData","Local","HarnessBridge");
        string? oldSkill = Read(skillTarget);
        if (oldSkill is not null && !oldSkill.Split('\n').Any(l => l.TrimEnd('\r')=="name: harness-dispatch"))
            throw new IOException("同名技能目录中已有其他内容。");
        string revision=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(package,"Mcp","HarnessBridge.Core.dll"))));
        string pluginSource=Path.Combine(package,"plugins","harness-bridge");
        string pluginTarget=Path.Combine(settingsDir,"plugins","harness-bridge");
        string[] pluginFiles=["plugin.json","hooks.json","scripts/observe.cmd","skills/harness-worker/SKILL.md"];
        if (pluginFiles.Any(f=>!File.Exists(Path.Combine(pluginSource,f)))) throw new IOException("发布包缺少 Antigravity 插件文件。");
        var oldPlugin=Read(Path.Combine(pluginTarget,"plugin.json"));
        if (Directory.Exists(pluginTarget) && (oldPlugin is null || (string?)JsonNode.Parse(oldPlugin)?["name"]!="harness-bridge"))
            throw new IOException("同名插件目录中已有其他内容。");
        // The project binding, host-approved permissions and custom routing survive an adapter upgrade.
        service["command"] = adapter;
        service["env"] ??= new JsonObject();
        service["env"]!.AsObject()["HARNESSBRIDGE_RELEASE"] = revision;
        Write(manifest,oldManifest,service.ToJsonString(style));
        Write(skillTarget,oldSkill,File.ReadAllText(skill));
        string pointer=Path.Combine(Path.GetDirectoryName(manifest)!,"adapter-path.txt");
        Write(pointer,Read(pointer),adapter+Environment.NewLine);
        // Publish the manifest last so a fresh plugin is visible only after its components are installed.
        foreach (string relative in pluginFiles.Skip(1).Append(pluginFiles[0]))
        {
            string target=Path.Combine(pluginTarget,relative);
            Write(target,Read(target),File.ReadAllText(Path.Combine(pluginSource,relative)));
        }
        Write(runner,oldRunner,runnerConfig.ToJsonString(style));
        // A running desktop may otherwise keep serving the old MCP process after the DLLs are upgraded.
        string mcpFile=Path.Combine(settingsDir,"mcp_config.json");
        if (Read(mcpFile) is { } oldMcp && JsonNode.Parse(oldMcp) is JsonObject mcp &&
            mcp["mcpServers"]?["harness_bridge"] is JsonObject entry &&
            string.Equals((string?)entry["command"],adapter,StringComparison.OrdinalIgnoreCase))
        {
            entry["env"] ??= new JsonObject();
            if ((string?)entry["env"]!["HARNESSBRIDGE_RELEASE"]!=revision)
            {
                entry["env"]!["HARNESSBRIDGE_RELEASE"]=revision;
                Write(mcpFile,oldMcp,mcp.ToJsonString(style)+Environment.NewLine);
            }
        }
        if (oldConfig is not null && !File.Exists(configFile+".before-harness-dispatch.bak"))
            File.Copy(configFile,configFile+".before-harness-dispatch.bak",false);
        Write(configFile,oldConfig,config.ToJsonString(style)+Environment.NewLine);
    }

    private static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static void Write(string path,string? expected,string body)
    {
        if (expected==body) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,body,new UTF8Encoding(false));
            if (Read(path)!=expected) throw new IOException("安装时配置已被并发修改，请重新运行安装程序。");
            if (expected is null) File.Move(temp,path);
            else File.Replace(temp,path,null);
        }
        finally { File.Delete(temp); }
    }
}

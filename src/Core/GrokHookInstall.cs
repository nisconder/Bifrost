using System.Text.Json.Nodes;

namespace HarnessBridge;

public static class GrokHookInstall
{
    private static readonly JsonDocumentOptions ParseOptions=new(){AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip};

    internal static string ProjectServer(string folder,string root)
    {
        string config=Path.Combine(folder,".cursor","mcp.json");
        if (!File.Exists(config)) throw new IOException("请先在此工程的 .cursor/mcp.json 接入 Grok 的 Bifrost MCP。");
        var servers=JsonNode.Parse(File.ReadAllText(config),documentOptions:ParseOptions)?["mcpServers"]?.AsObject();
        static string? Arg(string[] args,string flag)
        { int at=Array.IndexOf(args,flag);return at>=0 && at+1<args.Length?args[at+1]:null; }
        var matches=new List<string>();
        foreach (var item in servers??new JsonObject())
        {
            if (item.Value?["args"] is not JsonArray args) continue;
            var values=args.Select(node=>node?.ToString()??"").ToArray();
            if (Arg(values,"--side")=="grok-build" && CodexAppServer.SameFolder(Arg(values,"--data")??ProjectCoordinator.DefaultRoot,root))
                matches.Add(item.Key);
        }
        RejectStateIf(matches.Count!=1, "需要一个连接当前数据目录且使用 --side grok-build 的工程 MCP 服务。");
        string server=matches[0];
        RejectStateIf(!System.Text.RegularExpressions.Regex.IsMatch(server,@"\A[A-Za-z0-9_.-]{1,100}\z"), "工程 MCP 服务名需使用字母、数字、点、横线或下划线。");
        return server;
    }

    public static void Install(string workspace,string dataRoot,string executable,string agent)
    {
        string folder=DispatchCatalog.Folder(workspace),root=DispatchCatalog.Folder(dataRoot);
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable)) throw new IOException("找不到同一发布包的 Mcp/HarnessBridge.Mcp.exe。");
        agent=ProjectStore.Name(agent);
        string server=ProjectServer(folder,root);
        // Grok runs Windows project hooks under PowerShell. Quote each argument as a literal.
        static string Quote(string s)=>"'"+s.Replace("'","''")+"'";
        string command="& "+Quote(executable)+" --grok-hook "+string.Join(" ",new[]{folder,root,server,agent,"900"}.Select(Quote));
        var hooksFile=new AtomicTextFile(Path.Combine(folder,".cursor","hooks.json"));
        JsonObject document=hooksFile.Original is {} original ? JsonNode.Parse(original,documentOptions:ParseOptions)!.AsObject() : new(){["version"]=1};
        RejectStateIf(document["version"]?.GetValue<int>()!=1, "此 hooks.json 的版本不受支持。");
        var hooks=(document["hooks"]??=new JsonObject()).AsObject();
        foreach (string name in new[]{"workspaceOpen","sessionStart","sessionEnd","afterMCPExecution","stop"})
        {
            var list=(hooks[name]??=new JsonArray()).AsArray();
            var ours=list.OfType<JsonObject>().Where(n=>n["command"]?.ToString().Contains(" --grok-hook "+Quote(folder)+" ",StringComparison.Ordinal)==true).ToList();
            foreach (var entry in ours) list.Remove(entry);
            list.Add(new JsonObject{["command"]=command,["timeout"]=name=="stop"?915:10});
        }
        hooksFile.Write(document.ToJsonString(new(){WriteIndented=true})+Environment.NewLine,projectHook:true);
    }
}

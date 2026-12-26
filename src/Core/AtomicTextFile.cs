namespace HarnessBridge;

// Keep the exact contents used to prepare a change and compare them again just before publication.
internal sealed class AtomicTextFile(string path)
{
    private static string? Read(string file) => File.Exists(file) ? File.ReadAllText(file) : null;
    internal string? Original { get; } = Read(path);

    internal void Write(string body,bool projectHook=false)
    {
        if (Original==body) return;
        string dir=Path.GetDirectoryName(path)!;
        if (!projectHook) Directory.CreateDirectory(dir);
        Stage(dir,Path.GetFileName(path)+".",body,temp=>
        {
            if (Read(path)!=Original) throw new IOException(projectHook
                ? "hooks.json 已由其他程序更新，请重试。" : "安装时配置已被并发修改，请重新运行安装程序。");
            if (Original is null || projectHook) File.Move(temp,path,overwrite:Original is not null);
            else File.Replace(temp,path,null);
        });
    }

    // Stage beside the destination. The caller chooses create-only, rename or replacement.
    internal static void Stage(string directory,string prefix,string body,Action<string> publish)
    {
        string temp=Path.Combine(directory,prefix+Guid.NewGuid().ToString("N")+".tmp");
        try { File.WriteAllText(temp,body); publish(temp); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

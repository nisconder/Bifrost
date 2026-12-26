namespace HarnessBridge;

public sealed record Pair(string Side, string Session, string DirectoryPath, int BasePort)
{
    public string Peer => Side == "codex" ? "antigravity" : "codex";
    public Uri LocalUrl => Address(Side);
    public Uri PeerUrl => Address(Peer);
    public string DatabasePath => Path.Combine(DirectoryPath, Side + ".sqlite");
    public string CardName(string side) => $"HarnessBridge/{side}/{Session}";

    private Uri Address(string side) => new($"http://127.0.0.1:{BasePort + (side == "codex" ? 0 : 1)}/");

    public static Pair Create(string side, string session, bool demo, string? root = null, int? port = null)
    {
        RejectInputIf(side is not ("codex" or "antigravity"), "端点必须是 codex 或 antigravity。");
        session = session.Trim().Normalize();
        RejectInputIf(session.Length is < 1 or > 100 || session.Any(char.IsControl), "配对名称需要 1 至 100 个可显示字符。");
        int basePort = port ?? (demo ? 46341 : 46351);
        RejectInputIf(basePort is < 1024 or > 65534, "起始端口应在 1024 到 65534 之间。");
        var directory = Path.Combine(Path.GetFullPath(root ?? ProjectCoordinator.DefaultRoot), demo ? "demo" : "live", BridgeId.Key(session)[..32]);
        Directory.CreateDirectory(directory);
        return new Pair(side, session, directory, basePort);
    }

    public string GetKey()
    {
        var target = Path.Combine(DirectoryPath, "pair.key");
        if (!File.Exists(target))
            AtomicTextFile.Stage(DirectoryPath,"",RandomNumberGenerator.GetHexString(64),temp=>
            {
                try { File.Move(temp,target,false); }
                catch (IOException) when (File.Exists(target)) { /* A concurrent peer published its key first. */ }
            });
        var key = File.ReadAllText(target).Trim();
        if (key.Length != 64 || !key.All(Uri.IsHexDigit)) throw new InvalidDataException("配对密钥文件无效。");
        return key;
    }
}

public sealed record LaunchOptions(string? Side, string Session, string? Data, int? Port)
{
    public PiConnection? Pi { get; init; }

    public static LaunchOptions Parse(string[] args)
    {
        string? side = null, data = null;
        string? piPipe = null, piChat = null, piFolder = null;
        string session = "default";
        int? port = null;
        for (int i=0; i<args.Length; i+=2)
            switch (args.AsSpan(i))
            {
                case [var key]: throw new ArgumentException($"选项缺少参数 {key}");
                case ["--side",var host,..]: side=host; break;
                case ["--session",var name,..]: session=name; break;
                case ["--data",var root,..]: data=Path.GetFullPath(root); break;
                case ["--pi-pipe",var pipeId,..]: piPipe=pipeId; break;
                case ["--pi-chat",var chat,..]: piChat=chat; break;
                case ["--pi-workspace",var folder,..]: piFolder=folder; break;
                case ["--base-port",var number,..]: port=int.Parse(number,System.Globalization.CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"未知选项 {args[i]}");
            }
        var options = new LaunchOptions(side, session, data, port);
        if (piPipe is null && piChat is null && piFolder is null) return options;
        if (side != "pi" || piFolder is null || piChat is null || !Guid.TryParseExact(piPipe, "N", out var pipe))
            throw new ArgumentException("Pi 接入需要宿主、工作目录、会话和连接编号。");
        return options with { Pi = new PiConnection(DispatchCatalog.Folder(piFolder), PiSessions.ChatId(piChat), pipe) };
    }
}

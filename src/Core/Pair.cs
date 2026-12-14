using System.Security.Cryptography;
using System.Text;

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
        if (side is not ("codex" or "antigravity")) throw new ArgumentException("端点必须是 codex 或 antigravity。");
        session = session.Trim().Normalize();
        if (session.Length is < 1 or > 100 || session.Any(char.IsControl))
            throw new ArgumentException("配对名称需要 1 至 100 个可显示字符。");
        int basePort = port ?? (demo ? 46341 : 46351);
        if (basePort is < 1024 or > 65534) throw new ArgumentException("起始端口应在 1024 到 65534 之间。");
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(session)))[..32];
        root ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HarnessBridge");
        var directory = Path.Combine(Path.GetFullPath(root), demo ? "demo" : "live", digest);
        Directory.CreateDirectory(directory);
        return new Pair(side, session, directory, basePort);
    }

    public string GetKey()
    {
        var target = Path.Combine(DirectoryPath, "pair.key");
        if (!File.Exists(target))
        {
            var temp = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
                try { File.Move(temp, target, false); }
                catch (IOException) when (File.Exists(target)) { /* A concurrently starting peer published its key first. */ }
            }
            finally { File.Delete(temp); }
        }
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
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length) throw new ArgumentException($"选项缺少参数 {args[i]}");
            string value = args[i + 1];
            switch (args[i])
            {
                case "--side": side = value; break;
                case "--session": session = value; break;
                case "--data": data = Path.GetFullPath(value); break;
                case "--pi-pipe": piPipe = value; break;
                case "--pi-chat": piChat = value; break;
                case "--pi-workspace": piFolder = value; break;
                case "--base-port": port = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"未知选项 {args[i]}");
            }
        }
        var options = new LaunchOptions(side, session, data, port);
        if (piPipe is null && piChat is null && piFolder is null) return options;
        if (side != "pi" || piFolder is null || piChat is null || !Guid.TryParseExact(piPipe, "N", out var pipe))
            throw new ArgumentException("Pi 接入需要宿主、工作目录、会话和连接编号。");
        return options with { Pi = new PiConnection(DispatchCatalog.Folder(piFolder), PiSessions.ChatId(piChat), pipe) };
    }
}

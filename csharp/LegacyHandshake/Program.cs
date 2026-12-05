using System.Globalization;
using System.Text;
using LegacyHandshake;
using TwinCAT.Ads;

// 傳統 GVL 交握版：送一次 mover 移動命令，對照 csharp/ 的 TcRPC 版 (InvokeRpcMethod "M_MoveTo")。
// 用法：dotnet run -- <mover> <positionMm> <velocityMmS> [--netid <AmsNetId>] [--port 851] [--timeout-ms 2000] [--poll-ms 10]
// 範例：dotnet run -- 1 500 200
// 前置條件與 TcRPC 版相同：XTS 已 ready、Manual 模式 (否則 PLC 會回 bAccepted = FALSE 和原因)。

Console.OutputEncoding = Encoding.UTF8;

if (!TryParseArgs(args, out var a, out string? argError))
{
    Console.Error.WriteLine(argError);
    Console.Error.WriteLine("用法：LegacyHandshake <mover> <positionMm> <velocityMmS> [--netid <AmsNetId>] [--port 851] [--timeout-ms 2000] [--poll-ms 10]");
    return 2;
}

try
{
    using var client = new AdsClient();
    client.Connect(a.NetId is null ? AmsNetId.Local : new AmsNetId(a.NetId), a.Port);
    Console.WriteLine($"已連線 {client.Address}，PLC 狀態 {client.ReadState().AdsState}");

    using var handshake = new GvlHandshakeClient(client)
    {
        ReplyTimeoutMs = a.TimeoutMs,
        PollMs = a.PollMs,
        Log = s => Console.WriteLine("  " + s),
    };

    var reply = handshake.MoveTo(a.Mover, a.PositionMm, a.VelocityMmS);
    Console.WriteLine(reply.Accepted
        ? $"PLC 接受：{reply.Msg}"
        : $"PLC 拒絕：{reply.Msg}");
    return reply.Accepted ? 0 : 1;
}
catch (HandshakeTimeoutException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine("檢查：PLC 是否在 Run、MAIN 是否有呼叫 fbGvlHandshake、是否有其他上位同時在寫 GVL_Handshake。");
    return 3;
}
catch (AdsErrorException ex)
{
    Console.Error.WriteLine($"ADS 錯誤 {ex.ErrorCode}：{ex.Message}");
    return 4;
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 4;
}

static bool TryParseArgs(string[] args, out CliArgs result, out string? error)
{
    result = new CliArgs();
    error = null;
    var positional = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        string? Next() => i + 1 < args.Length ? args[++i] : null;
        switch (args[i])
        {
            case "--netid":
                result = result with { NetId = Next() };
                break;
            case "--port":
                if (!int.TryParse(Next(), out int port)) { error = "--port 要整數"; return false; }
                result = result with { Port = port };
                break;
            case "--timeout-ms":
                if (!int.TryParse(Next(), out int timeout) || timeout <= 0) { error = "--timeout-ms 要正整數"; return false; }
                result = result with { TimeoutMs = timeout };
                break;
            case "--poll-ms":
                if (!int.TryParse(Next(), out int poll) || poll <= 0) { error = "--poll-ms 要正整數"; return false; }
                result = result with { PollMs = poll };
                break;
            default:
                positional.Add(args[i]);
                break;
        }
    }
    if (positional.Count != 3)
    {
        error = "要 3 個參數：mover、position (mm)、velocity (mm/s)";
        return false;
    }
    // 範圍檢查交給 PLC (M_MoveTo)，這裡只擋型別轉不過去的值：UINT 放不下的數字寫進去會變成別的 mover
    if (!ushort.TryParse(positional[0], out ushort mover)
        || !double.TryParse(positional[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double pos)
        || !double.TryParse(positional[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double vel))
    {
        error = "mover 要 0..65535 的整數，position / velocity 要數字";
        return false;
    }
    result = result with { Mover = mover, PositionMm = pos, VelocityMmS = vel };
    return true;
}

internal sealed record CliArgs
{
    public string? NetId { get; init; }
    public int Port { get; init; } = 851;
    public int TimeoutMs { get; init; } = 2000;
    public int PollMs { get; init; } = 10;
    public ushort Mover { get; init; }
    public double PositionMm { get; init; }
    public double VelocityMmS { get; init; }
}

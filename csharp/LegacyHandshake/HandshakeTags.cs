namespace LegacyHandshake;

/// <summary>
/// PLC 變數表：GVL_Handshake 的 symbol 名稱。
/// 傳統交握靠「兩邊名稱、型別、寫入者都對上」才會動，所以全部集中在這裡；
/// PLC 改了任何一個名稱或型別，這張表要跟著改，否則執行時才會發現 (ADS 0x710 symbol not found)。
/// 型別對照寫在每一行，C# 端讀寫時要用同樣的 .NET 型別。
/// </summary>
internal static class HandshakeTags
{
    private const string Gvl = "GVL_Handshake.";

    // ---------- 命令區：C# 寫，PLC 只讀 ----------

    /// <summary>BOOL → bool。上升沿觸發一次移動命令；讀完回覆後寫回 FALSE。</summary>
    public const string Execute = Gvl + "bExecute";

    /// <summary>UINT → ushort。mover 編號 1..4。</summary>
    public const string Mover = Gvl + "nMover";

    /// <summary>LREAL → double。目標環上位置 (mm)。</summary>
    public const string Position = Gvl + "fPosition";

    /// <summary>LREAL → double。速度 (mm/s)。</summary>
    public const string Velocity = Gvl + "fVelocity";

    // ---------- 回覆區：PLC 寫，C# 只讀 ----------

    /// <summary>BOOL → bool。TRUE = bAccepted、sMsg 已是這次命令的結果。</summary>
    public const string ReplyReady = Gvl + "bReplyReady";

    /// <summary>BOOL → bool。TRUE = PLC 接受移動命令 (不代表已到位)。</summary>
    public const string Accepted = Gvl + "bAccepted";

    /// <summary>STRING (= STRING(80)) → string。接受或拒絕原因。</summary>
    public const string Msg = Gvl + "sMsg";

    /// <summary>PLC 端 STRING 預設長度 80 字元 (不含結尾 0)。</summary>
    public const int MsgLength = 80;

    /// <summary>全部 symbol，啟動時一次建 handle，名稱打錯在這一步就會失敗。</summary>
    public static readonly string[] All = { Execute, Mover, Position, Velocity, ReplyReady, Accepted, Msg };
}

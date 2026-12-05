using System.Diagnostics;
using System.Text;
using TwinCAT.Ads;

namespace LegacyHandshake;

/// <summary>一次交握的結果。</summary>
/// <param name="Accepted">GVL_Handshake.bAccepted</param>
/// <param name="Msg">GVL_Handshake.sMsg</param>
/// <param name="ReplyMs">從寫 bExecute := TRUE 到看到 bReplyReady 的時間 (ms，牆鐘)</param>
internal sealed record HandshakeReply(bool Accepted, string Msg, long ReplyMs);

/// <summary>交握某一步等不到 PLC 回應。</summary>
internal sealed class HandshakeTimeoutException(string step, int timeoutMs)
    : Exception($"交握逾時：{step} 等了 {timeoutMs} ms PLC 仍未回應")
{
    public string Step { get; } = step;
}

/// <summary>
/// GVL_Handshake 的 C# 端：用變數 handle 依名稱讀寫，一次走完一輪交握。
///
/// 一輪交握：
/// 1. 確認上一輪已收尾 (bReplyReady = FALSE)，沒收尾就先補寫 bExecute := FALSE 等它清掉
/// 2. 寫 nMover、fPosition、fVelocity，最後寫 bExecute := TRUE
/// 3. 輪詢 bReplyReady 直到 TRUE (有 deadline)
/// 4. 讀 bAccepted、sMsg
/// 5. 寫 bExecute := FALSE，等 bReplyReady 清掉 (有 deadline)
///
/// 第 3、4 步失敗時仍會寫 bExecute := FALSE，不把 PLC 留在 bExecute = TRUE 的狀態。
/// 同一個 GVL 只能有一個上位在交握；這個類別本身不是 thread-safe。
/// </summary>
internal sealed class GvlHandshakeClient : IDisposable
{
    private readonly AdsClient _client;
    private readonly Dictionary<string, uint> _handles = new();

    /// <summary>等 bReplyReady 變 TRUE / 清掉的上限 (ms，牆鐘)。</summary>
    public int ReplyTimeoutMs { get; init; } = 2000;

    /// <summary>輪詢間隔 (ms)。PLC task 10 ms，再短也只是多打幾次 ADS。</summary>
    public int PollMs { get; init; } = 10;

    /// <summary>每一步的過程訊息；null = 不印。</summary>
    public Action<string>? Log { get; init; }

    public GvlHandshakeClient(AdsClient client)
    {
        _client = client;
        // 先把所有 symbol 建好 handle：名稱對不上就在連線時失敗，不會做到一半才發現
        foreach (string name in HandshakeTags.All)
        {
            try
            {
                _handles[name] = _client.CreateVariableHandle(name);
            }
            catch (AdsErrorException ex)
            {
                Dispose();
                throw new InvalidOperationException(
                    $"建立變數 handle 失敗：{name} ({ex.ErrorCode})。PLC 程式是否已含 GVL_Handshake？", ex);
            }
        }
    }

    /// <summary>送一次移動命令，回傳 PLC 的判定。到位與否不在這裡等。</summary>
    public HandshakeReply MoveTo(ushort mover, double positionMm, double velocityMmS)
    {
        // 1. 上一輪沒收尾 (例如上次程式中途被關) 就先收尾，否則 PLC 看不到這次的上升沿
        if (Read<bool>(HandshakeTags.ReplyReady) || Read<bool>(HandshakeTags.Execute))
        {
            Log?.Invoke("上一輪交握未收尾，先寫 bExecute := FALSE");
            Write(HandshakeTags.Execute, false);
            WaitFor(HandshakeTags.ReplyReady, expected: false, "收尾上一輪 (等 bReplyReady 清掉)");
        }

        // 2. 參數先寫，bExecute 最後寫：PLC 在上升沿那一個 cycle 才讀參數
        Write(HandshakeTags.Mover, mover);
        Write(HandshakeTags.Position, positionMm);
        Write(HandshakeTags.Velocity, velocityMmS);
        Log?.Invoke($"寫參數 nMover={mover} fPosition={positionMm} fVelocity={velocityMmS}");

        var sw = Stopwatch.StartNew();
        Write(HandshakeTags.Execute, true);
        Log?.Invoke("寫 bExecute := TRUE，等 bReplyReady");

        HandshakeReply reply;
        try
        {
            // 3. 等 PLC 回覆
            WaitFor(HandshakeTags.ReplyReady, expected: true, "等回覆 (bReplyReady = TRUE)");
            long replyMs = sw.ElapsedMilliseconds;

            // 4. bReplyReady 之後才讀結果：PLC 先寫結果再設 bReplyReady
            bool accepted = Read<bool>(HandshakeTags.Accepted);
            string msg = ReadMsg();
            Log?.Invoke($"bReplyReady = TRUE ({replyMs} ms)，bAccepted={accepted} sMsg='{msg}'");
            reply = new HandshakeReply(accepted, msg, replyMs);
        }
        catch
        {
            // PLC 沒回或讀失敗：盡量把 bExecute 拉回 FALSE 再往上丟原本的錯誤，不再等 bReplyReady
            TryReleaseExecute();
            throw;
        }

        // 5. 收尾
        Write(HandshakeTags.Execute, false);
        Log?.Invoke("寫 bExecute := FALSE，等 bReplyReady 清掉");
        WaitFor(HandshakeTags.ReplyReady, expected: false, "收尾 (等 bReplyReady 清掉)");
        Log?.Invoke("交握結束");
        return reply;
    }

    private void TryReleaseExecute()
    {
        try
        {
            Write(HandshakeTags.Execute, false);
            Log?.Invoke("交握失敗，已寫 bExecute := FALSE");
        }
        catch (AdsErrorException ex)
        {
            Log?.Invoke($"交握失敗，bExecute := FALSE 也寫不進去 ({ex.ErrorCode})；下次交握第 1 步會再收尾");
        }
    }

    /// <summary>輪詢 bool 變數直到等於 expected；超過 ReplyTimeoutMs 丟 HandshakeTimeoutException。</summary>
    private void WaitFor(string name, bool expected, string step)
    {
        var sw = Stopwatch.StartNew();
        while (Read<bool>(name) != expected)
        {
            if (sw.ElapsedMilliseconds >= ReplyTimeoutMs)
            {
                throw new HandshakeTimeoutException(step, ReplyTimeoutMs);
            }
            Thread.Sleep(PollMs);
        }
    }

    private T Read<T>(string name) where T : struct => (T)_client.ReadAny(_handles[name], typeof(T));

    private string ReadMsg() =>
        _client.ReadAnyString(_handles[HandshakeTags.Msg], HandshakeTags.MsgLength, Encoding.Latin1);

    private void Write(string name, object value) => _client.WriteAny(_handles[name], value);

    public void Dispose()
    {
        foreach (uint handle in _handles.Values)
        {
            try
            {
                _client.DeleteVariableHandle(handle);
            }
            catch (AdsErrorException)
            {
                // 連線已斷時 handle 隨 PLC 端 session 一起失效，不用處理
            }
        }
        _handles.Clear();
    }
}

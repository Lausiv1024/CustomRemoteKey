using System.Collections.Generic;

namespace CustomRemoteKey.Ble;

/// <summary>
/// 接続ごとの重複判定と並べ替え。呼び出し側がGateと処理の鎖で直列化する。
/// 時間待ちやBluetooth APIには依存せず、期限到来はSkipGapで通知する。
/// </summary>
internal class ControlReceiveState
{
    const int ReplayWindowSize = 64;
    public ulong HighestReceivedCounter { get; set; }
    // bit n は最高カウンタのn個前を既に受信したことを表す。
    public ulong ReceivedWindow { get; set; }
    // 0は未受信。最初に届いたフレームを開始位置とする。
    public ulong NextExpected { get; set; }
    public SortedDictionary<ulong, byte[]> Pending { get; } = new();

    internal bool Enqueue(ulong counter, byte[] frame, List<byte[]> ready, int capacity, out ulong lost)
    {
        lost = 0;
        if (NextExpected == 0) NextExpected = counter;
        if (counter < NextExpected) return false;
        Pending[counter] = frame;
        DrainPending(ready);
        if (Pending.Count >= capacity) lost = SkipGap(ready);
        return true;
    }

    /// <summary>認証タグを検証した後に呼ぶ。未検証のカウンタで窓を進めない。</summary>
    internal bool AcceptCounter(ulong counter)
    {
        if (counter == 0) return false;
        if (counter > HighestReceivedCounter)
        {
            ulong ahead = counter - HighestReceivedCounter;
            ReceivedWindow = ahead >= ReplayWindowSize ? 0UL : ReceivedWindow << (int)ahead;
            ReceivedWindow |= 1UL;
            HighestReceivedCounter = counter;
            return true;
        }
        ulong back = HighestReceivedCounter - counter;
        if (back >= ReplayWindowSize) return false;
        ulong bit = 1UL << (int)back;
        if ((ReceivedWindow & bit) != 0) return false;
        ReceivedWindow |= bit;
        return true;
    }

    /// <summary>連続している分だけ取り出し、穴があれば止まる。</summary>
    internal void DrainPending(List<byte[]> into)
    {
        while (Pending.TryGetValue(NextExpected, out var next))
        {
            Pending.Remove(NextExpected);
            into.Add(next);
            NextExpected++;
        }
    }

    /// <summary>期限切れまたは容量到達時、最も若い待機フレームまで穴を飛ばす。</summary>
    internal ulong SkipGap(List<byte[]> into)
    {
        ulong first = 0;
        foreach (var key in Pending.Keys) { first = key; break; }
        if (first == 0) return 0;
        ulong lost = first - NextExpected;
        NextExpected = first;
        DrainPending(into);
        return lost;
    }
}

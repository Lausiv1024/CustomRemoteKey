using System.Buffers.Binary;

namespace Phone.Ble.Security;

/// <summary>
/// ペアリング v5 の鍵を Auth で分割して運ぶための枠 (スマホ側)。
/// PC 側 (CustomRemoteKey/Ble/Security/PairingTransfer.cs) と必ず揃えること。
///
///   PAIR_KEY_READ   [0x08][offset]                 Phone -> PC
///   PAIR_KEY_CHUNK  [0x09][offset][total][data]    PC -> Phone
///   PAIR_UPLOAD     [0x0A][offset][total][data]    Phone -> PC
///   PAIR_UPLOAD_ACK [0x0B][次の offset]            PC -> Phone
///
/// offset / total はビッグエンディアン 2 バイト。
/// BLE 層に依存させていないのは、回帰テストからこのファイルだけを読み込むため。
/// </summary>
internal static class PairingTransfer
{
    public const byte OpKeyRead = 0x08;
    public const byte OpKeyChunk = 0x09;
    public const byte OpUpload = 0x0A;
    public const byte OpUploadAck = 0x0B;

    /// <summary>opcode + offset + total。</summary>
    public const int ChunkHeaderSize = 5;

    public const int UploadAckLength = 3;

    /// <summary>ATT のヘッダ (opcode + handle)。</summary>
    const int AttHeaderBytes = 3;

    /// <summary>
    /// 断片の計算に使う MTU の上限。ATT の値の上限 (512B) ぎりぎりまで載せず、
    /// スマホが要求している MTU 247 に揃える。Pixel 7a の実測 MTU は 517 で、
    /// そのまま使うと枠がちょうど 512B になり、Windows の Notify がその境界で
    /// 正しく動くかは確かめていないため。往復が 6 回程度に増えるだけで済む。
    /// </summary>
    const int MaxEffectiveMtu = 247;

    /// <summary>
    /// MTU から 1 断片に載せられるデータの長さを出す。
    /// PC 側と同じ式なので、どちら向きでも MTU-3 を超えない。
    /// </summary>
    public static int ChunkCapacity(int mtu)
    {
        int pdu = Math.Min(mtu, MaxEffectiveMtu);
        return Math.Max(1, pdu - AttHeaderBytes - ChunkHeaderSize);
    }

    public static byte[] KeyRead(int offset)
    {
        var frame = new byte[3];
        frame[0] = OpKeyRead;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1, 2), (ushort)offset);
        return frame;
    }

    /// <summary>
    /// PAIR_KEY_CHUNK を読む。**応答の offset が要求した値と一致しなければ false。**
    /// 待ち受けは opcode でしか応答を絞っていないので、ここで取り違えを弾く。
    /// </summary>
    public static bool TryParseKeyChunk(byte[] frame, int expectedOffset, int expectedTotal, out byte[] chunk)
    {
        chunk = null;
        if (frame is null || frame.Length <= ChunkHeaderSize || frame[0] != OpKeyChunk) return false;

        int offset = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1, 2));
        int total = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(3, 2));
        if (offset != expectedOffset || total != expectedTotal) return false;
        if (frame.Length - ChunkHeaderSize > total - offset) return false;

        chunk = frame[ChunkHeaderSize..];
        return true;
    }

    /// <summary>
    /// <paramref name="payload"/> の <paramref name="offset"/> からを PAIR_UPLOAD の断片にする。
    /// 次の offset は offset + (戻り値の長さ - <see cref="ChunkHeaderSize"/>)。
    /// </summary>
    public static byte[] Upload(byte[] payload, int offset, int capacity)
    {
        if (payload is null || payload.Length > ushort.MaxValue) throw new ArgumentException(nameof(payload));
        if (offset < 0 || offset >= payload.Length) throw new ArgumentOutOfRangeException(nameof(offset));

        int length = Math.Min(Math.Max(1, capacity), payload.Length - offset);
        var frame = new byte[ChunkHeaderSize + length];
        frame[0] = OpUpload;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1, 2), (ushort)offset);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3, 2), (ushort)payload.Length);
        Array.Copy(payload, offset, frame, ChunkHeaderSize, length);
        return frame;
    }

    /// <summary>PAIR_UPLOAD_ACK を読む。PC が次に欲しい offset を返す。</summary>
    public static bool TryParseUploadAck(byte[] frame, out int nextOffset)
    {
        nextOffset = 0;
        if (frame is null || frame.Length != UploadAckLength || frame[0] != OpUploadAck) return false;
        nextOffset = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1, 2));
        return true;
    }
}

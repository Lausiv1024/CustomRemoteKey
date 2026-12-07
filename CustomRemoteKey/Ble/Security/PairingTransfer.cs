using System;
using System.Buffers.Binary;

namespace CustomRemoteKey.Ble.Security;

/// <summary>
/// ペアリング v5 の鍵を Auth で分割して運ぶための枠 (PC 側)。
/// スマホ側 (Phone/Ble/Security/PairingTransfer.cs) と必ず揃えること。
///
/// ML-KEM-768 の公開鍵 (1184B) も暗号文 (1088B) も 1 PDU に載らない。ATT の値は 512B が
/// 上限なので、long write や長い Notify にも頼らず、毎回 MTU-3 に収まる断片にする。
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

    public const int KeyReadLength = 3;
    public const int UploadAckLength = 3;

    /// <summary>ATT の通知ヘッダ (opcode + handle)。</summary>
    const int AttHeaderBytes = 3;

    /// <summary>
    /// 断片の計算に使う MTU の上限。ATT の値の上限 (512B) ぎりぎりまで載せず、
    /// スマホが要求している MTU 247 に揃える。Pixel 7a の実測 MTU は 517 で、
    /// そのまま使うと枠がちょうど 512B になり、Windows の Notify がその境界で
    /// 正しく動くかは確かめていないため。往復が 6 回程度に増えるだけで済む。
    /// </summary>
    const int MaxEffectiveMtu = 247;

    /// <summary>スマホが名乗る端末名の上限。スマホ側は 48 バイトに切って送ってくる。</summary>
    public const int MaxDeviceNameBytes = 64;

    /// <summary>スマホから受け取る束 (PhoneKeyBundle || 端末名) の長さの範囲。</summary>
    public const int MinUploadLength = CrkCrypto.PhoneKeyBundleSize;
    public const int MaxUploadLength = CrkCrypto.PhoneKeyBundleSize + MaxDeviceNameBytes;

    /// <summary>
    /// MTU から 1 断片に載せられるデータの長さを出す。MTU 23 でも 15 バイトは載るので、
    /// 回数が増えるだけで必ず進む。
    /// </summary>
    public static int ChunkCapacity(int maxPduSize)
    {
        int pdu = Math.Min(maxPduSize, MaxEffectiveMtu);
        return Math.Max(1, pdu - AttHeaderBytes - ChunkHeaderSize);
    }

    /// <summary>PAIR_KEY_READ を読む。長さが違えば false。</summary>
    public static bool TryParseKeyRead(byte[] data, out int offset)
    {
        offset = 0;
        if (data == null || data.Length != KeyReadLength || data[0] != OpKeyRead) return false;
        offset = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(1, 2));
        return true;
    }

    /// <summary>
    /// <paramref name="source"/> の <paramref name="offset"/> からの断片を PAIR_KEY_CHUNK にする。
    /// offset が範囲外なら null (相手の要求が不正)。
    /// </summary>
    public static byte[] BuildKeyChunk(byte[] source, int offset, int capacity)
    {
        if (source == null || source.Length > ushort.MaxValue) throw new ArgumentException(nameof(source));
        if (offset < 0 || offset >= source.Length || capacity < 1) return null;

        int length = Math.Min(capacity, source.Length - offset);
        var frame = new byte[ChunkHeaderSize + length];
        frame[0] = OpKeyChunk;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1, 2), (ushort)offset);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3, 2), (ushort)source.Length);
        Array.Copy(source, offset, frame, ChunkHeaderSize, length);
        return frame;
    }

    /// <summary>PAIR_UPLOAD を読む。ヘッダが欠けている・データが空なら false。</summary>
    public static bool TryParseUpload(byte[] data, out int offset, out int total, out byte[] chunk)
    {
        offset = total = 0;
        chunk = null;
        if (data == null || data.Length <= ChunkHeaderSize || data[0] != OpUpload) return false;

        offset = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(1, 2));
        total = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(3, 2));
        chunk = data.AsSpan(ChunkHeaderSize).ToArray();
        return true;
    }

    public static byte[] BuildUploadAck(int nextOffset)
    {
        var frame = new byte[UploadAckLength];
        frame[0] = OpUploadAck;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1, 2), (ushort)nextOffset);
        return frame;
    }

    /// <summary>
    /// 端末名を取り出す。PhoneKeyBundle の後ろに付いている UTF-8。無ければ null。
    /// </summary>
    public static string ExtractDeviceName(byte[] upload)
    {
        int length = upload.Length - CrkCrypto.PhoneKeyBundleSize;
        return length > 0
            ? System.Text.Encoding.UTF8.GetString(upload, CrkCrypto.PhoneKeyBundleSize, length)
            : null;
    }
}

/// <summary>
/// 分割して届く PAIR_UPLOAD を組み立て直す。**中身は未認証の入力として扱う。**
///
///   - offset 0 の断片で新しく始める (それまでの途中経過は捨てる)
///   - total は最初の断片で決め、範囲外なら拒否。途中で変わったら拒否
///   - offset は前の断片の続きでなければ拒否 (飛ばし・重複・巻き戻しを許さない)
///
/// 拒否したら途中経過を捨てる。スマホは最初からやり直すことになる。
/// スレッドセーフではないので、呼び出し側でロックすること。
/// </summary>
internal sealed class PairingUploadAssembler
{
    public enum Result
    {
        /// <summary>受け取った。まだ続きがある。</summary>
        Partial,

        /// <summary>全部揃った。<see cref="Completed"/> で取り出せる。</summary>
        Complete,

        /// <summary>不正な断片。途中経過は捨てた。</summary>
        Rejected,
    }

    readonly int _minLength;
    readonly int _maxLength;
    byte[] _buffer;
    int _received;

    public PairingUploadAssembler(int minLength, int maxLength)
    {
        _minLength = minLength;
        _maxLength = maxLength;
    }

    /// <summary>次に受け取るべき offset。</summary>
    public int Received => _received;

    /// <summary>揃った束。<see cref="Accept"/> が Complete を返したときだけ有効。</summary>
    public byte[] Completed { get; private set; }

    public Result Accept(int offset, int total, byte[] chunk)
    {
        Completed = null;

        if (chunk == null || chunk.Length == 0) return Reject();

        if (offset == 0)
        {
            if (total < _minLength || total > _maxLength) return Reject();
            Clear();
            _buffer = new byte[total];
        }
        else if (_buffer == null || total != _buffer.Length || offset != _received)
        {
            return Reject();
        }

        if (chunk.Length > _buffer.Length - _received) return Reject();

        Array.Copy(chunk, 0, _buffer, _received, chunk.Length);
        _received += chunk.Length;

        if (_received < _buffer.Length) return Result.Partial;

        Completed = _buffer;
        _buffer = null;
        _received = 0;
        return Result.Complete;
    }

    /// <summary>途中経過を捨てる。ペアリングの終了・切断・やり直しのたびに呼ぶ。</summary>
    public void Clear()
    {
        if (_buffer != null) Array.Clear(_buffer, 0, _buffer.Length);
        _buffer = null;
        _received = 0;
        Completed = null;
    }

    Result Reject()
    {
        Clear();
        return Result.Rejected;
    }
}

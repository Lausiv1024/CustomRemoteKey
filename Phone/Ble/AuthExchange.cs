namespace Phone.Ble;

/// <summary>送信と応答待ちの全体に期限を適用する認証交換。</summary>
internal static class AuthExchange
{
    public static async Task<byte[]> RunAsync(
        Func<CancellationToken, Task> write, Task<byte[]> response,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        await write(deadline.Token).WaitAsync(deadline.Token);
        return await response.WaitAsync(deadline.Token);
    }
}

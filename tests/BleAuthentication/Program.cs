using Phone.Ble;

int passed = 0, failed = 0;
async Task Test(string name, Func<Task> test)
{
    try { await test().WaitAsync(TimeSpan.FromSeconds(5)); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
async Task ExpectCancellation(Task task)
{
    try { await task; }
    catch (OperationCanceledException) { return; }
    throw new Exception("認証待ちがキャンセルされなかった");
}
var timeout = TimeSpan.FromMilliseconds(100);
await Test("write pending without ACK is bounded even when transport ignores cancellation", async () =>
{
    var write = new TaskCompletionSource();
    var response = new TaskCompletionSource<byte[]>();
    await ExpectCancellation(AuthExchange.RunAsync(_ => write.Task, response.Task, timeout, default));
});
await Test("missing response after successful write is bounded", async () =>
{
    var response = new TaskCompletionSource<byte[]>();
    await ExpectCancellation(AuthExchange.RunAsync(_ => Task.CompletedTask, response.Task, timeout, default));
});
await Test("response arriving before write completion is retained", async () =>
{
    var response = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
    var result = await AuthExchange.RunAsync(async _ =>
    {
        response.SetResult([4, 1, 2, 3]);
        await Task.Yield();
    }, response.Task, TimeSpan.FromSeconds(2), default);
    if (!result.SequenceEqual(new byte[] { 4, 1, 2, 3 })) throw new Exception("応答が失われた");
});
await Test("caller cancellation interrupts pending write", async () =>
{
    using var cancel = new CancellationTokenSource();
    var write = new TaskCompletionSource();
    var response = new TaskCompletionSource<byte[]>();
    var operation = AuthExchange.RunAsync(_ => write.Task, response.Task, TimeSpan.FromSeconds(10), cancel.Token);
    cancel.Cancel();
    await ExpectCancellation(operation);
});
await Test("transport error propagates for reconnect instead of reporting success", async () =>
{
    try
    {
        await AuthExchange.RunAsync(_ => Task.FromException(new IOException("write failed")),
            Task.FromResult(new byte[] { 4 }), timeout, default);
    }
    catch (IOException) { return; }
    throw new Exception("送信失敗が隠された");
});
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

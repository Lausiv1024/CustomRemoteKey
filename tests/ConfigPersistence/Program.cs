using CustomRemoteKey.Model;

var root = Path.Combine(Path.GetTempPath(), "CrkPersistence-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var path = Path.Combine(root, "config.json");
int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("PASS: " + name);
    checks++;
}
try
{
    Check(AtomicConfigFile.Write(path, "first 日本語").Success, "Initial save");
    Check(File.ReadAllText(path) == "first 日本語", "UTF-8 round trip");
    Check(AtomicConfigFile.Write(path, "second").Success, "Replace existing file");
    Check(File.ReadAllText(path + ".bak") == "first 日本語", "Previous version backup");
    using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        var failure = AtomicConfigFile.Write(path, "unsaved edit");
        Check(!failure.Success && !string.IsNullOrWhiteSpace(failure.Error), "Locked file reports failure");
    }
    Check(File.ReadAllText(path) == "second", "Failed replacement preserves original");
    Check(File.ReadAllText(path + ".bak") == "first 日本語", "Failed replacement preserves backup");
    Check(Directory.GetFiles(root, "*.tmp").Length == 0, "Temporary files cleaned after failure");
    Check(AtomicConfigFile.Write(path, "latest edit").Success, "Retry after lock released");
    Check(File.ReadAllText(path) == "latest edit", "Retry writes latest edit");
    Check(File.ReadAllText(path + ".bak") == "second", "Backup rotates one generation");
    File.SetAttributes(path, FileAttributes.ReadOnly);
    try
    {
        Check(!AtomicConfigFile.Write(path, "must not replace").Success, "Read-only target reports failure");
        Check(File.ReadAllText(path) == "latest edit", "Read-only failure preserves original");
    }
    finally { File.SetAttributes(path, FileAttributes.Normal); }
    var blocked = Path.Combine(root, "blocked");
    File.WriteAllText(blocked, "file, not directory");
    Check(!AtomicConfigFile.Write(Path.Combine(blocked, "config.json"), "x").Success, "Invalid destination reports failure");
    Check(await SaveBeforeExit.ConfirmAsync(() => true,
        () => throw new Exception("Should not prompt")), "Saved config exits without prompt");
    Check(!await SaveBeforeExit.ConfirmAsync(() => false,
        () => Task.FromResult(SaveFailureChoice.Cancel)), "Cancel prevents shutdown");
    Check(await SaveBeforeExit.ConfirmAsync(() => false,
        () => Task.FromResult(SaveFailureChoice.Discard)), "Explicit discard permits shutdown");
    int attempts = 0;
    Check(await SaveBeforeExit.ConfirmAsync(() => ++attempts == 2,
        () => Task.FromResult(SaveFailureChoice.Retry)) && attempts == 2,
        "Retry saves again before shutdown");
    int prompts = 0;
    Check(!await SaveBeforeExit.ConfirmAsync(() => false,
        () => Task.FromResult(++prompts == 1 ? SaveFailureChoice.Retry : SaveFailureChoice.Cancel))
        && prompts == 2, "Repeated failure remains cancellable");
    var decision = new TaskCompletionSource<SaveFailureChoice>();
    var pendingExit = SaveBeforeExit.ConfirmAsync(() => false, () => decision.Task);
    Check(!pendingExit.IsCompleted, "Shutdown waits for user decision");
    decision.SetResult(SaveFailureChoice.Cancel);
    Check(!await pendingExit, "Pending cancellation prevents shutdown");
    Console.WriteLine($"{checks} checks passed.");
}
finally
{
    // Only delete the unique directory created by this test.
    if (Path.GetDirectoryName(root) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar))
        throw new Exception("Unexpected test directory");
    Directory.Delete(root, true);
}

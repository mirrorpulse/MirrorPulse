using CfSharp;
using MirrorPulse.CfSharp.CrashProbe;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;

if (args is ["--desktop-upgrade-credential", var mode, var key] && Guid.TryParseExact(key, "D", out var fixtureId))
{
    if (Environment.UserName != "MpTestUser" || mode is not ("seed" or "read")) return 2;
    var upgradeStore = MirrorPulse.Core.Security.EditionCredentialStore.ForDataRoot(MirrorPulse.Core.ProductInfo.Edition.DataDirectory);
    var reference = new CredentialReference(key, CredentialKind.Password, "example.upgrade", CredentialScope.CurrentUser, DateTimeOffset.UtcNow);
    using var existing = await upgradeStore.TryGetAsync(reference);
    if (mode == "read")
        return existing is not null && existing.Value.Span.SequenceEqual(fixtureId.ToByteArray()) ? 0 : 1;
    if (existing is not null) return 2;
    await upgradeStore.SaveAsync(reference, fixtureId.ToByteArray());
    return 0;
}

if (args is ["--desktop-toast", var idText] && Guid.TryParse(idText, out var conflict))
{
    var history = Windows.UI.Notifications.ToastNotificationManager.History;
    for (int attempt = 0; attempt < 30; attempt++)
    {
        var notice = history.GetHistory("MirrorPulse.Desktop").FirstOrDefault(t => t.Tag == conflict.ToString("N"));
        if (notice is not null)
        {
            var toast = notice.Content.DocumentElement;
            return toast.GetAttribute("activationType") == "protocol" &&
                toast.GetAttribute("launch") == $"mirrorpulse-standard://conflict/{conflict:D}" ? 0 : 1;
        }
        await Task.Delay(500);
    }
    Console.Error.WriteLine("Conflict was absent from the Windows toast history.");
    return 1;
}

if (args is ["--desktop-authorization-package", var authorizationDirectory, var fixtureLogo])
{
    await DesktopAuthorizationProbe.BuildPackageAsync(authorizationDirectory, fixtureLogo);
    return 0;
}

if (args is ["--desktop-authorization-finish", var authorizationSync, var authorizationData, var first, var second])
{
    try
    {
        var authorizationPaths = new MirrorPulseStoragePaths(authorizationSync, authorizationData);
        await DesktopAuthorizationProbe.FinishAsync(authorizationPaths, InstallId.Parse(first), second);
        return 0;
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Desktop authorization fixture failed: {error.GetType().Name}, HRESULT {error.HResult:X8}.");
        return 1;
    }
}

if (args is ["--edition-handlers", var handlerEdition, var packageFamily, var expectation])
{
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) || expectation is not ("present" or "absent")) return 2;
    return EditionShellRegistrationProbe.CheckHandlers(handlerEdition, packageFamily, expectation == "present");
}

if (args is ["--edition-shell-registration", var edition, var action])
{
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) || action is not ("read" or "unregister" or "icon")) return 2;
    try { return EditionShellRegistrationProbe.Run(edition, action == "unregister", action == "icon"); }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Edition Shell verification failed: {error.GetType().Name}, HRESULT {error.HResult:X8}.");
        return 1;
    }
}

if (args is ["--seed-partial-edition-removal" or "--inspect-partial-edition-removal", var fixtureDirectory])
{
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) return 2;
    try { return await InstalledRemovalPartialProbe.RunAsync(fixtureDirectory, args[0] == "--inspect-partial-edition-removal"); }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Partial removal fixture failed: {error.GetType().Name}, HRESULT {error.HResult:X8}.");
        return 1;
    }
}

if (args.Length == 2 && args[0] == "--inspect-placeholder-visibility")
{
    try { return await PlaceholderVisibilityProbe.RunAsync(args[1]); }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Placeholder inspection failed: {error.GetType().Name}, HRESULT {error.HResult:X8}.");
        return 1;
    }
}

if (args.Length == 3 && args[0] == "--resume-keep-remote")
{
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) ||
        !Guid.TryParseExact(args[2], "D", out Guid commandId))
        return 2;
    try
    {
        return await KeepRemoteRestartProbe.RunAsync(args[1], commandId);
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"KeepRemote restart failed: {error.GetType().Name}, HRESULT {error.HResult:X8}.");
        return 1;
    }
}

if (args.Length == 2 && args[0] is "--serve-cli-transfer-webdav" or "--serve-cli-conflict-webdav")
{
    return await CliTransferWebDavFixture.RunAsync(args[1], conflict: args[0] == "--serve-cli-conflict-webdav");
}

if (args.Length == 4 && args[0] == "--namespace-source-consumer")
{
    try
    {
        return await NamespaceSourceConsumerProbe.RunAsync(args[1], args[2], args[3]);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"Source consumer failure: hresult={exception.HResult:X8}; type={exception.GetType().Name}.");
        return 1;
    }
}

if (args.Length == 3 && args[0] == "--audit-cli-poll-restart")
{
    try { return await CliFixtureProbe.RunTransferPollAuditAsync(args[1], args[2]); }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"Polling audit failure: hresult={exception.HResult:X8}; type={exception.GetType().Name}.");
        return 1;
    }
}

if (args.Length is 3 or 4 && args[0] == "--cli-poll-prefix")
{
    try { return await CliFixtureProbe.RunTransferPollPrefixAsync(args[1], args[2], args.Length == 4 ? args[3] : null); }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"Polling prefix audit failed. {exception.GetType().Name} (0x{exception.HResult:X8}).");
        if (exception is InvalidDataException) Console.Error.WriteLine(exception.Message);
        return 1;
    }
}

if (args.Length == 2 && args[0] is "--audit-cli-disabled-fixture" or "--cleanup-cli-disabled-fixture" or "--read-cli-fixture" or "--audit-cli-fixture" or "--inspect-cli-fixture" or "--cleanup-cli-fixture" or "--cleanup-cli-transfer-fixture" or "--audit-cli-transfer-fixture" or "--observe-cli-transfer-failure" or "--observe-cli-transfer-resident-delete" or "--audit-cli-choice-completed" or "--audit-cli-coalescing-pending" or "--audit-cli-coalescing-completed" or "--audit-cli-coalescing-keep-remote" or "--audit-cli-coalescing-edit" or "--observe-cli-coalescing-edit" or "--audit-cli-create-pending" or "--audit-cli-create-keep-remote" or "--audit-cli-move-pending" or "--audit-cli-move-keep-remote" or "--observe-cli-move-coalescing-edit" or "--observe-cli-intermediate-move" or "--audit-cli-move-only-pending" or "--audit-cli-move-only-keep-remote")
{
    try
    {
        if (args[0] == "--audit-cli-disabled-fixture") return await CliFixtureProbe.RunDisabledAuditAsync(args[1]);
        if (args[0] == "--cleanup-cli-disabled-fixture") return await CliFixtureProbe.RunDisabledCleanupAsync(args[1]);
        if (args[0] is "--audit-cli-create-pending" or "--audit-cli-create-keep-remote")
            return await CliCoalescingFixtureProbe.RunAsync(args[1], args[0] == "--audit-cli-create-keep-remote", keepRemote: true, controlledCreate: true);
        if (args[0] is "--audit-cli-move-pending" or "--audit-cli-move-keep-remote")
            return await CliCoalescingFixtureProbe.RunAsync(args[1], args[0] == "--audit-cli-move-keep-remote", keepRemote: true, movedFile: true);
        if (args[0] is "--audit-cli-move-only-pending" or "--audit-cli-move-only-keep-remote")
            return await CliCoalescingFixtureProbe.RunAsync(args[1], args[0] == "--audit-cli-move-only-keep-remote", keepRemote: true, moveOnly: true);
        if (args[0] == "--observe-cli-intermediate-move")
            return await CliCoalescingFixtureProbe.ObserveEditAsync(args[1], inspectNative: true, intermediateMove: true);
        if (args[0] == "--observe-cli-move-coalescing-edit")
            return await CliCoalescingFixtureProbe.ObserveEditAsync(args[1], inspectNative: true, movedFile: true);
        if (args[0] is "--audit-cli-coalescing-edit" or "--observe-cli-coalescing-edit")
            return await CliCoalescingFixtureProbe.ObserveEditAsync(args[1], args[0] == "--observe-cli-coalescing-edit");
        if (args[0] == "--cleanup-cli-transfer-fixture") return await CliFixtureProbe.RunTransferCleanupAsync(args[1]);
        if (args[0] == "--audit-cli-transfer-fixture") return await CliFixtureProbe.RunTransferAuditAsync(args[1]);
        if (args[0] is "--observe-cli-transfer-failure" or "--observe-cli-transfer-resident-delete")
            return await CliFixtureProbe.RunTransferFailureObservationAsync(args[1], inspectResidentDelete: args[0] == "--observe-cli-transfer-resident-delete");
        if (args[0] == "--audit-cli-choice-completed")
            return await CliCoalescingFixtureProbe.RunAsync(args[1], completed: true, auditChoice: true);
        if (args[0] is "--audit-cli-coalescing-pending" or "--audit-cli-coalescing-completed")
            return await CliCoalescingFixtureProbe.RunAsync(args[1], args[0] == "--audit-cli-coalescing-completed");
        if (args[0] == "--audit-cli-coalescing-keep-remote")
            return await CliCoalescingFixtureProbe.RunAsync(args[1], completed: true, keepRemote: true);
        return await CliFixtureProbe.RunAsync(args[1], audit: args[0] == "--audit-cli-fixture",
            inspect: args[0] == "--inspect-cli-fixture", cleanup: args[0] == "--cleanup-cli-fixture");
    }
    catch (Exception exception)
    {
        string? argument = (exception as ArgumentException)?.ParamName;
        if (argument is not { Length: > 0 and <= 64 } || !argument.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')) argument = null;
        Console.Error.WriteLine($"Fixture consumer failure: hresult={exception.HResult:X8}; type={exception.GetType().Name}; " +
            $"stage={exception.Data["CliFixtureCleanupStage"] ?? "NotAvailable"}; argument={argument ?? "NotAvailable"}.");
        return 1;
    }
}

if (args.Length == 3 && args[0] == "--protected-writer")
{
    return await ProtectedConfirmationWriter.RunAsync(args[1], args[2]);
}

if (args.Length == 3 && args[0] == "--namespace-operation")
{
    return await NamespaceMutationProbe.RunAsync(args[1], args[2]);
}

if (args.Length == 4)
{
    return await DurabilityFaultProbe.RunAsync(args);
}

if (args.Length != 1)
{
    return 2;
}

var paths = new MirrorPulseStoragePaths(Path.Combine(args[0], "sync"), Path.Combine(args[0], "data"));
Directory.CreateDirectory(paths.SyncRootPath);
DateTimeOffset now = DateTimeOffset.UtcNow;
Guid itemId = new("e3faed63-6701-41de-99d0-ddf82062023d");
Guid operationId = new("95a37be7-6b27-42c4-9006-526ddda5e856");
Guid conflictId = new("d0de7d17-2624-41ec-a457-a86f38e71d16");
Guid suppressionId = new("c5a089f7-97a0-4251-aad3-8665b1cb0025");
ICloudStateStore store = await MirrorPulseCfSharpStateStoreFactory.Create(paths)
    .OpenAsync(new CloudStateStoreContext(paths.SyncRootPath));
await using (ICloudStateTransaction committed = await store.BeginTransactionAsync())
{
    await committed.Items.UpsertAsync(new CloudItemState(
        itemId, "remote-a", "a.txt", CloudItemKind.File, null, null, false, now));
    await committed.Operations.EnqueueAsync(new CloudOperationJournalEntry(
        operationId, CloudStateOperationKind.ContentUpdate, itemId, [1], now));
    await committed.RemoteBatches.UpsertAsync(new CloudRemoteBatchState(
        "partial", [2], 1, 2, CloudRemoteBatchStatus.Applying, [3], now));
    await committed.Conflicts.UpsertAsync(new CloudConflictState(
        conflictId, itemId, CloudStateConflictKind.Content, [4], now));
    await committed.EchoSuppressions.UpsertAsync(new CloudEchoSuppressionState(
        suppressionId, itemId, CloudStateOperationKind.ContentUpdate, "a.txt", [5], now.AddHours(1)));
    await committed.Checkpoints.UpsertAsync(new CloudStateCheckpoint("remote/instance", [2], now));
    await committed.CommitAsync();
}

ICloudStateTransaction uncommitted = await store.BeginTransactionAsync();
await uncommitted.Checkpoints.UpsertAsync(new CloudStateCheckpoint("must-rollback", [9], now));
// Leave the SQLite transaction open and exit without disposing the store or transaction.
// The parent process must observe only the committed state after reopening the same WAL.
Environment.Exit(37);
return 0;

namespace MirrorPulse.CfSharp.CrashProbe
{
    public sealed class ProbeMarker;
}

using System.Text.Json;
using DeskBox.Core.Persistence;
using DeskBox.Models;
using DeskBox.Services;

namespace DeskBox.Tests;

public sealed class CustomWidgetRestoreTrustRegressionTests
{
    [Theory]
    [InlineData("full")]
    [InlineData("replace")]
    [InlineData("merge")]
    public async Task Restore_SelfReportedOfficialManifestRequiresLocalAuthorization(string mode)
    {
        using var fixture = new RestoreFixture();
        await fixture.WriteSourceAsync();
        var foreignTrust = new CustomWidgetTrustStore(fixture.SourceData);
        foreignTrust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
            trustedLocalAuthoring: true);
        foreignTrust.SetPermissionOverride(
            RestoreFixture.WidgetId, CustomWidgetPermissionKind.CommandExecution, true);

        DeskBoxDataBackupService target = await fixture.PrepareAsync(mode);
        DeskBoxRestoreApplyResult result = await target.ApplyPendingRestoreAsync();

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(RestoreFixture.NewLogic, await File.ReadAllTextAsync(fixture.TargetLogic));
        AssertExternalProfile(new CustomWidgetTrustStore(fixture.TargetData));
    }

    [Theory]
    [InlineData("full")]
    [InlineData("replace")]
    [InlineData("merge")]
    public async Task Restore_ChangedExecutableSurfaceCannotInheritSameIdCommandGrant(string mode)
    {
        using var fixture = new RestoreFixture();
        await fixture.WriteSourceAsync();
        await fixture.WriteAuthorizedTargetAsync();
        DeskBoxDataBackupService target = await fixture.PrepareAsync(mode);

        DeskBoxRestoreApplyResult result = await target.ApplyPendingRestoreAsync();

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(RestoreFixture.NewLogic, await File.ReadAllTextAsync(fixture.TargetLogic));
        AssertExternalProfile(new CustomWidgetTrustStore(fixture.TargetData));
    }

    [Theory]
    [InlineData("full")]
    [InlineData("replace")]
    [InlineData("merge")]
    public async Task Restore_DirectoryCaseAliasCannotBypassExistingIdentityRevocation(string mode)
    {
        using var fixture = new RestoreFixture();
        await fixture.WriteSourceAsync(RestoreFixture.WidgetId.ToUpperInvariant());
        await fixture.WriteAuthorizedTargetAsync();
        DeskBoxDataBackupService target = await fixture.PrepareAsync(mode);

        DeskBoxRestoreApplyResult result = await target.ApplyPendingRestoreAsync();

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(RestoreFixture.NewLogic, await File.ReadAllTextAsync(fixture.TargetLogic));
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        AssertExternalProfile(trust);
        AssertExternalProfile(trust, RestoreFixture.WidgetId.ToUpperInvariant());
    }

    [Theory]
    [InlineData(false, "restored-widget", "RESTORED-WIDGET")]
    [InlineData(true, "restored-widget", "RESTORED-WIDGET")]
    [InlineData(false, "same:widget", "same_widget")]
    [InlineData(true, "same:widget", "same_widget")]
    public void TrustProfile_LegacyAliasConflictsNeverResurrectGrant(
        bool grantLast, string originalId, string aliasId)
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        const string grant = """
            {"trustedLocalAuthoring":true,"executableSurfaceHash":"before",
             "overrides":{"commandExecution":true,"localFileAccess":true,"notifications":true}}
            """;
        const string revoked = """
            {"trustedLocalAuthoring":false,"executableSurfaceHash":"after",
             "overrides":{"commandExecution":false,"systemAndClipboard":false,"notifications":false}}
            """;
        string first = grantLast ? revoked : grant;
        string second = grantLast ? grant : revoked;
        File.WriteAllText(trust.FilePath, $$"""
            {
              "version": 1,
              "widgets": {
                "{{originalId}}": {{first}},
                "{{aliasId}}": {{second}}
              }
            }
            """);

        AssertExternalProfile(trust, originalId);
        AssertExternalProfile(trust, aliasId);
        CustomWidgetTrustProfile profile = trust.GetProfile(aliasId);
        Assert.True(profile.ExplicitOverrides.TryGetValue(CustomWidgetPermissionKind.CommandExecution, out bool command));
        Assert.False(command);
        Assert.False(profile.IsPermissionGranted(CustomWidgetPermissionKind.Notifications));

        // Persist through the public API, then reload: conflicting aliases must
        // remain one conservative authority independent of JSON property order.
        trust.SetPermissionOverride(aliasId, CustomWidgetPermissionKind.Notifications, false);
        AssertExternalProfile(new CustomWidgetTrustStore(fixture.TargetData), originalId);
        using JsonDocument persisted = JsonDocument.Parse(File.ReadAllText(trust.FilePath));
        JsonProperty entry = Assert.Single(persisted.RootElement.GetProperty("widgets").EnumerateObject());
        Assert.False(entry.Value.TryGetProperty("executableSurfaceHash", out _));
    }

    [Fact]
    public void TrustStore_AllMutationEntrypointsUsePhysicalDirectoryIdentity()
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        const string originalId = "same:widget";
        const string aliasId = "SAME_WIDGET";
        trust.RegisterWidgetProvenance(originalId, trustedLocalAuthoring: true);
        Assert.True(trust.GetProfile(aliasId).TrustedLocalAuthoring);
        trust.SetPermissionOverride(aliasId, CustomWidgetPermissionKind.LocalFileAccess, true);
        Assert.True(trust.GetProfile(originalId).IsPermissionGranted(CustomWidgetPermissionKind.LocalFileAccess));
        trust.ApplyPermissionMutations(originalId, new Dictionary<string, bool> { ["localFileAccess"] = false });
        Assert.False(trust.GetProfile(aliasId).IsPermissionGranted(CustomWidgetPermissionKind.LocalFileAccess));
        trust.RecordExecutableSurfaceAfterWrite(
            aliasId, fixture.SourceManifest, RestoreFixture.NewLogic, trustedLocalAuthoring: false, requirePersistence: true);
        AssertExternalProfile(trust, originalId);
        trust.RemoveWidget(originalId);
        Assert.Empty(trust.GetProfile(aliasId).ExplicitOverrides);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("merge")]
    public async Task Restore_PermissionWriteFailurePreventsExecutablePublication(string mode)
    {
        using var fixture = new RestoreFixture();
        await fixture.WriteSourceAsync();
        await fixture.WriteAuthorizedTargetAsync();
        DeskBoxDataBackupService target = await fixture.PrepareAsync(mode);
        string permissionsPath = new CustomWidgetTrustStore(fixture.TargetData).FilePath;
        string originalPermissions = await File.ReadAllTextAsync(permissionsPath);

        // Read sharing allows the safety snapshot and trust load, while withholding
        // delete sharing makes the required permission-file replacement fail.
        using (var permissionLock = new FileStream(
                   permissionsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            DeskBoxRestoreApplyResult result = await target.ApplyPendingRestoreAsync();
            Assert.False(result.Succeeded);
            Assert.Equal(RestoreFixture.OldLogic, await File.ReadAllTextAsync(fixture.TargetLogic));
            Assert.Equal(fixture.TargetManifest, await File.ReadAllTextAsync(fixture.TargetManifestPath));
        }

        Assert.Equal(originalPermissions, await File.ReadAllTextAsync(permissionsPath));
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("merge")]
    public async Task Restore_ExecutableWriteFailureLeavesDurableRevocation(string mode)
    {
        using var fixture = new RestoreFixture();
        await fixture.WriteSourceAsync();
        await fixture.WriteAuthorizedTargetAsync();
        DeskBoxDataBackupService target = await fixture.PrepareAsync(mode);

        using (var manifestLock = new FileStream(
                   fixture.TargetManifestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            DeskBoxRestoreApplyResult result = await target.ApplyPendingRestoreAsync();
            Assert.False(result.Succeeded);
        }

        // A fresh store represents the next process: failed payload publication
        // must never roll back permission revocation to the prior command grant.
        AssertExternalProfile(new CustomWidgetTrustStore(fixture.TargetData));
    }

    [Fact]
    public async Task FullRestore_StagingPermissionFailureLeavesLivePayloadUntouched()
    {
        using var fixture = new RestoreFixture();
        await fixture.WriteSourceAsync();
        await fixture.WriteAuthorizedTargetAsync();
        DeskBoxDataBackupService target = await fixture.PrepareAsync("full");
        using JsonDocument marker = JsonDocument.Parse(
            await File.ReadAllTextAsync(target.PendingRestoreMarkerPath));
        string stagedData = Path.Combine(
            marker.RootElement.GetProperty("stagingRoot").GetString()!, "data");
        // A directory at the required file path cannot be removed as a file or
        // replaced by the strict trust write; the live directory must not move.
        Directory.CreateDirectory(Path.Combine(stagedData, "widget-permissions.json"));

        DeskBoxRestoreApplyResult result = await target.ApplyPendingRestoreAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(RestoreFixture.OldLogic, await File.ReadAllTextAsync(fixture.TargetLogic));
        Assert.True(new CustomWidgetTrustStore(fixture.TargetData).GetProfile(RestoreFixture.WidgetId)
            .IsPermissionGranted(CustomWidgetPermissionKind.LocalFileAccess));
    }

    [Fact]
    public void StrictTrustRecord_IdenticalSurfacePreservesExplicitAuthorization()
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        trust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
            trustedLocalAuthoring: false, requirePersistence: true);
        trust.SetPermissionOverride(
            RestoreFixture.WidgetId, CustomWidgetPermissionKind.LocalFileAccess, true);

        trust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
            trustedLocalAuthoring: false, requirePersistence: true);

        Assert.True(new CustomWidgetTrustStore(fixture.TargetData)
            .GetProfile(RestoreFixture.WidgetId)
            .IsPermissionGranted(CustomWidgetPermissionKind.LocalFileAccess));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StrictTrustRecord_FailedWriteCannotPoisonRetryBaseline(bool initiallyStrict)
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        trust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.TargetManifest, RestoreFixture.OldLogic,
            trustedLocalAuthoring: true, requirePersistence: initiallyStrict);
        trust.SetPermissionOverride(
            RestoreFixture.WidgetId, CustomWidgetPermissionKind.LocalFileAccess, true);

        using (var permissionLock = new FileStream(
                   trust.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => trust.RecordExecutableSurfaceAfterWrite(
                RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
                trustedLocalAuthoring: false, requirePersistence: true));
        }

        trust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
            trustedLocalAuthoring: false, requirePersistence: true);
        AssertExternalProfile(new CustomWidgetTrustStore(fixture.TargetData));
    }

    [Fact]
    public void TrustProfile_UnreadableStoreCannotFallBackToOfficialIdentityOrStaleGrants()
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        trust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
            trustedLocalAuthoring: false, requirePersistence: true);
        trust.SetPermissionOverride(
            RestoreFixture.WidgetId, CustomWidgetPermissionKind.LocalFileAccess, true);
        trust.InvalidateCache();

        using (var permissionLock = new FileStream(
                   trust.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            AssertExternalProfile(trust);
        }

        Assert.True(trust.GetProfile(RestoreFixture.WidgetId)
            .IsPermissionGranted(CustomWidgetPermissionKind.LocalFileAccess));
    }

    [Fact]
    public void TrustProfile_MalformedStoreFailsClosedAndCanRecover()
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        trust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
            trustedLocalAuthoring: false, requirePersistence: true);
        trust.SetPermissionOverride(
            RestoreFixture.WidgetId, CustomWidgetPermissionKind.LocalFileAccess, true);
        string valid = File.ReadAllText(trust.FilePath);
        File.WriteAllText(trust.FilePath, "{malformed");
        trust.InvalidateCache();

        AssertExternalProfile(trust);
        Assert.Equal("{malformed", File.ReadAllText(trust.FilePath));

        File.WriteAllText(trust.FilePath, valid);
        Assert.True(trust.GetProfile(RestoreFixture.WidgetId)
            .IsPermissionGranted(CustomWidgetPermissionKind.LocalFileAccess));
    }

    [Fact]
    public void TrustProfile_AbsentStoreRetainsKnownBuiltInCompatibility()
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        Assert.True(trust.GetProfile(
            RestoreFixture.WidgetId, CustomWidgetOriginKinds.Official, CustomWidgetTemplates.SystemPulseTemplateId)
            .TrustedLocalAuthoring);
    }

    [Fact]
    public void StrictTrustRecord_UnreadableFormatDoesNotOverwritePermissionStore()
    {
        using var fixture = new RestoreFixture();
        var trust = new CustomWidgetTrustStore(fixture.TargetData);
        const string unsupported = "{\"version\":99,\"widgets\":{}}";
        File.WriteAllText(trust.FilePath, unsupported);

        Assert.Throws<InvalidDataException>(() => trust.RecordExecutableSurfaceAfterWrite(
            RestoreFixture.WidgetId, fixture.SourceManifest, RestoreFixture.NewLogic,
            trustedLocalAuthoring: false, requirePersistence: true));

        Assert.Equal(unsupported, File.ReadAllText(trust.FilePath));
    }

    private static void AssertExternalProfile(CustomWidgetTrustStore trust, string widgetId = RestoreFixture.WidgetId)
    {
        CustomWidgetTrustProfile profile = trust.GetProfile(
            widgetId, CustomWidgetOriginKinds.Official, CustomWidgetTemplates.SystemPulseTemplateId);
        Assert.False(profile.TrustedLocalAuthoring);
        Assert.False(profile.IsPermissionGranted(CustomWidgetPermissionKind.LocalFileAccess));
        Assert.False(profile.IsPermissionGranted(CustomWidgetPermissionKind.SystemAndClipboard));
        Assert.False(profile.IsPermissionGranted(CustomWidgetPermissionKind.LocalNetwork));
        Assert.False(profile.IsPermissionGranted(CustomWidgetPermissionKind.CommandExecution));
    }

    private sealed class RestoreFixture : IDisposable
    {
        public const string WidgetId = "restored-widget";
        public const string OldLogic = "export function render() { return { text: 'old' }; }";
        public const string NewLogic = "export function render() { return { text: 'external' }; }";
        private readonly string _root = Path.Combine(Path.GetTempPath(), $"deskbox-restore-trust-{Guid.NewGuid():N}");
        private string SourceRoot => Path.Combine(_root, "source");
        private string TargetRoot => Path.Combine(_root, "target");
        public string SourceData => Path.Combine(SourceRoot, "data");
        public string TargetData => Path.Combine(TargetRoot, "data");
        public string TargetManifestPath => Path.Combine(TargetData, CustomWidgetDataStore.SubdirectoryName, WidgetId, "manifest.json");
        public string TargetLogic => Path.Combine(Path.GetDirectoryName(TargetManifestPath)!, "logic.js");
        public string SourceManifest => Manifest("2026-11-25T00:00:00Z");
        public string TargetManifest => Manifest("2026-11-01T00:00:00Z");

        public async Task WriteSourceAsync(string widgetDirectoryId = WidgetId)
        {
            string directory = Path.Combine(SourceData, CustomWidgetDataStore.SubdirectoryName, widgetDirectoryId);
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "manifest.json"), SourceManifest);
            await File.WriteAllTextAsync(Path.Combine(directory, "logic.js"), NewLogic);
            await File.WriteAllTextAsync(Path.Combine(SourceData, "settings.json"),
                JsonSerializer.Serialize(new AppSettings(), SettingsJsonContext.Default.AppSettings));
            await WriteLayoutAsync(SourceData, widgetDirectoryId);
        }

        public async Task WriteAuthorizedTargetAsync()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TargetManifestPath)!);
            await File.WriteAllTextAsync(TargetManifestPath, TargetManifest);
            await File.WriteAllTextAsync(TargetLogic, OldLogic);
            var trust = new CustomWidgetTrustStore(TargetData);
            trust.RecordExecutableSurfaceAfterWrite(WidgetId, TargetManifest, OldLogic, trustedLocalAuthoring: true);
            foreach (CustomWidgetPermissionKind kind in new[]
                     { CustomWidgetPermissionKind.CommandExecution, CustomWidgetPermissionKind.LocalFileAccess })
            {
                trust.SetPermissionOverride(WidgetId, kind, true);
            }

            await WriteLayoutAsync(TargetData);
        }

        private static Task WriteLayoutAsync(string dataDirectory, string widgetId = WidgetId) => File.WriteAllTextAsync(
            Path.Combine(dataDirectory, "widget-layout.json"),
            JsonSerializer.Serialize(
                new WidgetLayoutDocument
                {
                    Layout = new WidgetLayoutSettingsSlice
                    {
                        Widgets = [new WidgetConfig { Id = widgetId, WidgetKind = WidgetKind.Custom }]
                    }
                },
                WidgetLayoutJsonContext.Default.WidgetLayoutDocument));

        public async Task<DeskBoxDataBackupService> PrepareAsync(string mode)
        {
            string export = Directory.CreateDirectory(Path.Combine(_root, "export")).FullName;
            var source = new DeskBoxDataBackupService(SourceRoot, Path.Combine(SourceRoot, "recovery"));
            var target = new DeskBoxDataBackupService(TargetRoot, Path.Combine(TargetRoot, "recovery"));
            if (mode == "full")
            {
                string archive = await source.ExportBackupAsync(export);
                await target.PrepareRestoreAsync(archive);
                Assert.True(await target.ConfirmPendingFullRestoreAsync());
            }
            else
            {
                string archive = await source.ExportScopedBackupAsync(export, CloudBackupDomain.CustomWidgets);
                await target.PrepareScopedRestoreAsync(archive, CloudBackupDomain.CustomWidgets);
                Assert.True(await target.SetPendingRestoreItemReplaceModeAsync(mode == "replace"));
            }

            return target;
        }

        private static string Manifest(string timestamp) => $$"""
            {
              "schemaVersion": 1,
              "id": "{{CustomWidgetTemplates.SystemPulseTemplateId}}",
              "name": "Restored widget",
              "origin": "official",
              "isCustomized": false,
              "version": "999.0.0",
              "updatedAtUtc": "{{timestamp}}",
              "root": "main",
              "elements": { "main": { "type": "Text", "text": "restored" } }
            }
            """;

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }
}

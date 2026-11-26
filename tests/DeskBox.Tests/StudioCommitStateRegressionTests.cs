using DeskBox.Models;
using DeskBox.Services;
using DeskBox.Services.Studio;

namespace DeskBox.Tests;

public sealed class StudioCommitStateRegressionTests : IDisposable
{
    private const string ManifestV1 =
        "{\"schemaVersion\":1,\"id\":\"custom.studio-commit\",\"name\":\"Commit\",\"root\":\"root\",\"elements\":{\"root\":{\"type\":\"Text\",\"text\":\"v1\"}}}";

    private const string ManifestV2 =
        "{\"schemaVersion\":1,\"id\":\"custom.studio-commit\",\"name\":\"Commit\",\"root\":\"root\",\"elements\":{\"root\":{\"type\":\"Text\",\"text\":\"v2\"}}}";

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "DeskBox.Tests",
        "StudioCommitState",
        Guid.NewGuid().ToString("N"));

    public StudioCommitStateRegressionTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Test cleanup is best effort and must not hide the assertion result.
        }
    }

    [Fact]
    public void CommitLease_IsSingleFlight_AndReleasesAfterCaptureFailure()
    {
        StudioSessionController session = CreateSession();
        StudioCommitLease firstLease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The first commit lease should be acquired.");

        Assert.True(session.IsCommitting);
        Assert.Null(session.TryBeginCommit());

        try
        {
            Assert.Throws<InvalidOperationException>(() => session.CaptureCommitSnapshot(firstLease));
        }
        finally
        {
            // Mirrors the coordinator's finally path after a failed snapshot/commit setup.
            firstLease.Dispose();
        }

        Assert.False(session.IsCommitting);
        StudioCommitLease secondLease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The commit lease should be reusable after release.");
        secondLease.Dispose();
    }

    [Fact]
    public void SettingsMutationLease_BlocksCommitUntilNestedMutationsFinish()
    {
        StudioSessionController session = CreateSession();
        IDisposable firstMutation = session.TryBeginSettingsMutation() ??
            throw new Xunit.Sdk.XunitException("The first settings mutation lease should be acquired.");
        IDisposable nestedMutation = session.TryBeginSettingsMutation() ??
            throw new Xunit.Sdk.XunitException("Nested settings mutations should remain allowed.");

        Assert.True(session.IsSettingsMutationInProgress);
        Assert.Null(session.TryBeginCommit());

        firstMutation.Dispose();
        Assert.Null(session.TryBeginCommit());

        nestedMutation.Dispose();
        Assert.False(session.IsSettingsMutationInProgress);
        StudioCommitLease commitLease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The commit lease should be available after mutations finish.");
        commitLease.Dispose();
    }

    [Fact]
    public void CommitLease_RejectsNewSettingsMutation()
    {
        StudioSessionController session = CreateSession();
        StudioCommitLease commitLease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The commit lease should be acquired.");

        Assert.Null(session.TryBeginSettingsMutation());

        commitLease.Dispose();
        IDisposable mutation = session.TryBeginSettingsMutation() ??
            throw new Xunit.Sdk.XunitException("A settings mutation lease should be available after commit release.");
        mutation.Dispose();
    }

    [Fact]
    public void PackageImportLease_BlocksCommitAndSettingsMutationUntilReleased()
    {
        StudioSessionController session = CreateSession();
        IDisposable importLease = session.TryBeginPackageImport(session.SettingsMutationVersion) ??
            throw new Xunit.Sdk.XunitException("The package-import lease should be acquired.");

        Assert.True(session.IsPackageImportInProgress);
        Assert.Null(session.TryBeginPackageImport(session.SettingsMutationVersion));
        Assert.Null(session.TryBeginSettingsMutation());
        Assert.Null(session.TryBeginCommit());

        importLease.Dispose();
        importLease.Dispose();
        Assert.False(session.IsPackageImportInProgress);

        IDisposable settingsLease = session.TryBeginSettingsMutation() ??
            throw new Xunit.Sdk.XunitException("A settings mutation should be allowed after import release.");
        settingsLease.Dispose();
        StudioCommitLease commitLease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("A commit should be allowed after import and settings release.");
        commitLease.Dispose();
    }

    [Fact]
    public void ExternalPreviewTransitionLease_ExcludesMutations_SurvivesReset_AndCanBeRetried()
    {
        StudioSessionController session = CreateSession();
        IDisposable transitionLease = session.TryBeginExternalPreviewTransition() ??
            throw new Xunit.Sdk.XunitException("The external-preview transition lease should be acquired.");

        Assert.True(session.IsExternalPreviewTransitionInProgress);
        Assert.True(session.IsAnyStudioJobRunning);
        Assert.Null(session.TryBeginExternalPreviewTransition());
        Assert.Null(session.TryBeginCommit());
        Assert.Null(session.TryBeginSettingsMutation());
        Assert.Null(session.TryBeginPackageImport(session.SettingsMutationVersion));

        session.ResetState();

        Assert.True(session.IsExternalPreviewTransitionInProgress);
        Assert.Null(session.TryBeginCommit());
        Assert.Null(session.TryBeginSettingsMutation());
        Assert.Null(session.TryBeginPackageImport(session.SettingsMutationVersion));

        transitionLease.Dispose();
        transitionLease.Dispose();
        Assert.False(session.IsExternalPreviewTransitionInProgress);

        IDisposable retryLease = session.TryBeginExternalPreviewTransition() ??
            throw new Xunit.Sdk.XunitException("The external-preview transition should be reusable after release.");
        retryLease.Dispose();
        Assert.False(session.IsExternalPreviewTransitionInProgress);
    }

    [Fact]
    public void ExternalPreviewTransitionLease_WaitsForGenerationAndI18nCompletion()
    {
        StudioSessionController session = CreateSession();
        session.IsInPlaceGenerating = true;
        Assert.Null(session.TryBeginExternalPreviewTransition());

        session.IsInPlaceGenerating = false;
        session.IsI18nQueueRunning = true;
        Assert.Null(session.TryBeginExternalPreviewTransition());

        session.IsI18nQueueRunning = false;
        IDisposable transitionLease = session.TryBeginExternalPreviewTransition() ??
            throw new Xunit.Sdk.XunitException("The external-preview transition should begin when active work ends.");
        transitionLease.Dispose();
    }

    [Fact]
    public void SettingsMutationLease_BlocksPackageImportUntilReleased()
    {
        StudioSessionController session = CreateSession();
        IDisposable settingsLease = session.TryBeginSettingsMutation() ??
            throw new Xunit.Sdk.XunitException("The settings mutation lease should be acquired.");

        long expectedVersion = session.SettingsMutationVersion;
        Assert.Null(session.TryBeginPackageImport(expectedVersion));

        settingsLease.Dispose();
        Assert.True(session.SettingsMutationVersion > expectedVersion);
        IDisposable importLease = session.TryBeginPackageImport(session.SettingsMutationVersion) ??
            throw new Xunit.Sdk.XunitException("Package import should be allowed after settings release.");
        importLease.Dispose();
    }

    [Fact]
    public void PackageImportLease_RejectsVersionChangedDuringEarlierImportAwait()
    {
        StudioSessionController session = CreateSession();
        long capturedVersion = session.SettingsMutationVersion;

        IDisposable settingsLease = session.TryBeginSettingsMutation() ??
            throw new Xunit.Sdk.XunitException("The settings mutation lease should be acquired.");
        settingsLease.Dispose();

        Assert.Null(session.TryBeginPackageImport(capturedVersion));
        IDisposable importLease = session.TryBeginPackageImport(session.SettingsMutationVersion) ??
            throw new Xunit.Sdk.XunitException("The current settings version should allow package import.");
        importLease.Dispose();
    }

    [Fact]
    public void ResetState_DoesNotReleaseAnOutstandingPackageImportLease()
    {
        StudioSessionController session = CreateSession();
        IDisposable importLease = session.TryBeginPackageImport(session.SettingsMutationVersion) ??
            throw new Xunit.Sdk.XunitException("The package-import lease should be acquired.");

        session.ResetState();

        Assert.True(session.IsPackageImportInProgress);
        Assert.Null(session.TryBeginPackageImport(session.SettingsMutationVersion));
        Assert.Null(session.TryBeginSettingsMutation());
        Assert.Null(session.TryBeginCommit());

        importLease.Dispose();
        Assert.False(session.IsPackageImportInProgress);
        IDisposable nextImportLease = session.TryBeginPackageImport(session.SettingsMutationVersion) ??
            throw new Xunit.Sdk.XunitException("The package-import lease should be reusable after release.");
        nextImportLease.Dispose();
    }

    [Fact]
    public void ResetState_InvalidatesLeaseAndRejectsLateAcknowledgement()
    {
        StudioSessionController session = CreateSeededSession();
        StudioCommitLease lease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The commit lease should be acquired.");
        StudioCommitSnapshot snapshot = session.CaptureCommitSnapshot(lease);
        long previousEpoch = session.CommitEpoch;

        session.ResetState();

        Assert.True(session.CommitEpoch > previousEpoch);
        Assert.False(lease.IsCurrent);
        Assert.False(session.IsCommitting);
        Assert.False(session.TryAcknowledgeCommit(snapshot, "widget.commit", ManifestV1));

        StudioCommitLease replacement = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("A new lease should be available after invalidation.");
        replacement.Dispose();
        lease.Dispose();
    }

    [Fact]
    public void CommitSnapshot_DeepCopiesNestedLocaleAndChatCollections()
    {
        StudioSessionController session = CreateSession();
        session.TargetWidgetId = "widget.commit";

        var localeEntries = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["title"] = "Original"
        };
        var locales = new CustomWidgetLocaleCatalog(
            new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["en-US"] = localeEntries
            });
        session.AddRevision(
            ManifestV1,
            "initial",
            isAiChange: false,
            source: "manual",
            markDirty: false,
            locales: locales,
            hasExplicitLocales: true);

        var options = new List<StudioClarifyOptionSpec>
        {
            new("keep", "Keep", Recommended: true)
        };
        var questions = new List<StudioClarifyQuestionSpec>
        {
            new("q1", "Question", options)
        };
        var actionChips = new List<StudioActionChip>
        {
            new("Apply", "apply")
        };
        session.ChatMessages.Add(new StudioChatMessage
        {
            Id = "message-1",
            Role = "assistant",
            Kind = "edit",
            Text = "Original message",
            ActionChips = actionChips,
            ClarifyQuestions = questions
        });

        StudioCommitLease lease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The commit lease should be acquired.");
        StudioCommitSnapshot snapshot = session.CaptureCommitSnapshot(lease);

        var currentLocaleEntries = (Dictionary<string, string>)session.Revisions[0].Locales!.Locales["en-US"];
        currentLocaleEntries["title"] = "Mutated";
        actionChips.Add(new StudioActionChip("Discard", "discard"));
        options.Add(new StudioClarifyOptionSpec("later", "Later"));

        Assert.Equal("Original", snapshot.Locales!.Locales["en-US"]["title"]);
        Assert.Single(snapshot.ChatMessages[0].ActionChips);
        Assert.Single(snapshot.ChatMessages[0].ClarifyQuestions[0].Options);
        lease.Dispose();
    }

    [Fact]
    public void StaleAcknowledgement_WithSameRevisionIdAndNewBundle_DoesNotClearNewOverrides()
    {
        StudioSessionController session = CreateSeededSession();
        session.SessionSettingOverrides["tone"] = "new-tone";
        session.SessionSecretOverrides["token"] = "new-secret";
        session.HasDirtySettingOverrides = true;
        session.HasDirtyChromeModeOverride = true;
        session.StageChromeMode = WidgetChromeMode.Compact;

        StudioCommitLease lease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The commit lease should be acquired.");
        StudioCommitSnapshot staleSnapshot = session.CaptureCommitSnapshot(lease);

        StudioPersistedRevision current = session.Revisions[session.RevisionIndex];
        session.Revisions[session.RevisionIndex] = current with
        {
            ManifestJson = ManifestV2,
            ManifestSha256 = CustomWidgetStudioSessionStore.ComputeManifestSha256(ManifestV2, current.LogicJs, current.Locales),
            IsCommitted = false
        };

        Assert.False(session.TryAcknowledgeCommit(staleSnapshot, "widget.commit", ManifestV1));
        Assert.False(session.Revisions[session.RevisionIndex].IsCommitted);
        Assert.Equal("new-tone", session.SessionSettingOverrides["tone"]);
        Assert.Equal("new-secret", session.SessionSecretOverrides["token"]);
        Assert.True(session.HasDirtySettingOverrides);
        Assert.True(session.HasDirtyChromeModeOverride);
        Assert.Equal(WidgetChromeMode.Compact, session.StageChromeMode);

        lease.Dispose();
    }

    [Fact]
    public void CurrentAcknowledgement_CommitsOnlyTheMatchingSnapshotRevision()
    {
        StudioSessionController session = CreateSeededSession();
        StudioCommitLease lease = session.TryBeginCommit() ??
            throw new Xunit.Sdk.XunitException("The commit lease should be acquired.");
        StudioCommitSnapshot snapshot = session.CaptureCommitSnapshot(lease);

        Assert.True(session.IsCommitSnapshotCurrent(snapshot, "widget.commit"));
        Assert.True(session.TryAcknowledgeCommit(snapshot, "widget.commit", ManifestV1));
        Assert.True(session.Revisions[session.RevisionIndex].IsCommitted);
        Assert.False(session.IsCommitSnapshotCurrent(snapshot, "widget.commit"));
        lease.Dispose();
    }

    [Fact]
    public void SaveCommittedWidgetSession_PreserveDraftKeepsRecoveryUntilNonPreservingCleanup()
    {
        var store = new CustomWidgetStudioSessionStore(Path.Combine(_tempRoot, "preserve-draft-sessions"));
        const string widgetId = "widget.preserve-draft";
        var draft = new StudioDraftSnapshot
        {
            TargetWidgetId = widgetId,
            BriefMarkdown = "draft survives stale receipt"
        };
        store.SaveWidgetDraft(widgetId, draft);

        var revision = new StudioPersistedRevision
        {
            RevisionId = "rev-preserve-draft",
            ManifestSha256 = CustomWidgetStudioSessionStore.ComputeManifestSha256(ManifestV1, null, null),
            ManifestJson = ManifestV1
        };

        store.SaveCommittedWidgetSession(
            widgetId,
            "committed history",
            [revision],
            [],
            preserveDraft: true);

        Assert.NotNull(store.TryLoadWidgetDraft(widgetId));

        store.SaveCommittedWidgetSession(
            widgetId,
            "committed history",
            [revision],
            [],
            preserveDraft: false);

        Assert.Null(store.TryLoadWidgetDraft(widgetId));
    }

    [Fact]
    public void DraftPersistenceReportsFailureWhenSessionDirectoryCannotBeCreated()
    {
        string blockedRoot = Path.Combine(_tempRoot, "blocked-session-root");
        File.WriteAllText(blockedRoot, "not a directory");

        var settings = new SettingsService(Path.Combine(_tempRoot, "blocked-settings.json"));
        var localization = new LocalizationService(settings);
        var preferences = new CustomWidgetStudioPreferencesStore(Path.Combine(_tempRoot, "blocked-prefs.json"));
        var sessionStore = new CustomWidgetStudioSessionStore(blockedRoot);
        var session = new StudioSessionController(
            localization,
            NullStudioHostBridge.Instance,
            preferences,
            sessionStore,
            hasSystemWallpaperAvailable: false,
            initialBackdropMode: StageBackdropMode.Dark)
        {
            UncommittedEditCount = 1
        };

        Assert.False(session.PersistActiveDraftIfDirty());
        Assert.False(session.PersistI18nCheckpointDraft(ManifestV1, null, CustomWidgetLocaleCatalog.Empty));
    }

    [Fact]
    public void PromoteCreateSessionToWidget_PreserveDraftDefersCreateDraftDiscard()
    {
        var store = new CustomWidgetStudioSessionStore(Path.Combine(_tempRoot, "preserve-create-draft-sessions"));
        const string widgetId = "widget.preserve-create";
        store.SaveCreateDraft(new StudioDraftSnapshot
        {
            BriefMarkdown = "create draft survives pending receipt"
        });

        var revision = new StudioPersistedRevision
        {
            RevisionId = "rev-preserve-create",
            ManifestSha256 = CustomWidgetStudioSessionStore.ComputeManifestSha256(ManifestV1, null, null),
            ManifestJson = ManifestV1
        };

        store.PromoteCreateSessionToWidget(
            widgetId,
            "committed create history",
            [revision],
            [],
            preserveDraft: true);

        Assert.NotNull(store.TryLoadCreateDraft());

        store.PromoteCreateSessionToWidget(
            widgetId,
            "committed create history",
            [revision],
            [],
            preserveDraft: false);

        Assert.Null(store.TryLoadCreateDraft());
    }

    private StudioSessionController CreateSession()
    {
        var settings = new SettingsService(Path.Combine(_tempRoot, "settings.json"));
        var localization = new LocalizationService(settings);
        var preferences = new CustomWidgetStudioPreferencesStore(Path.Combine(_tempRoot, "studio-prefs.json"));
        var sessionStore = new CustomWidgetStudioSessionStore(Path.Combine(_tempRoot, "sessions"));
        return new StudioSessionController(
            localization,
            NullStudioHostBridge.Instance,
            preferences,
            sessionStore,
            hasSystemWallpaperAvailable: false,
            initialBackdropMode: StageBackdropMode.Dark);
    }

    private StudioSessionController CreateSeededSession()
    {
        StudioSessionController session = CreateSession();
        session.TargetWidgetId = "widget.commit";
        session.TargetWidgetName = "Commit Widget";
        session.BriefMarkdown = "Commit this revision";
        session.PendingAgentStageId = "stage-1";
        session.AddRevision(
            ManifestV1,
            "initial",
            isAiChange: false,
            source: "manual",
            markDirty: false,
            logicJs: "export function onInit(ctx) { return ctx; }",
            hasExplicitLogicJs: true);
        return session;
    }
}

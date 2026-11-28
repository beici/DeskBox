using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskBox.Contracts;
using DeskBox.Controls.WidgetContents;
using DeskBox.FileSafety;
using DeskBox.Helpers;
using DeskBox.Models;
using DeskBox.Platform;
using DeskBox.Services;
using DeskBox.Services.Studio;
using DeskBox.ViewModels;
using DeskBox.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;
using ToolkitControls = CommunityToolkit.WinUI.Controls;

namespace DeskBox.Controls.Studio;

internal sealed class StudioCommitAndWorkspaceCoordinator : IDisposable
{
    private readonly CustomWidgetStudioWindow _shell;
    private LocalizationService _loc => _shell.Localization;
    private IStudioHostBridge _hostBridge => _shell.HostBridge;
    private CustomWidgetStudioPreferencesStore _prefs => _shell.Preferences;
    private CustomWidgetStudioSessionStore _sessionStore => _shell.SessionStore;
    private StudioSessionController _session => _shell.Session;

    internal StudioCommitAndWorkspaceCoordinator(CustomWidgetStudioWindow shell)
    {
        _shell = shell;
        _session.OperationAvailabilityChanged += OnOperationAvailabilityChanged;
    }
    private readonly object _codeToolWatcherLock = new();
    private readonly object _studioOperationGate = new();
    private readonly object _deferredUpsertGate = new();
    private readonly object _deferredPreviewBarrierGate = new();
    private string? _lastSelfCopiedText;
    private string? _codeToolWatcherWorkspace;
    private long _codeToolWatcherGeneration;
    private volatile bool _isCodeToolResyncPending;
    private FileSystemWatcher? _codeToolWatcher;
    private CancellationTokenSource? _codeToolDebounceCts;
    private PendingStudioCommit? _pendingCommit;
    private readonly Dictionary<string, DeferredExternalUpsert> _deferredExternalUpsertWidgetEpochs = new(StringComparer.OrdinalIgnoreCase);
    private long _commitSequence;
    private int _activePackageImports;
    private int _deferredExternalUpsertDrainRunning;
    private int _deferredExternalUpsertDrainRequested;
    private int _refreshStageBannerAfterDeferredDrain;
    private IDisposable? _deferredPreviewDrainBarrier;

    private sealed record PendingStudioCommit(
        StudioCommitSnapshot Snapshot,
        string? ResolvedWidgetId,
        bool WasEdit,
        string CommitSource,
        string? AgentStageId = null,
        bool WasParkedOrHidden = false,
        bool ResizeToDefault = false,
        CustomWidgetStorePayload? UserSeedPayload = null,
        Dictionary<string, List<CustomWidgetRecord>>? PreviewSampleCollections = null,
        string? SampleDataJson = null);

    private sealed record DeferredExternalUpsert(long Epoch, bool HasLogicJs, bool HasLocales);

    private sealed class PackageImportLease(IDisposable sessionLease, Action release) : IDisposable
    {
        private IDisposable? _sessionLease = sessionLease;
        private Action? _release = release;

        public void Dispose()
        {
            IDisposable? sessionLease = Interlocked.Exchange(ref _sessionLease, null);
            if (sessionLease is not null)
            {
                try
                {
                    _release?.Invoke();
                }
                finally
                {
                    Interlocked.Exchange(ref _release, null);
                    sessionLease.Dispose();
                }
                return;
            }

            Interlocked.Exchange(ref _release, null);
        }
    }

    internal string? LastSelfCopiedText { get => _lastSelfCopiedText; set => _lastSelfCopiedText = value; }
    internal bool IsPackageImportInProgress => _session.IsPackageImportInProgress;
    internal bool IsExternalUpsertDrainInProgress => Volatile.Read(ref _deferredExternalUpsertDrainRunning) != 0;
    internal bool HasDeferredExternalUpserts => IsExternalUpsertDrainInProgress || HasDeferredExternalUpsertItems();

    private void OnOperationAvailabilityChanged()
    {
        if (_shell.IsClosed || !HasDeferredExternalUpsertItems())
        {
            return;
        }

        EnsureDeferredPreviewDrainBarrier();
        _shell.DispatcherQueue.TryEnqueue(() => _ = DrainDeferredExternalUpsertAsync());
    }

    private bool HasDeferredExternalUpsertItems()
    {
        lock (_deferredUpsertGate)
        {
            return _deferredExternalUpsertWidgetEpochs.Count > 0;
        }
    }

    internal void OnStudioRootDragOver(object sender, DragEventArgs e)
    {
        if (e.Handled || _shell.IsDialogOpen || _shell.IsClosed || _session.IsAnyStudioJobRunning)
        {
            return;
        }

        if (DeskBoxDragData.HasDroppedFiles(e.DataView))
        {
            DataPackageOperation negotiated = DeskBoxDragData.GetFileAssociationOperation(
                e.DataView,
                e.AllowedOperations);
            if (negotiated != DataPackageOperation.None)
            {
                e.AcceptedOperation = negotiated;
                if (e.DragUIOverride is not null)
                {
                    e.DragUIOverride.IsCaptionVisible = true;
                    e.DragUIOverride.Caption = _loc.T("CustomWidget.Workshop.ImportPackageButton");
                }
            }
        }
    }

    internal async void OnStudioRootDrop(object sender, DragEventArgs e)
    {
        if (e.Handled || _shell.IsDialogOpen || _shell.IsClosed || _session.IsAnyStudioJobRunning || !DeskBoxDragData.HasDroppedFiles(e.DataView))
        {
            return;
        }

        long expectedCommitSequence = Interlocked.Read(ref _commitSequence);
        long expectedCommitEpoch = _session.CommitEpoch;
        long expectedSettingsMutationVersion = _session.SettingsMutationVersion;
        DataPackageOperation allowedOperations = e.AllowedOperations;
        DragOperationDeferral deferral = e.GetDeferral();
        try
        {
            using DroppedFileBatch batch = await DeskBoxDragData.TryGetDroppedFilesAsync(e.DataView);
            if (!CanContinuePackageImport(expectedCommitSequence, expectedCommitEpoch, expectedSettingsMutationVersion))
            {
                return;
            }

            foreach (DroppedFilePath file in batch.Files)
            {
                if (!string.IsNullOrWhiteSpace(file.Path))
                {
                    string ext = Path.GetExtension(file.Path);
                    if (CustomWidgetPackageService.SupportedImportExtensions.Any(s =>
                            string.Equals(s, ext, StringComparison.OrdinalIgnoreCase)))
                    {
                        e.Handled = true;
                        e.AcceptedOperation = DeskBoxDragData.GetFileAssociationOperation(
                            e.DataView,
                            allowedOperations);
                        await ImportPackageFilePathInStudioAsync(
                            file.Path,
                            alreadyConfirmedDiscard: true,
                            expectedCommitSequence: expectedCommitSequence,
                            expectedCommitEpoch: expectedCommitEpoch,
                            expectedSettingsMutationVersion: expectedSettingsMutationVersion);
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] Drag-drop package import failed: {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    internal async Task ImportPackageFromDiskInStudioAsync()
    {
        if (_shell.IsDialogOpen || _shell.IsClosed || _session.IsCommitting || _shell.WindowHandle == IntPtr.Zero)
        {
            return;
        }
        long expectedCommitSequence = Interlocked.Read(ref _commitSequence);
        long expectedCommitEpoch = _session.CommitEpoch;
        long expectedSettingsMutationVersion = _session.SettingsMutationVersion;

        if (_session.Page != StudioPage.Start && _session.HasUnsavedWork && !await _shell.ConfirmDiscardCleanlyAsync())
        {
            return;
        }
        if (!CanContinuePackageImport(expectedCommitSequence, expectedCommitEpoch, expectedSettingsMutationVersion))
        {
            return;
        }

        try
        {
            string? pickedPath = await FileOpenPickerService.PickSingleFileAsync(
                _shell.WindowHandle,
                CustomWidgetPackageService.SupportedImportExtensions.ToArray(),
                Microsoft.Windows.Storage.Pickers.PickerLocationId.Desktop);
            if (string.IsNullOrWhiteSpace(pickedPath))
            {
                return;
            }
            if (!CanContinuePackageImport(expectedCommitSequence, expectedCommitEpoch, expectedSettingsMutationVersion))
            {
                return;
            }

            await ImportPackageFilePathInStudioAsync(
                pickedPath,
                alreadyConfirmedDiscard: true,
                expectedCommitSequence,
                expectedCommitEpoch,
                expectedSettingsMutationVersion);
        }
        catch (CustomWidgetIncompatibleVersionException verEx)
        {
            _shell.ShowPageMessage(InfoBarSeverity.Error, string.Empty, verEx.Message, null);
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] Import package failed: {ex.Message}");
            _shell.ShowPageMessage(
                InfoBarSeverity.Error,
                string.Empty,
                _loc.Format("CustomWidget.Studio.Status.ImportFailed", ex.Message),
                null);
        }
    }

    private async Task ImportPackageFilePathInStudioAsync(
        string packagePath,
        bool alreadyConfirmedDiscard = false,
        long? expectedCommitSequence = null,
        long? expectedCommitEpoch = null,
        long? expectedSettingsMutationVersion = null)
    {
        expectedCommitSequence ??= Interlocked.Read(ref _commitSequence);
        expectedCommitEpoch ??= _session.CommitEpoch;
        expectedSettingsMutationVersion ??= _session.SettingsMutationVersion;
        if (_shell.IsClosed || _session.IsCommitting || _session.IsSettingsMutationInProgress || Volatile.Read(ref _activePackageImports) != 0)
        {
            return;
        }

        if (!alreadyConfirmedDiscard && _session.Page != StudioPage.Start && _session.HasUnsavedWork && !await _shell.ConfirmDiscardCleanlyAsync())
        {
            return;
        }
        if (!CanContinuePackageImport(expectedCommitSequence.Value, expectedCommitEpoch.Value, expectedSettingsMutationVersion.Value))
        {
            return;
        }

        PackageImportLease? packageLease = TryBeginPackageImport(
            expectedCommitSequence.Value,
            expectedCommitEpoch.Value,
            expectedSettingsMutationVersion.Value);
        if (packageLease is null)
        {
            return;
        }

        try
        {
            CustomWidgetImportedBundle imported = await CustomWidgetPackageService.ReadPackageBundleAsync(packagePath);
            if (!CanContinuePackageImport(
                    expectedCommitSequence.Value,
                    expectedCommitEpoch.Value,
                    expectedSettingsMutationVersion.Value))
            {
                return;
            }

            string displayLabel = Path.GetFileNameWithoutExtension(packagePath);
            _shell.OpenExternalManifestPreviewCore(
                imported.RawJson,
                displayLabel,
                imported.LogicJs,
                imported.Locales,
                CustomWidgetOriginKinds.Community);
        }
        catch (CustomWidgetIncompatibleVersionException verEx)
        {
            _shell.ShowPageMessage(InfoBarSeverity.Error, string.Empty, verEx.Message, null);
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] Import package failed: {ex.Message}");
            _shell.ShowPageMessage(
                InfoBarSeverity.Error,
                string.Empty,
                _loc.Format("CustomWidget.Studio.Status.ImportFailed", ex.Message),
                null);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshStageBannerAfterDeferredDrain, 1);
            EnsureDeferredPreviewDrainBarrier();
            packageLease.Dispose();
            await DrainDeferredExternalUpsertAsync();
        }
    }

    private PackageImportLease? TryBeginPackageImport(
        long expectedCommitSequence,
        long expectedCommitEpoch,
        long expectedSettingsMutationVersion)
    {
        lock (_studioOperationGate)
        {
            if (_shell.IsClosed || _session.IsCommitting || _session.IsSettingsMutationInProgress || _activePackageImports != 0 ||
                _session.CommitEpoch != expectedCommitEpoch ||
                Interlocked.Read(ref _commitSequence) != expectedCommitSequence ||
                _session.SettingsMutationVersion != expectedSettingsMutationVersion)
            {
                return null;
            }

            IDisposable? sessionLease = _session.TryBeginPackageImport(expectedSettingsMutationVersion);
            if (sessionLease is null)
            {
                return null;
            }

            _activePackageImports++;
            return new PackageImportLease(
                sessionLease,
                () =>
                {
                    lock (_studioOperationGate)
                    {
                        if (_activePackageImports > 0)
                        {
                            _activePackageImports--;
                        }
                    }
                });
        }
    }

    private StudioCommitLease? TryBeginCoordinatedCommit()
    {
        StudioCommitLease? lease;
        lock (_studioOperationGate)
        {
            if (_activePackageImports != 0 || _isCodeToolResyncPending)
            {
                return null;
            }

            if (_pendingCommit is not null && _pendingCommit.Snapshot.Epoch != _session.CommitEpoch)
            {
                _pendingCommit = null;
            }

            lease = _session.TryBeginCommit();
            if (lease is not null)
            {
                Interlocked.Increment(ref _commitSequence);
            }
        }

        if (lease is not null)
        {
            PauseCodeToolWatcherForCommit();
        }
        return lease;
    }

    private bool CanContinuePackageImport(
        long expectedCommitSequence,
        long expectedCommitEpoch,
        long expectedSettingsMutationVersion) =>
        !_shell.IsClosed &&
        !_session.IsCommitting &&
        !_session.IsSettingsMutationInProgress &&
        _session.CommitEpoch == expectedCommitEpoch &&
        _session.SettingsMutationVersion == expectedSettingsMutationVersion &&
        Interlocked.Read(ref _commitSequence) == expectedCommitSequence;

    internal async Task ExportWidgetBundleInteractiveAsync(
        string? manifestJson,
        string? logicJs,
        CustomWidgetLocaleCatalog? locales,
        string? fallbackTitle = null)
    {
        if (_shell.IsDialogOpen || _shell.IsClosed || _shell.WindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(manifestJson))
        {
            return;
        }

        try
        {
            string? targetFolder = await FolderPickerService.PickFolderAsync(_shell.WindowHandle);
            if (string.IsNullOrWhiteSpace(targetFolder))
            {
                return;
            }

            CustomWidgetManifest? parsed = CustomWidgetManifestParser.Parse(manifestJson!).Manifest;
            if (parsed is not null && locales is { HasAnyLocale: true })
            {
                parsed = parsed.WithLocales(locales);
            }

            string rawName = !string.IsNullOrWhiteSpace(fallbackTitle)
                ? fallbackTitle!
                : (parsed?.ResolveLocalizedName(_session.EffectivePreviewCultureName) ?? parsed?.Id ?? "widget");
            string safeBaseName = FileService.SanitizeFileSystemName(rawName);
            if (string.IsNullOrWhiteSpace(safeBaseName))
            {
                safeBaseName = parsed?.Id ?? "widget";
            }

            string exportPath = FileService.GetAvailablePath(
                Path.Combine(targetFolder, $"{safeBaseName}{CustomWidgetPackageService.SharePackageExtension}"));
            CustomWidgetExportReport report = await CustomWidgetPackageService.ExportSharePackageFromBundleAsync(
                manifestJson!,
                logicJs,
                locales,
                exportPath);

            string successMsg = _loc.Format("CustomWidget.Workshop.ExportSuccessFormat", Path.GetFileName(exportPath));
            if (report.SanitizedPathsCount > 0 || report.StrippedSecretsCount > 0)
            {
                successMsg = $"{successMsg} {_loc.T("CustomWidget.Package.SanitizedNotice")}";
            }

            _shell.ShowPageMessage(InfoBarSeverity.Success, string.Empty, successMsg, null);
            DeskBox.Services.ShellLaunchService.FireAndForgetRevealInExplorer(exportPath);
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] Export package failed: {ex.Message}");
            _shell.ShowPageMessage(InfoBarSeverity.Error, string.Empty, ex.Message, null);
        }
    }

    private const string DraftSkeletonManifestJson = """
        {
          "schemaVersion": 1,
          "id": "custom.draft",
          "name": "Draft Widget",
          "version": "1.0.0",
          "author": "DeskBox",
          "description": "External Agent draft workspace",
          "icon": "sparkles",
          "origin": "agent",
          "minSize": { "width": 260, "height": 200 },
          "defaultSize": { "width": 320, "height": 260 },
          "state": {},
          "collections": {},
          "root": "main",
          "elements": {
            "main": {
              "type": "Stack",
              "spacing": 8,
              "children": ["ready_text"]
            },
            "ready_text": {
              "type": "Text",
              "text": "Ready for external Agent preview.",
              "style": "bodyStrong"
            }
          }
        }
        """;

    internal async Task CopyAgentKickoffPromptAsync(string? idea)
    {
        string trimmed = idea?.Trim() ?? string.Empty;
        if (trimmed.Length > 0)
        {
            _prefs.SetPreferredStudioChannel(CustomWidgetStudioPreferencesStore.ChannelAgentMcp);
            await _shell.Generation.BeginGenerationAsync(trimmed);
            return;
        }

        try
        {
            string prompt = CustomWidgetAgentConnectorService.BuildStudioAgentMcpPrompt(
                userIdea: string.Empty,
                uiLanguage: _loc.CurrentCultureName,
                targetWidgetId: _session.TargetWidgetId,
                targetWidgetName: _session.TargetWidgetName,
                currentManifestJson: _session.CurrentManifestJson,
                briefMarkdown: _session.BriefMarkdown,
                targetNodeContext: StudioManifestInspector.FormatTargetNodePromptContext(_session.CurrentManifestJson, _session.SelectedTargetNode?.NodePath),
                pinnedCapabilityIds: _session.ResolveEffectivePinnedCapabilitiesForPrompt(null),
                isCapsuleViewport: _session.IsCapsulePreviewMode,
                currentLogicJs: _session.CurrentLogicJs,
                currentLocales: _session.CurrentLocales);
            _shell.SetClipboardText(prompt);
            _shell.ShowPageMessage(
                InfoBarSeverity.Success,
                string.Empty,
                _loc.T("CustomWidget.Workshop.AgentTaskCopied"),
                null);
        }
        catch (Exception ex)
        {
            _shell.ShowFailureMessage(
                "CustomWidget.Workshop.Failure.ClipboardTitle",
                "CustomWidget.Workshop.Failure.ClipboardBody",
                ex);
        }
    }

    internal Task StartAgentMcpFlowAsync(string prompt, string? contextJson)
    {
        _shell.Generation.CancelGeneration();
        _shell.Generation.StopWaitingElapsedTimer();
        DisposeCodeToolWatcher();

        string fullPrompt = CustomWidgetAgentConnectorService.BuildStudioAgentMcpPrompt(
            userIdea: prompt,
            uiLanguage: _loc.CurrentCultureName,
            targetWidgetId: _session.TargetWidgetId,
            targetWidgetName: _session.TargetWidgetName,
            currentManifestJson: contextJson,
            manifestFilePath: null,
            briefMarkdown: _session.BriefMarkdown,
            targetNodeContext: StudioManifestInspector.FormatTargetNodePromptContext(contextJson, _session.SelectedTargetNode?.NodePath),
            pinnedCapabilityIds: _session.ResolveEffectivePinnedCapabilitiesForPrompt(prompt),
            isCapsuleViewport: _session.IsCapsulePreviewMode,
            currentLogicJs: _session.CurrentLogicJs,
            currentLocales: _session.CurrentLocales);

        _shell.SetClipboardText(fullPrompt);

        _shell.ChatPanel.ClearMcpActivities();
        _session.WaitingKind = WaitingKind.AgentMcp;
        _session.IsInPlaceGenerating = true;
        _shell.ChatPanel.ChatStickToBottom = true;

        if (_session.Page != StudioPage.Preview)
        {
            _shell.StageViewport.ShowPreviewPage(justLoaded: false);
        }
        else
        {
            if (_shell.ChatPanel.RefineTextBox is not null)
            {
                _shell.ChatPanel.RefineTextBox.Text = string.Empty;
                _session.RefineDraftIdea = string.Empty;
            }
            if (_shell.PageInfoBar is not null)
            {
                _shell.PageInfoBar.IsOpen = false;
                _shell.PageInfoBar.Visibility = Visibility.Collapsed;
            }
            _shell.ChatPanel.RefreshInPlaceGenerationChrome();
        }

        return Task.CompletedTask;
    }

    internal Task OnExternalAgentWidgetUpserted(
        string widgetId,
        string widgetName,
        string manifestJson,
        string? logicJs,
        bool hasLogicJs,
        CustomWidgetLocaleCatalog? locales,
        bool hasLocales,
        long? sourceCommitEpoch = null)
    {
        if (_shell.IsClosed || string.IsNullOrWhiteSpace(manifestJson))
        {
            return Task.CompletedTask;
        }

        long notificationEpoch = sourceCommitEpoch ?? _session.CommitEpoch;
        if (notificationEpoch != _session.CommitEpoch)
        {
            return Task.CompletedTask;
        }

        bool isWaitingMcp = _session.IsInPlaceGenerating && _session.WaitingKind == WaitingKind.AgentMcp;
        bool matchesCurrentTarget = !string.IsNullOrWhiteSpace(_session.TargetWidgetId) &&
            string.Equals(_session.TargetWidgetId, widgetId, StringComparison.OrdinalIgnoreCase);
        bool isAgentChannelCreateDraft = string.IsNullOrWhiteSpace(_session.TargetWidgetId) &&
            string.Equals(_prefs.PreferredStudioChannel, CustomWidgetStudioPreferencesStore.ChannelAgentMcp, StringComparison.OrdinalIgnoreCase);

        if (!isWaitingMcp && !matchesCurrentTarget && !isAgentChannelCreateDraft)
        {
            return Task.CompletedTask;
        }

        StudioCommitLease? lease = TryBeginCoordinatedCommit();
        if (lease is null)
        {
            // Keep only identity while another commit is active. The payload is reread
            // after the lease is released so a stale notification cannot overwrite newer work.
            lock (_deferredUpsertGate)
            {
                if (_deferredExternalUpsertWidgetEpochs.TryGetValue(widgetId, out DeferredExternalUpsert? existing) &&
                    existing.Epoch == notificationEpoch)
                {
                    _deferredExternalUpsertWidgetEpochs[widgetId] = existing with
                    {
                        HasLogicJs = existing.HasLogicJs || hasLogicJs,
                        HasLocales = existing.HasLocales || hasLocales
                    };
                }
                else
                {
                    _deferredExternalUpsertWidgetEpochs[widgetId] = new DeferredExternalUpsert(
                        notificationEpoch,
                        hasLogicJs,
                        hasLocales);
                }
                if (Volatile.Read(ref _deferredExternalUpsertDrainRunning) != 0)
                {
                    Interlocked.Exchange(ref _deferredExternalUpsertDrainRequested, 1);
                }
            }
            _shell.DispatcherQueue.TryEnqueue(() => _ = DrainDeferredExternalUpsertAsync());
            return Task.CompletedTask;
        }

        return HandleExternalAgentWidgetUpsertedAsync(
            lease,
            widgetId,
            widgetName,
            matchesCurrentTarget,
            manifestJson,
            logicJs,
            hasLogicJs,
            locales,
            hasLocales,
            notificationEpoch);
    }

    private async Task HandleExternalAgentWidgetUpsertedAsync(
        StudioCommitLease lease,
        string widgetId,
        string widgetName,
        bool matchesCurrentTarget,
        string manifestJson,
        string? logicJs,
        bool hasLogicJs,
        CustomWidgetLocaleCatalog? locales,
        bool hasLocales,
        long sourceCommitEpoch)
    {
        bool commitAcknowledged = false;
        bool wasCreateMode = string.IsNullOrWhiteSpace(_session.TargetWidgetId);
        try
        {
            if (sourceCommitEpoch != _session.CommitEpoch)
            {
                return;
            }

            if (_session.IsCommittingPendingAgentStage &&
                _pendingCommit is not null &&
                string.Equals(_pendingCommit.ResolvedWidgetId, widgetId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _shell.Generation.StopWaitingElapsedTimer();
            _session.TargetWidgetId = widgetId;
            if (!string.IsNullOrWhiteSpace(widgetName))
            {
                _session.TargetWidgetName = widgetName;
            }

            bool bundleChanged =
                !string.Equals(
                    CustomWidgetAgentStageStore.ComputeManifestHash(_session.CurrentManifestJson ?? string.Empty),
                    CustomWidgetAgentStageStore.ComputeManifestHash(manifestJson),
                    StringComparison.Ordinal) ||
                !string.Equals(_session.CurrentLogicJs ?? string.Empty, hasLogicJs ? logicJs ?? string.Empty : _session.CurrentLogicJs ?? string.Empty, StringComparison.Ordinal) ||
                !string.Equals(
                    _session.CurrentLocales?.ComputeSha256() ?? string.Empty,
                    hasLocales ? locales?.ComputeSha256() ?? string.Empty : _session.CurrentLocales?.ComputeSha256() ?? string.Empty,
                    StringComparison.Ordinal);
            if (matchesCurrentTarget && !bundleChanged)
            {
                return;
            }

            if (bundleChanged)
            {
                bool applied = _shell.Generation.HandleManifestCandidate(
                    manifestJson,
                    _session.PendingPrompt,
                    _loc.T("CustomWidget.Workshop.History.AgentMcp"),
                    source: "ai",
                    fencedLogicJs: hasLogicJs ? logicJs : null,
                    externalLocales: hasLocales ? locales : null,
                    hasExplicitExternalFiles: hasLogicJs && hasLocales,
                    hasExplicitLogicJsOverride: hasLogicJs,
                    hasExplicitLocalesOverride: hasLocales);
                if (!applied)
                {
                    return;
                }
            }

            StudioCommitSnapshot snapshot = _session.CaptureCommitSnapshot(lease);
            _pendingCommit = new PendingStudioCommit(snapshot, widgetId, wasCreateMode, "agent-external");
            await _session.PersistCommitOverridesAsync(widgetId, snapshot, _shell);
            await CompleteAcknowledgedCommitAsync(
                lease,
                _pendingCommit,
                snapshot.ManifestJson,
                closeAfterCommit: true,
                onAcknowledged: () => commitAcknowledged = true);
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] External Agent commit failed: {ex.Message}");
            _shell.ShowFailureMessage(
                "CustomWidget.Workshop.Failure.SaveTitle",
                "CustomWidget.Workshop.Failure.SaveBody",
                ex);
        }
        finally
        {
            EnsureDeferredPreviewDrainBarrier();
            lease.Dispose();
            if (!commitAcknowledged)
            {
                ResumeCodeToolWatcherAfterCommitFailure();
            }
            await DrainDeferredExternalUpsertAsync();
        }
    }

    private async Task CompleteAcknowledgedCommitAsync(
        StudioCommitLease lease,
        PendingStudioCommit receipt,
        string committedManifestJson,
        bool closeAfterCommit,
        string? commitSuccessTitleKey = null,
        Action? onAcknowledged = null)
    {
        if (!lease.IsCurrent || !ReferenceEquals(_pendingCommit, receipt))
        {
            throw new InvalidOperationException("The Studio commit receipt is no longer current.");
        }

        if (!_session.IsCommitSnapshotCurrent(receipt.Snapshot, receipt.ResolvedWidgetId))
        {
            throw new InvalidOperationException("The Studio commit input changed before persistence.");
        }

        IReadOnlyList<StudioPersistedRevision> committedRevisions =
            BuildCommittedRevisions(receipt.Snapshot, committedManifestJson, receipt.CommitSource);
        if (receipt.WasEdit)
        {
            _sessionStore.SaveCommittedWidgetSession(
                receipt.ResolvedWidgetId,
                receipt.Snapshot.BriefMarkdown,
                committedRevisions,
                receipt.Snapshot.ChatMessages,
                preserveDraft: true);
        }
        else
        {
            _sessionStore.PromoteCreateSessionToWidget(
                receipt.ResolvedWidgetId,
                receipt.Snapshot.BriefMarkdown,
                committedRevisions,
                receipt.Snapshot.ChatMessages,
                preserveDraft: true);
        }

        if (!_session.TryAcknowledgeCommit(receipt.Snapshot, receipt.ResolvedWidgetId, committedManifestJson))
        {
            throw new InvalidOperationException("The Studio commit input changed before acknowledgement.");
        }
        onAcknowledged?.Invoke();

        try
        {
            _sessionStore.DiscardWidgetDraft(receipt.ResolvedWidgetId);
            if (!receipt.WasEdit)
            {
                _sessionStore.DiscardCreateDraft();
            }
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] Committed session draft cleanup failed: {ex.Message}");
        }

        if (!string.Equals(_session.TargetWidgetId, receipt.ResolvedWidgetId, StringComparison.OrdinalIgnoreCase))
        {
            _session.TargetWidgetId = receipt.ResolvedWidgetId;
        }
        if (!receipt.WasEdit)
        {
            _session.IsExternalImportSession = false;
            _session.TargetWidgetName = _session.TargetWidgetName ?? _loc.T("CustomWidget.Title");
            _shell.UpdateWindowTitle();
        }

        _session.PendingAgentStageId = null;
        _session.PendingAgentStageManifest = null;
        _session.UncommittedEditCount = 0;
        _session.HasDirtySettingOverrides = false;
        _session.HasDirtyChromeModeOverride = false;
        _session.Committed = closeAfterCommit;
        DisposeCodeToolWatcher();
        _pendingCommit = null;

        _shell.RecordStudioCommitDiagnostic(
            commitSource: receipt.CommitSource,
            widgetId: receipt.ResolvedWidgetId,
            wasEdit: receipt.WasEdit,
            manifestJson: committedManifestJson,
            logicJs: receipt.Snapshot.LogicJs);

        try
        {
            if ((receipt.WasParkedOrHidden || _prefs.LocateOnDesktopAfterCommit) && _hostBridge.HasWidgetManager)
            {
                await _hostBridge.LocateCustomWidgetAsync(receipt.ResolvedWidgetId);
            }
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] Locate committed widget failed: {ex.Message}");
        }

        string titleKey = commitSuccessTitleKey ?? (!receipt.WasEdit || receipt.WasParkedOrHidden
            ? "CustomWidget.Workshop.Placed.Title"
            : "CustomWidget.Workshop.Saved.Title");
        if (closeAfterCommit)
        {
            _hostBridge.ShowNotification(_loc.T(titleKey), _loc.T("CustomWidget.Workshop.Placed.Body"));
            _shell.AllowClose = true;
            _shell.Close();
            return;
        }

        _session.Committed = false;
        _shell.BeginHydrateEditBaselineStorePayload(receipt.ResolvedWidgetId);
        _shell.StageViewport.SyncHeaderCommitActionsForCurrentMode();
        _shell.ShowPageMessage(InfoBarSeverity.Success, string.Empty, _loc.T(titleKey), null);
        _shell.ChatPanel.RefreshInPlaceGenerationChrome(refreshStream: false);
        _shell.ChatPanel.RefreshRevisionChrome();
    }

    private IReadOnlyList<StudioPersistedRevision> BuildCommittedRevisions(
        StudioCommitSnapshot snapshot,
        string committedManifestJson,
        string source)
    {
        int selectedIndex = -1;
        for (int i = 0; i < snapshot.Revisions.Count; i++)
        {
            if (string.Equals(snapshot.Revisions[i].RevisionId, snapshot.RevisionId, StringComparison.Ordinal))
            {
                selectedIndex = i;
                break;
            }
        }

        IReadOnlyList<StudioPersistedRevision> history = selectedIndex >= 0
            ? snapshot.Revisions.Take(selectedIndex + 1).ToList()
            : snapshot.Revisions;
        return CustomWidgetStudioSessionStore.MarkCommittedRevision(
            history,
            committedManifestJson,
            source: source,
            committedLogicJs: snapshot.LogicJs,
            committedLocales: snapshot.Locales);
    }

    private void UpdateCurrentRevisionBundleForCommit(
        string manifestJson,
        string? logicJs,
        CustomWidgetLocaleCatalog? locales)
    {
        if (_session.RevisionIndex < 0 || _session.RevisionIndex >= _session.Revisions.Count)
        {
            throw new InvalidOperationException("The Studio session has no selected revision to commit.");
        }

        CustomWidgetLocaleCatalog? normalizedLocales = locales is { HasAnyLocale: true } ? locales : null;
        StudioPersistedRevision current = _session.Revisions[_session.RevisionIndex];
        _session.Revisions[_session.RevisionIndex] = current with
        {
            ManifestJson = manifestJson,
            ManifestSha256 = CustomWidgetStudioSessionStore.ComputeManifestSha256(
                manifestJson,
                logicJs,
                normalizedLocales),
            LogicJs = string.IsNullOrWhiteSpace(logicJs) ? null : logicJs,
            Locales = normalizedLocales
        };
    }

    private async Task DrainDeferredExternalUpsertAsync()
    {
        if (Interlocked.CompareExchange(ref _deferredExternalUpsertDrainRunning, 1, 0) != 0)
        {
            lock (_deferredUpsertGate)
            {
                if (_deferredExternalUpsertWidgetEpochs.Count > 0)
                {
                    Interlocked.Exchange(ref _deferredExternalUpsertDrainRequested, 1);
                }
            }
            return;
        }

        EnsureDeferredPreviewDrainBarrier();
        try
        {
            while (!_shell.IsClosed && !_session.IsCommitting &&
                   !_session.IsPackageImportInProgress && !_session.IsSettingsMutationInProgress &&
                   !_session.IsExternalPreviewTransitionInProgress && !_session.IsI18nQueueRunning &&
                   !(_session.IsInPlaceGenerating && _session.WaitingKind != WaitingKind.AgentMcp) &&
                   !_isCodeToolResyncPending)
            {
                KeyValuePair<string, DeferredExternalUpsert> deferredItem = default;
                bool hasDeferredItem = false;
                lock (_deferredUpsertGate)
                {
                    if (_deferredExternalUpsertWidgetEpochs.Count > 0)
                    {
                        deferredItem = _deferredExternalUpsertWidgetEpochs.First();
                        _deferredExternalUpsertWidgetEpochs.Remove(deferredItem.Key);
                        hasDeferredItem = true;
                    }
                }
                if (!hasDeferredItem)
                {
                    return;
                }

                string deferredWidgetId = deferredItem.Key;
                if (deferredItem.Value.Epoch != _session.CommitEpoch)
                {
                    continue;
                }

                CustomWidgetDefinitionSnapshot? definition =
                    StudioManifestInspector.TryReadWidgetDefinitionSnapshot(deferredWidgetId, _hostBridge.Log);
                string? manifestJson = definition?.ManifestJson;
                if (string.IsNullOrWhiteSpace(manifestJson))
                {
                    continue;
                }

                string? logicJs = definition?.LogicJs;
                if (string.IsNullOrWhiteSpace(logicJs))
                {
                    logicJs = null;
                }
                CustomWidgetLocaleCatalog? locales = definition?.Locales is { HasAnyLocale: true } loadedLocales
                    ? loadedLocales
                    : null;
                string? diskName = CustomWidgetManifestParser.Parse(manifestJson).Manifest?.Name;
                string widgetName = string.Equals(_session.TargetWidgetId, deferredWidgetId, StringComparison.OrdinalIgnoreCase)
                    ? (_session.TargetWidgetName ?? string.Empty)
                    : (diskName ?? string.Empty);
                await OnExternalAgentWidgetUpserted(
                    widgetId: deferredWidgetId,
                    widgetName: widgetName,
                    manifestJson: manifestJson,
                    logicJs: logicJs,
                    hasLogicJs: deferredItem.Value.HasLogicJs,
                    locales: locales,
                    hasLocales: deferredItem.Value.HasLocales,
                    sourceCommitEpoch: deferredItem.Value.Epoch);
            }
        }
        finally
        {
            bool hasDeferredItems;
            bool shouldRetry;
            lock (_deferredUpsertGate)
            {
                Volatile.Write(ref _deferredExternalUpsertDrainRunning, 0);
                hasDeferredItems = _deferredExternalUpsertWidgetEpochs.Count > 0;
                shouldRetry = Interlocked.Exchange(ref _deferredExternalUpsertDrainRequested, 0) != 0 && hasDeferredItems;
            }

            if (!hasDeferredItems || _shell.IsClosed)
            {
                if (Interlocked.Exchange(ref _refreshStageBannerAfterDeferredDrain, 0) != 0 && !_shell.IsClosed)
                {
                    _shell.RefreshIncomingAgentStageBannerAfterPackageImport();
                }
                ReleaseDeferredPreviewDrainBarrier();
            }

            if (shouldRetry && !_shell.IsClosed)
            {
                _shell.DispatcherQueue.TryEnqueue(() => _ = DrainDeferredExternalUpsertAsync());
            }
        }
    }

    private void EnsureDeferredPreviewDrainBarrier()
    {
        lock (_deferredPreviewBarrierGate)
        {
            _deferredPreviewDrainBarrier ??= _session.BeginExternalPreviewDrainBarrier();
        }
    }

    private void ReleaseDeferredPreviewDrainBarrier()
    {
        IDisposable? barrier;
        lock (_deferredPreviewBarrierGate)
        {
            barrier = _deferredPreviewDrainBarrier;
            _deferredPreviewDrainBarrier = null;
        }
        barrier?.Dispose();
    }

    internal Task DrainDeferredExternalUpsertIfIdleAsync() => DrainDeferredExternalUpsertAsync();

    internal async Task OpenInCodeToolAsync(string? idea)
    {
        // External editors write files directly and cannot participate in the
        // definition-generation transaction. Always give them an isolated draft,
        // including edit sessions; the normal Studio commit path publishes it.
        string workspace = _sessionStore.GetCreateDraftDirectory();
        string seedJson = !string.IsNullOrWhiteSpace(_session.CurrentManifestJson)
            ? _session.CurrentManifestJson!
            : DraftSkeletonManifestJson;

        try
        {
            Directory.CreateDirectory(workspace);
            string manifestPath = Path.Combine(workspace, "manifest.json");
            _session.TouchDraftWriteTick();
            CustomWidgetStorageFileOps.ReplaceTextFileAtomically(manifestPath, seedJson);

            string logicPath = Path.Combine(workspace, CustomWidgetDataStore.LogicScriptFileName);
            if (!string.IsNullOrWhiteSpace(_session.CurrentLogicJs))
            {
                CustomWidgetStorageFileOps.ReplaceTextFileAtomically(logicPath, _session.CurrentLogicJs!);
            }
            else
            {
                CustomWidgetStorageFileOps.DeleteFileIfExists(logicPath);
            }

            string localesDir = Path.Combine(workspace, CustomWidgetDataStore.LocalesDirectoryName);
            if (_session.CurrentLocales is { HasAnyLocale: true } draftLocales)
            {
                draftLocales.WriteToDirectoryAtomically(localesDir);
            }
            else if (Directory.Exists(localesDir))
            {
                CustomWidgetStorageFileOps.DeleteDirectoryRecursive(localesDir);
            }
            _session.TouchDraftWriteTick();

            await SyncWorkspaceBriefAsync(workspace);
            await CustomWidgetTemplates.EnsureAgentWorkspacePreparedAsync(
                workspace,
                _session.IsEditMode ? _session.TargetWidgetId : null,
                idea);
            _shell.SetClipboardText(CustomWidgetTemplates.BuildLocalAgentPrompt(
                idea ?? string.Empty,
                Path.Combine(workspace, "SKILL.md"),
                manifestPath,
                workspace,
                _session.SelectedEmoji,
                _loc.CurrentCultureName,
                _session.ResolveEffectivePinnedCapabilitiesForPrompt(idea)));
            CustomWidgetAgentConnectorService.TryOpenWorkspaceInEditor(workspace, _prefs.PreferredCodeEditor);
            StartCodeToolWatcher(workspace);
            _shell.ShowPageMessage(InfoBarSeverity.Informational, string.Empty, _loc.T("CustomWidget.Workshop.CodeTool.Hint"), null);
        }
        catch (Exception ex)
        {
            _shell.ShowFailureMessage(
                "CustomWidget.Workshop.Failure.OpenToolTitle",
                "CustomWidget.Workshop.Failure.OpenToolBody",
                ex);
        }
    }

    private async Task SyncWorkspaceBriefAsync(string workspaceDirectory)
    {
        if (string.IsNullOrWhiteSpace(_session.BriefMarkdown))
        {
            return;
        }

        string briefPath = Path.Combine(workspaceDirectory, CustomWidgetStudioSessionStore.BriefFileName);
        await File.WriteAllTextAsync(briefPath, _session.BriefMarkdown.Trim() + Environment.NewLine, Encoding.UTF8);
    }

    private void StartCodeToolWatcher(string workspace, bool preserveCommitResync = false)
    {
        if (preserveCommitResync)
        {
            PauseCodeToolWatcherForCommit();
        }
        else
        {
            DisposeCodeToolWatcher();
        }
        _codeToolWatcherWorkspace = workspace;
        try
        {
            var watcher = new FileSystemWatcher(workspace)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime
            };
            static bool IsWatchedWorkspaceFile(string? name)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    return false;
                }

                if (string.Equals(name, "manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, CustomWidgetDataStore.LogicScriptFileName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, CustomWidgetStudioSessionStore.BriefFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string normalized = name.Replace('\\', '/');
                return normalized.StartsWith("locales/", StringComparison.OrdinalIgnoreCase) &&
                       normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                       !normalized.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
            }

            watcher.Changed += (_, e) =>
            {
                if (IsWatchedWorkspaceFile(e.Name)) ScheduleCodeToolReload(workspace);
            };
            watcher.Created += (_, e) =>
            {
                if (IsWatchedWorkspaceFile(e.Name)) ScheduleCodeToolReload(workspace);
            };
            watcher.Deleted += (_, e) =>
            {
                if (IsWatchedWorkspaceFile(e.Name)) ScheduleCodeToolReload(workspace);
            };
            watcher.Renamed += (_, e) =>
            {
                if (IsWatchedWorkspaceFile(e.Name) || IsWatchedWorkspaceFile(e.OldName))
                {
                    ScheduleCodeToolReload(workspace);
                }
            };
            watcher.EnableRaisingEvents = true;
            _codeToolWatcher = watcher;
        }
        catch (Exception ex)
        {
            _hostBridge.Log($"[CustomWidgetStudio] Code tool watcher failed: {ex.Message}");
        }
    }

    private void ScheduleCodeToolReload(string workspace)
    {
        long elapsed = _session.ElapsedSinceLastDraftWriteMs();
        if (!_isCodeToolResyncPending && elapsed is >= 0 and < 450)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_codeToolWatcherLock)
        {
            _codeToolDebounceCts?.Cancel();
            _codeToolDebounceCts?.Dispose();
            cts = new CancellationTokenSource();
            _codeToolDebounceCts = cts;
        }

        CancellationToken token = cts.Token;
        long watcherGeneration = Volatile.Read(ref _codeToolWatcherGeneration);
        bool resyncApplied = false;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(220, token);
                string manifestPath = Path.Combine(workspace, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    return;
                }

                string text = await File.ReadAllTextAsync(manifestPath, Encoding.UTF8, token);
                string logicPath = Path.Combine(workspace, CustomWidgetDataStore.LogicScriptFileName);
                string? diskLogicJs = File.Exists(logicPath)
                    ? await File.ReadAllTextAsync(logicPath, Encoding.UTF8, token)
                    : null;
                if (string.IsNullOrWhiteSpace(diskLogicJs))
                {
                    diskLogicJs = null;
                }

                string localesDir = Path.Combine(workspace, CustomWidgetDataStore.LocalesDirectoryName);
                CustomWidgetLocaleCatalog loadedCatalog = CustomWidgetLocaleCatalog.LoadFromDirectory(localesDir);
                CustomWidgetLocaleCatalog? diskLocales = loadedCatalog.HasAnyLocale ? loadedCatalog : null;

                string briefPath = Path.Combine(workspace, CustomWidgetStudioSessionStore.BriefFileName);
                string? diskBrief = File.Exists(briefPath)
                    ? await File.ReadAllTextAsync(briefPath, Encoding.UTF8, token)
                    : null;
                if (string.IsNullOrWhiteSpace(text))
                {
                    return;
                }

                _shell.DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_shell.IsClosed && !token.IsCancellationRequested &&
                        watcherGeneration == Volatile.Read(ref _codeToolWatcherGeneration) &&
                        !_session.IsCommitting)
                    {
                        bool briefChanged = !string.IsNullOrWhiteSpace(diskBrief) &&
                            !string.Equals(_session.BriefMarkdown, diskBrief!.Trim(), StringComparison.Ordinal);
                        if (!string.IsNullOrWhiteSpace(diskBrief))
                        {
                            _session.BriefMarkdown = diskBrief!.Trim();
                        }

                        bool bundleChanged =
                            !string.Equals(text, _session.CurrentManifestJson, StringComparison.Ordinal) ||
                            !string.Equals(diskLogicJs ?? string.Empty, _session.CurrentLogicJs ?? string.Empty, StringComparison.Ordinal) ||
                            !string.Equals(
                                diskLocales?.ComputeSha256() ?? string.Empty,
                                _session.CurrentLocales?.ComputeSha256() ?? string.Empty,
                                StringComparison.Ordinal);
                        bool bundleApplied = !bundleChanged;
                        if (bundleChanged)
                        {
                            if (_session.Page != StudioPage.Waiting)
                            {
                                _session.PageBeforeWaiting = _session.Page;
                            }

                            bundleApplied = _shell.Generation.HandleManifestCandidate(
                                text,
                                null,
                                _loc.T("CustomWidget.Workshop.History.CodeTool"),
                                source: "external",
                                fencedLogicJs: diskLogicJs,
                                externalLocales: diskLocales,
                                hasExplicitExternalFiles: true);
                        }

                        if (bundleApplied)
                        {
                            resyncApplied = true;
                            if (briefChanged || bundleChanged)
                            {
                                _pendingCommit = null;
                            }
                        }
                    }
                });
            }
            catch
            {
            }
            finally
            {
                _shell.DispatcherQueue.TryEnqueue(() =>
                {
                    bool isCurrentTask = false;
                    if (!_shell.IsClosed &&
                        !token.IsCancellationRequested &&
                        watcherGeneration == Volatile.Read(ref _codeToolWatcherGeneration))
                    {
                        lock (_studioOperationGate)
                        {
                            if (!_session.IsCommitting &&
                                watcherGeneration == Volatile.Read(ref _codeToolWatcherGeneration))
                            {
                                lock (_codeToolWatcherLock)
                                {
                                    isCurrentTask = ReferenceEquals(_codeToolDebounceCts, cts);
                                    if (isCurrentTask)
                                    {
                                        _codeToolDebounceCts = null;
                                        cts.Dispose();
                                    }
                                }

                                if (isCurrentTask && resyncApplied)
                                {
                                    _isCodeToolResyncPending = false;
                                }
                            }
                        }

                        if (isCurrentTask && resyncApplied)
                        {
                            _ = DrainDeferredExternalUpsertAsync();
                        }
                    }
                });
            }
        }, token);
    }

    private void PauseCodeToolWatcherForCommit()
    {
        lock (_codeToolWatcherLock)
        {
            Interlocked.Increment(ref _codeToolWatcherGeneration);
            try
            {
                _codeToolDebounceCts?.Cancel();
                _codeToolDebounceCts?.Dispose();
            }
            catch
            {
            }
            _codeToolDebounceCts = null;
        }

        if (_codeToolWatcher is not null)
        {
            try
            {
                _codeToolWatcher.EnableRaisingEvents = false;
                _codeToolWatcher.Dispose();
            }
            catch
            {
            }
            _codeToolWatcher = null;
        }
    }

    private void ResumeCodeToolWatcherAfterCommitFailure()
    {
        string? workspace = _codeToolWatcherWorkspace;
        if (_shell.IsClosed || string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
        {
            return;
        }

        lock (_studioOperationGate)
        {
            _isCodeToolResyncPending = true;
        }
        StartCodeToolWatcher(workspace, preserveCommitResync: true);
        ScheduleCodeToolReload(workspace);
    }

    internal void DisposeCodeToolWatcher()
    {
        PauseCodeToolWatcherForCommit();
        _codeToolWatcherWorkspace = null;
        lock (_studioOperationGate)
        {
            _isCodeToolResyncPending = false;
        }
    }

    internal static bool ShouldRevealOnEditCommit(bool wasParkedOrHidden, bool locateOnDesktopAfterCommit) =>
        wasParkedOrHidden || locateOnDesktopAfterCommit;

    internal async Task CommitAsync(Button commitButton, bool closeAfterCommit = false)
    {
        string? json = _session.CurrentManifestJson;
        if (string.IsNullOrWhiteSpace(json) || !_hostBridge.HasWidgetManager)
        {
            return;
        }

        StudioCommitLease? lease = TryBeginCoordinatedCommit();
        if (lease is null)
        {
            return;
        }

        PendingStudioCommit? retryReceipt = _pendingCommit is { ResolvedWidgetId: not null } pending &&
            pending.Snapshot.Epoch == _session.CommitEpoch &&
            (pending.CommitSource is "manual" or "ai" or "agent-stage") &&
            _session.IsCommitSnapshotCurrent(pending.Snapshot, pending.ResolvedWidgetId)
                ? pending
                : null;
        if (_pendingCommit is { } previousReceipt && retryReceipt is null &&
            (previousReceipt.Snapshot.Epoch != _session.CommitEpoch ||
             previousReceipt.CommitSource is "manual" or "ai"))
        {
            _pendingCommit = null;
        }

        // P2：外部 Agent 的待确认暂存必须经 Bridge 的 stage_commit 落盘，
        // 这样校验、stageId 一次性消费与审计都留在同一条写入路径上。
        string? stagedId = _session.PendingAgentStageId;
        string? abandonedStageId = retryReceipt?.AgentStageId;
        if (!string.IsNullOrWhiteSpace(stagedId) && retryReceipt is null)
        {
            if (string.Equals(json, _session.PendingAgentStageManifest, StringComparison.Ordinal))
            {
                await CommitPendingAgentStageAsync(commitButton, stagedId, lease);
                return;
            }

            // 用户在预览里又改了内容 = 已经转成一次本地创作。此时改走常规提交路径，
            // 丢弃旧暂存目录并在落盘后登记 committed 幂等记录，防止用户随后在 Agent 聊天里
            // 再次回复「确认提交」时报错或用未微调版本覆盖桌面。
            abandonedStageId = stagedId;
            try
            {
                await _hostBridge.DiscardAgentStageAsync(stagedId);
            }
            catch (Exception ex)
            {
                _hostBridge.Log("[AgentStage] discard after local edit failed: " + ex.Message);
            }

            _session.PendingAgentStageId = null;
            _session.PendingAgentStageManifest = null;
        }

        commitButton.IsEnabled = false;
        if (_shell.ChatPanel.CommitButton is not null)
        {
            _shell.ChatPanel.CommitButton.IsEnabled = false;
        }
        if (_shell.ChatPanel.ApplyInPlaceButton is not null)
        {
            _shell.ChatPanel.ApplyInPlaceButton.IsEnabled = false;
        }
        bool commitAcknowledged = false;
        try
        {
            StudioCommitSnapshot? commitSnapshot = retryReceipt?.Snapshot;
            bool wasEdit = retryReceipt?.WasEdit ?? _session.IsEditMode;
            if (retryReceipt is null && !wasEdit && _session.IsExternalImportSession && !_session.HasPromptedFirstRunSetupInSession)
            {
                CustomWidgetManifest? preCommitManifest = CustomWidgetManifestParser.Parse(json).Manifest;
                if (preCommitManifest is not null)
                {
                    if (_session.CurrentLocales is { HasAnyLocale: true })
                    {
                        preCommitManifest = preCommitManifest.WithLocales(_session.CurrentLocales);
                    }

                    CustomWidgetSetupInspection setupCheck = CustomWidgetOnboardingHelper.InspectFirstRunSetupRequirements(
                        preCommitManifest,
                        _session.EffectivePreviewCultureName,
                        _session.SessionSettingOverrides,
                        _session.SessionSecretOverrides);
                    if (setupCheck.RequiresAttention)
                    {
                        await _shell.PromptAndApplyFirstRunSetupInStudioAsync(allowDuringCommit: true);
                    }
                }
            }

            if (retryReceipt is null && wasEdit && !string.IsNullOrWhiteSpace(_session.TargetWidgetId))
            {
                bool proceed = await VerifyOrMigrateStoreDataBeforeCommitAsync(_session.TargetWidgetId!, json);
                if (!proceed)
                {
                    commitButton.IsEnabled = true;
                    _shell.ChatPanel.RefreshInPlaceGenerationChrome(refreshStream: false);
                    return;
                }
            }

            CustomWidgetViewModel? previewVm = !wasEdit && retryReceipt is null ? _shell.StageViewport.PreviewVm : null;
            CustomWidgetStorePayload? userSeedPayload = retryReceipt?.UserSeedPayload ?? previewVm?.BuildUserEnteredStoreSeedPayload();
            string? sampleDataJsonForCreate = retryReceipt?.SampleDataJson ??
                (!wasEdit && retryReceipt is null && !_session.IsSampleDataMutedInPreview
                    ? _session.PreviewSampleDataJson
                    : null);
            Dictionary<string, List<CustomWidgetRecord>>? previewSampleCollectionsSnapshot = retryReceipt?.PreviewSampleCollections;
            if (previewSampleCollectionsSnapshot is null && !wasEdit && retryReceipt is null &&
                !_session.IsSampleDataMutedInPreview &&
                previewVm is not null &&
                (previewVm.HasPreviewSampleData || !string.IsNullOrWhiteSpace(sampleDataJsonForCreate)) &&
                previewVm.Collections.Count > 0)
            {
                previewSampleCollectionsSnapshot = new Dictionary<string, List<CustomWidgetRecord>>(StringComparer.Ordinal);
                foreach ((string colKey, List<CustomWidgetRecord> colRecs) in previewVm.Collections)
                {
                    if (colRecs.Count > 0)
                    {
                        previewSampleCollectionsSnapshot[colKey] = colRecs
                            .Select(static record => record.Clone())
                            .ToList();
                    }
                }
            }
            string? logicJsToCommit = retryReceipt is null ? _session.CurrentLogicJs : commitSnapshot!.LogicJs;
            CustomWidgetLocaleCatalog? localesToCommit = retryReceipt is null ? _session.CurrentLocales : commitSnapshot!.Locales;
            string jsonToCommit = retryReceipt is null
                ? CustomWidgetTemplates.SyncManifestScriptPropertyJson(json, logicJsToCommit)
                : commitSnapshot!.ManifestJson;
            if (retryReceipt is null)
            {
                jsonToCommit = _session.StampManifestProvenanceForCommit(jsonToCommit);
            }

            CustomWidgetManifest? prevManifestForMigration = null;
            CustomWidgetManifest? nextManifestForMigration = CustomWidgetManifestParser.Parse(jsonToCommit).Manifest;
            if (retryReceipt is null && wasEdit && !string.IsNullOrWhiteSpace(_session.TargetWidgetId))
            {
                CustomWidgetDataStore targetStore = CustomWidgetDataStore.ForWidget(_session.TargetWidgetId!);
                CustomWidgetDefinitionSnapshot? previousDefinition =
                    StudioManifestInspector.TryReadWidgetDefinitionSnapshot(_session.TargetWidgetId!, _hostBridge.Log);
                string? prevDiskManifestJson = previousDefinition?.ManifestJson;
                prevManifestForMigration = !string.IsNullOrWhiteSpace(prevDiskManifestJson)
                    ? CustomWidgetManifestParser.Parse(prevDiskManifestJson!).Manifest
                    : null;
                if (nextManifestForMigration is not null)
                {
                    await CustomWidgetHealthAnalyzer.MigratePromotedStateKeysToSettingsAsync(
                        targetStore,
                        prevManifestForMigration,
                        nextManifestForMigration);
                }
            }

            if (retryReceipt is null)
            {
                UpdateCurrentRevisionBundleForCommit(jsonToCommit, logicJsToCommit, localesToCommit);
                commitSnapshot = _session.CaptureCommitSnapshot(lease);
            }
            if (commitSnapshot is null || !_session.IsCommitSnapshotCurrent(
                    commitSnapshot,
                    retryReceipt?.ResolvedWidgetId ?? commitSnapshot.TargetWidgetId))
            {
                throw new InvalidOperationException("The Studio commit input changed before widget persistence.");
            }

            jsonToCommit = commitSnapshot.ManifestJson;
            logicJsToCommit = commitSnapshot.LogicJs;
            localesToCommit = commitSnapshot.Locales;

            GlanceWidgetInstanceInfo? info;
            bool wasParkedOrHidden = retryReceipt?.WasParkedOrHidden ??
                (wasEdit && !_shell.StageViewport.IsTargetWidgetVisibleOnDesktop());
            string? operationWidgetId = retryReceipt?.ResolvedWidgetId ?? commitSnapshot.TargetWidgetId ?? _session.TargetWidgetId;
            bool updateExistingWidget = wasEdit || retryReceipt is not null;
            bool sizeChanged = retryReceipt?.ResizeToDefault ??
                (prevManifestForMigration is not null &&
                 nextManifestForMigration is not null &&
                 (prevManifestForMigration.DefaultSize.Width != nextManifestForMigration.DefaultSize.Width ||
                  prevManifestForMigration.DefaultSize.Height != nextManifestForMigration.DefaultSize.Height));
            string commitSource = commitSnapshot.AiRevisionCount > 0 ? "ai" : "manual";
            if (retryReceipt is null)
            {
                _pendingCommit = new PendingStudioCommit(
                    commitSnapshot,
                    updateExistingWidget ? operationWidgetId : null,
                    wasEdit,
                    commitSource,
                    abandonedStageId,
                    wasParkedOrHidden,
                    sizeChanged,
                    userSeedPayload,
                    previewSampleCollectionsSnapshot,
                    sampleDataJsonForCreate);
            }

            if (updateExistingWidget)
            {
                if (string.IsNullOrWhiteSpace(operationWidgetId))
                {
                    throw new InvalidOperationException("The retry receipt has no resolved widget id.");
                }

                bool shouldReveal = ShouldRevealOnEditCommit(wasParkedOrHidden, _prefs.LocateOnDesktopAfterCommit);
                info = await _hostBridge.UpdateCustomWidgetManifestAsync(
                    operationWidgetId!,
                    jsonToCommit,
                    resizeToDefault: sizeChanged,
                    reveal: shouldReveal,
                    logicJs: logicJsToCommit,
                    updateLogicJs: true,
                    locales: localesToCommit,
                    updateLocales: true);
            }
            else
            {
                info = await _hostBridge.CreateCustomWidgetAsync(
                    $"json:{jsonToCommit}",
                    logicJsOverride: logicJsToCommit,
                    hasLogicJsOverride: true,
                    localesOverride: localesToCommit,
                    hasLocalesOverride: true,
                    initialSettings: null,
                    initialSecrets: null);
                if (!string.IsNullOrWhiteSpace(info?.Id))
                {
                    // Record the created target before any follow-up mutation so a failed
                    // Chrome write can retry as an update instead of creating a duplicate.
                    _session.TargetWidgetId = info.Id;
                    _session.TargetWidgetName = info.Name ?? _session.TargetWidgetName ?? _loc.T("CustomWidget.Title");
                    _session.IsExternalImportSession = false;
                    _shell.UpdateWindowTitle();
                    _pendingCommit = new PendingStudioCommit(
                        commitSnapshot,
                        info.Id,
                        wasEdit: false,
                        commitSource,
                        abandonedStageId,
                        wasParkedOrHidden: false,
                        resizeToDefault: false,
                        UserSeedPayload: userSeedPayload,
                        PreviewSampleCollections: previewSampleCollectionsSnapshot,
                        SampleDataJson: sampleDataJsonForCreate);
                }
            }

            string resolvedWidgetId = info?.Id ?? retryReceipt?.ResolvedWidgetId ?? operationWidgetId ?? string.Empty;
            if (string.IsNullOrWhiteSpace(resolvedWidgetId))
            {
                throw new InvalidOperationException("The widget host did not return a widget id.");
            }

            if (!wasEdit && retryReceipt is null)
            {
                _session.TargetWidgetId = resolvedWidgetId;
                _session.TargetWidgetName = info?.Name ?? _session.TargetWidgetName ?? _loc.T("CustomWidget.Title");
                _session.IsExternalImportSession = false;
                _shell.UpdateWindowTitle();
            }
            else if (!wasEdit && retryReceipt is not null)
            {
                _session.TargetWidgetId = resolvedWidgetId;
            }

            if (_pendingCommit is not null &&
                _pendingCommit.Snapshot.Epoch == commitSnapshot.Epoch &&
                string.Equals(_pendingCommit.Snapshot.RevisionId, commitSnapshot.RevisionId, StringComparison.Ordinal))
            {
                _pendingCommit = _pendingCommit with { ResolvedWidgetId = resolvedWidgetId };
            }

            if (!_session.IsCommitSnapshotCurrent(commitSnapshot, resolvedWidgetId))
            {
                throw new InvalidOperationException("The Studio commit input changed before session persistence.");
            }

            await _session.PersistCommitOverridesAsync(resolvedWidgetId, commitSnapshot, _shell);

            if (!wasEdit &&
                !string.IsNullOrWhiteSpace(resolvedWidgetId) &&
                (userSeedPayload is not null ||
                 previewSampleCollectionsSnapshot is { Count: > 0 } ||
                 !string.IsNullOrWhiteSpace(sampleDataJsonForCreate)))
            {
                await SeedNewlyCreatedWidgetStoreAsync(
                    resolvedWidgetId,
                    nextManifestForMigration,
                    userSeedPayload,
                    previewSampleCollectionsSnapshot,
                    sampleDataJsonForCreate);
            }

            if (!string.IsNullOrWhiteSpace(resolvedWidgetId))
            {
                PendingStudioCommit receipt = _pendingCommit ?? throw new InvalidOperationException("The Studio commit receipt is missing.");
                if (!string.IsNullOrWhiteSpace(receipt.AgentStageId))
                {
                    CustomWidgetAgentStageStore.RecordCommitted(receipt.AgentStageId, resolvedWidgetId);
                }

                await CompleteAcknowledgedCommitAsync(
                    lease,
                    receipt,
                    jsonToCommit,
                    closeAfterCommit,
                    commitSuccessTitleKey: (!wasEdit || wasParkedOrHidden)
                        ? "CustomWidget.Workshop.Placed.Title"
                        : "CustomWidget.Workshop.Saved.Title",
                    onAcknowledged: () => commitAcknowledged = true);
            }

            if (!closeAfterCommit)
            {
                commitButton.IsEnabled = !_session.IsAnyStudioJobRunning && !string.IsNullOrWhiteSpace(_session.CurrentManifestJson);
            }
        }
        catch (Exception ex)
        {
            commitButton.IsEnabled = true;
            _shell.ChatPanel.RefreshInPlaceGenerationChrome(refreshStream: false);
            _shell.ShowFailureMessage(
                "CustomWidget.Workshop.Failure.SaveTitle",
                "CustomWidget.Workshop.Failure.SaveBody",
                ex);
        }
        finally
        {
            EnsureDeferredPreviewDrainBarrier();
            lease.Dispose();
            if (!commitAcknowledged)
            {
                ResumeCodeToolWatcherAfterCommitFailure();
            }
            await DrainDeferredExternalUpsertAsync();
        }
    }

    /// <summary>
    /// 用户确认一份外部暂存：Bridge 会重新校验、消费 stageId 再写入桌面。
    /// 成功后持久化共创修订历史并回到首屏让下一批待确认内容继续出现。
    /// </summary>
    private async Task CommitPendingAgentStageAsync(
        Button commitButton,
        string stageId,
        StudioCommitLease lease)
    {
        commitButton.IsEnabled = false;
        _session.IsCommittingPendingAgentStage = true;
        bool commitAcknowledged = false;
        try
        {
            bool wasEdit = _session.IsEditMode;
            string? candidateJson = _session.CurrentManifestJson;
            if (string.IsNullOrWhiteSpace(candidateJson) ||
                !string.Equals(candidateJson, _session.PendingAgentStageManifest, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The pending Agent stage no longer matches the Studio preview.");
            }

            if (wasEdit && !string.IsNullOrWhiteSpace(_session.TargetWidgetId))
            {
                bool proceed = await VerifyOrMigrateStoreDataBeforeCommitAsync(_session.TargetWidgetId!, candidateJson);
                if (!proceed)
                {
                    return;
                }
            }

            StudioCommitSnapshot snapshot = _session.CaptureCommitSnapshot(lease);
            if (!string.Equals(snapshot.ManifestJson, candidateJson, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The pending Agent stage changed before commit.");
            }

            _pendingCommit = new PendingStudioCommit(
                snapshot,
                ResolvedWidgetId: null,
                WasEdit: wasEdit,
                CommitSource: "agent-stage",
                AgentStageId: stageId);

            string response = await _hostBridge.CommitAgentStageAsync(stageId);
            (bool ok, bool committed, string? committedWidgetId, string error) =
                StudioManifestInspector.ParseAgentStageResponse(response);
            if (!ok || !committed)
            {
                _pendingCommit = null;
                _shell.ShowPageMessage(
                    InfoBarSeverity.Error,
                    string.Empty,
                    string.IsNullOrWhiteSpace(error)
                        ? _loc.T("CustomWidget.Workshop.AgentStage.CommitFailed")
                        : error,
                    null);
                return;
            }

            string resolvedWidgetId = !string.IsNullOrWhiteSpace(committedWidgetId)
                ? committedWidgetId!
                : (_session.TargetWidgetId ?? string.Empty);
            if (string.IsNullOrWhiteSpace(resolvedWidgetId))
            {
                throw new InvalidOperationException("The Agent stage commit did not return a widget id.");
            }

            _session.TargetWidgetId = resolvedWidgetId;
            _session.TargetWidgetName = CustomWidgetManifestParser.Parse(candidateJson).Manifest?.Name
                ?? _session.TargetWidgetName
                ?? _loc.T("CustomWidget.Title");
            _session.IsExternalImportSession = false;
            _shell.UpdateWindowTitle();

            // The bridge has consumed the stage. Clear the pending-stage marker before
            // local persistence so a later retry cannot submit the same stage again.
            StudioCommitSnapshot committedSnapshot = snapshot with { PendingAgentStageId = null };
            _session.PendingAgentStageId = null;
            _session.PendingAgentStageManifest = null;
            PendingStudioCommit receipt = _pendingCommit with
            {
                Snapshot = committedSnapshot,
                ResolvedWidgetId = resolvedWidgetId
            };
            _pendingCommit = receipt;
            await _session.PersistCommitOverridesAsync(resolvedWidgetId, committedSnapshot, _shell);
            await CompleteAcknowledgedCommitAsync(
                lease,
                receipt,
                committedSnapshot.ManifestJson,
                closeAfterCommit: _session.Page != StudioPage.Preview,
                onAcknowledged: () => commitAcknowledged = true);

            if (_session.Page == StudioPage.Preview)
            {
                commitButton.IsEnabled =
                    !_session.IsAnyStudioJobRunning &&
                    !string.IsNullOrWhiteSpace(_session.CurrentManifestJson);
            }
        }
        catch (Exception ex)
        {
            commitButton.IsEnabled = true;
            _shell.ShowFailureMessage(
                "CustomWidget.Workshop.Failure.SaveTitle",
                "CustomWidget.Workshop.Failure.SaveBody",
                ex);
        }
        finally
        {
            _session.IsCommittingPendingAgentStage = false;
            EnsureDeferredPreviewDrainBarrier();
            lease.Dispose();
            if (!commitAcknowledged && !_shell.IsClosed)
            {
                commitButton.IsEnabled =
                    !_session.IsAnyStudioJobRunning &&
                    !string.IsNullOrWhiteSpace(_session.CurrentManifestJson);
                _shell.ChatPanel.RefreshInPlaceGenerationChrome(refreshStream: false);
                _shell.StageViewport.SyncHeaderCommitActionsForCurrentMode();
            }
            if (!commitAcknowledged)
            {
                ResumeCodeToolWatcherAfterCommitFailure();
            }
            await DrainDeferredExternalUpsertAsync();
        }
    }

    internal async Task PlaceTemplateDirectlyAsync(
        string manifestJson,
        string? emoji,
        Button triggerButton,
        CustomWidgetLocaleCatalog? locales = null,
        string? logicJs = null)
    {
        if (string.IsNullOrWhiteSpace(manifestJson) || !_hostBridge.HasWidgetManager)
        {
            return;
        }

        triggerButton.IsEnabled = false;
        try
        {
            CustomWidgetParseResult parsed = CustomWidgetManifestParser.Parse(manifestJson);
            CustomWidgetManifest? effectiveManifest = parsed.Manifest;
            CustomWidgetLocaleCatalog? normalizedLocales = locales is { HasAnyLocale: true } ? locales : null;
            if (effectiveManifest is not null && normalizedLocales is not null)
            {
                effectiveManifest = effectiveManifest.WithLocales(normalizedLocales);
            }

            Dictionary<string, string>? initialSettings = null;
            Dictionary<string, string>? initialSecrets = null;
            if (effectiveManifest is not null)
            {
                CustomWidgetFirstRunSetupOutcome? setupOutcome =
                    await _shell.PromptFirstRunSetupForManifestAsync(effectiveManifest, _loc.CurrentCultureName);
                if (setupOutcome is { Applied: true })
                {
                    if (setupOutcome.Settings.Count > 0)
                    {
                        initialSettings = new Dictionary<string, string>(
                            setupOutcome.Settings,
                            StringComparer.OrdinalIgnoreCase);
                    }

                    if (setupOutcome.Secrets.Count > 0)
                    {
                        initialSecrets = new Dictionary<string, string>(
                            setupOutcome.Secrets,
                            StringComparer.OrdinalIgnoreCase);
                    }
                }
            }

            string jsonToCommit = manifestJson;
            if (CustomWidgetTemplates.IsEmojiIcon(emoji) &&
                CustomWidgetTemplates.MatchPresetOrNull(effectiveManifest?.Id) is null &&
                (effectiveManifest is null || !CustomWidgetTemplates.IsEmojiIcon(effectiveManifest.Icon)))
            {
                try
                {
                    jsonToCommit = CustomWidgetTemplates.WithUpdatedIconJson(jsonToCommit, emoji!.Trim());
                }
                catch
                {
                }
            }

            jsonToCommit = _session.StampManifestProvenanceForCommit(jsonToCommit);

            GlanceWidgetInstanceInfo? info = await _hostBridge.CreateCustomWidgetAsync(
                $"json:{jsonToCommit}",
                logicJsOverride: logicJs,
                hasLogicJsOverride: true,
                localesOverride: normalizedLocales,
                hasLocalesOverride: true,
                initialSettings: initialSettings,
                initialSecrets: initialSecrets);
            if (info is null)
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(info.Id))
            {
                string title = effectiveManifest?.ResolveLocalizedName(_loc.CurrentCultureName) ?? _loc.T("CustomWidget.Title");
                var initialRevisions = new List<StudioPersistedRevision>
                {
                    new()
                    {
                        RevisionId = "rev-1",
                        ManifestJson = jsonToCommit,
                        ManifestSha256 = CustomWidgetStudioSessionStore.ComputeManifestSha256(
                            jsonToCommit,
                            logicJs,
                            normalizedLocales),
                        LogicJs = logicJs,
                        Locales = normalizedLocales,
                        ChangeSummary = _loc.Format("CustomWidget.Workshop.History.FromTemplate", title),
                        Source = "template",
                        IsCommitted = true,
                        CreatedAtUtcTicks = DateTimeOffset.UtcNow.UtcTicks
                    }
                };
                _sessionStore.SaveCommittedWidgetSession(info.Id, string.Empty, initialRevisions, []);
            }

            if (_prefs.LocateOnDesktopAfterCommit && !string.IsNullOrWhiteSpace(info.Id))
            {
                await _hostBridge.LocateCustomWidgetAsync(info.Id);
            }

            _session.Committed = true;
            _session.UncommittedEditCount = 0;
            _hostBridge.ShowNotification(
                _loc.T("CustomWidget.Workshop.Placed.Title"),
                _loc.T("CustomWidget.Workshop.Placed.Body"));
            _shell.AllowClose = true;
            _shell.Close();
        }
        catch (Exception ex)
        {
            triggerButton.IsEnabled = true;
            _shell.ShowFailureMessage(
                "CustomWidget.Workshop.Failure.SaveTitle",
                "CustomWidget.Workshop.Failure.SaveBody",
                ex);
        }
    }

    private async Task<bool> VerifyOrMigrateStoreDataBeforeCommitAsync(string widgetId, string candidateJson)
    {
        if (_shell.IsDialogOpen || _shell.ShellRootGrid.XamlRoot is null)
        {
            return true;
        }

        CustomWidgetParseResult candidateParsed = CustomWidgetManifestParser.Parse(candidateJson);
        if (candidateParsed.Manifest is null)
        {
            return true;
        }

        CustomWidgetDataStore store = CustomWidgetDataStore.ForWidget(widgetId);
        CustomWidgetStorePayload livePayload = await store.LoadAsync();
        CustomWidgetDefinitionSnapshot? definition = await store.ReadDefinitionSnapshotAsync().ConfigureAwait(false);
        string? diskManifestJson = definition?.ManifestJson;
        CustomWidgetManifest? prevManifest = !string.IsNullOrWhiteSpace(diskManifestJson)
            ? CustomWidgetManifestParser.Parse(diskManifestJson!).Manifest
            : null;

        CustomWidgetDataSafetyReport safety = CustomWidgetHealthAnalyzer.EvaluateStoreDataSafety(
            prevManifest,
            livePayload,
            candidateParsed.Manifest);
        if (!safety.HasDataLossRisk)
        {
            return true;
        }

        var bodySb = new StringBuilder();
        var missingNames = new List<string>();
        bool canAutoMigrateAll = safety.DroppedCollections.Count > 0 &&
                                 safety.DroppedNonEmptyStateKeys.Count == 0 &&
                                 safety.DroppedCollections.All(static c => !string.IsNullOrWhiteSpace(c.SuggestedNewCollectionKey));

        foreach (CustomWidgetDroppedCollectionRisk col in safety.DroppedCollections)
        {
            missingNames.Add(col.OldCollectionKey);
            bodySb.Append(_loc.Format("CustomWidget.Workshop.CoCreate.DataSafetyCollectionLine", col.OldCollectionKey, col.LiveRecordCount));
            if (!string.IsNullOrWhiteSpace(col.SuggestedNewCollectionKey))
            {
                bodySb.Append(_loc.Format("CustomWidget.Workshop.CoCreate.DataSafetyRenameHint", col.SuggestedNewCollectionKey));
            }
            bodySb.AppendLine();
        }

        if (safety.DroppedNonEmptyStateKeys.Count > 0)
        {
            missingNames.AddRange(safety.DroppedNonEmptyStateKeys);
            bodySb.AppendLine(_loc.Format(
                "CustomWidget.Workshop.CoCreate.DataSafetyStateLine",
                string.Join(", ", safety.DroppedNonEmptyStateKeys)));
        }

        _shell.IsDialogOpen = true;
        ContentDialogResult choice;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = _shell.ShellRootGrid.XamlRoot,
                RequestedTheme = StudioUiPrimitives.GetStudioExplicitTheme(_shell),
                Title = _loc.T("CustomWidget.Workshop.CoCreate.DataSafetyTitle"),
                Content = new TextBlock
                {
                    Text = bodySb.ToString().Trim(),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = canAutoMigrateAll
                    ? _loc.T("CustomWidget.Workshop.CoCreate.DataSafetyMigrateAndSave")
                    : _loc.T("CustomWidget.Workshop.CoCreate.DataSafetyAskAiKeep"),
                SecondaryButtonText = canAutoMigrateAll
                    ? _loc.T("CustomWidget.Workshop.CoCreate.DataSafetyAskAiKeep")
                    : _loc.T("CustomWidget.Workshop.CoCreate.DataSafetySaveAnyway"),
                CloseButtonText = _loc.T("Common.Cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            if (Application.Current.Resources.TryGetValue("DefaultContentDialogStyle", out object? style) &&
                style is Style dialogStyle)
            {
                dialog.Style = dialogStyle;
            }

            choice = await dialog.ShowAsync();
        }
        finally
        {
            _shell.IsDialogOpen = false;
        }

        if (choice == ContentDialogResult.None)
        {
            return false;
        }

        if (canAutoMigrateAll)
        {
            if (choice == ContentDialogResult.Primary)
            {
                var renames = safety.DroppedCollections
                    .Select(static c => (c.OldCollectionKey, c.SuggestedNewCollectionKey!))
                    .ToList();
                await CustomWidgetHealthAnalyzer.MigrateRenamedCollectionsAsync(store, renames);
                return true;
            }

            // Secondary = Ask AI to preserve original keys
            string preservePrompt = _loc.Format(
                "CustomWidget.Workshop.CoCreate.DataSafetyRepairPrompt",
                string.Join(", ", missingNames));
            _ = _shell.Generation.BeginGenerationAsync(preservePrompt);
            return false;
        }

        if (choice == ContentDialogResult.Primary)
        {
            string preservePrompt = _loc.Format(
                "CustomWidget.Workshop.CoCreate.DataSafetyRepairPrompt",
                string.Join(", ", missingNames));
            _ = _shell.Generation.BeginGenerationAsync(preservePrompt);
            return false;
        }

        // Secondary = Save Anyway
        return true;
    }

    private async Task SeedNewlyCreatedWidgetStoreAsync(
        string widgetId,
        CustomWidgetManifest? manifest,
        CustomWidgetStorePayload? userSeedPayload,
        IReadOnlyDictionary<string, List<CustomWidgetRecord>>? previewSampleCollections,
        string? sampleDataJson)
    {
        Dictionary<string, string>? userState = null;
        Dictionary<string, JsonElement>? userStateJson = null;
        Dictionary<string, (List<Dictionary<string, string>> Items, List<Dictionary<string, JsonElement>> JsonItems)>? userCols = null;
        if (userSeedPayload is not null)
        {
            userState = new Dictionary<string, string>(StringComparer.Ordinal);
            userStateJson = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach ((string k, string v) in userSeedPayload.State)
            {
                if (!WidgetManager.IsTransientRuntimeStateKey(k))
                {
                    userState[k] = v;
                }
            }
            foreach ((string k, JsonElement v) in userSeedPayload.StateJson)
            {
                if (!WidgetManager.IsTransientRuntimeStateKey(k) && v.ValueKind != JsonValueKind.Undefined)
                {
                    userStateJson[k] = v.Clone();
                }
            }
            if (userSeedPayload.Collections.Count > 0)
            {
                userCols = ConvertRecordsDictionary(userSeedPayload.Collections);
            }
        }

        var sampleState = new Dictionary<string, string>(StringComparer.Ordinal);
        var sampleStateJson = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        Dictionary<string, (List<Dictionary<string, string>> Items, List<Dictionary<string, JsonElement>> JsonItems)> sampleCols =
            previewSampleCollections is { Count: > 0 }
                ? ConvertRecordsDictionary(previewSampleCollections)
                : new Dictionary<string, (List<Dictionary<string, string>> Items, List<Dictionary<string, JsonElement>> JsonItems)>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(sampleDataJson))
        {
            ParseSampleSeedJson(sampleDataJson, sampleState, sampleStateJson, sampleCols);
        }

        if (DeskBoxAgentBridgeServer.TryGetActiveWidgetManager() is { } activeManager &&
            await activeManager.TrySeedLiveCreatedWidgetAsync(
                widgetId,
                userState,
                userStateJson,
                userCols,
                sampleState,
                sampleStateJson,
                sampleCols))
        {
            return;
        }

        CustomWidgetDataStore createdStore = CustomWidgetDataStore.ForWidget(widgetId);
        CustomWidgetStorePayload latest = await createdStore.ReloadFromDiskAsync();
        bool mutated = false;

        foreach ((string k, string v) in sampleState)
        {
            if (!WidgetManager.IsTransientRuntimeStateKey(k) &&
                (!latest.State.TryGetValue(k, out string? existing) || string.IsNullOrWhiteSpace(existing)))
            {
                latest.State[k] = v;
                if (sampleStateJson.TryGetValue(k, out JsonElement jv))
                {
                    latest.StateJson[k] = jv.Clone();
                }
                mutated = true;
            }
        }

        if (userState is not null)
        {
            foreach ((string k, string v) in userState)
            {
                if (!string.IsNullOrWhiteSpace(v) || !latest.State.TryGetValue(k, out string? existing) || string.IsNullOrWhiteSpace(existing))
                {
                    latest.State[k] = v;
                    if (userStateJson is not null && userStateJson.TryGetValue(k, out JsonElement jv))
                    {
                        latest.StateJson[k] = jv.Clone();
                    }
                    mutated = true;
                }
            }
        }

        foreach ((string colName, var tuple) in sampleCols)
        {
            if (tuple.Items.Count > 0 &&
                (!latest.Collections.TryGetValue(colName, out List<CustomWidgetRecord>? existing) || existing.Count == 0))
            {
                mutated |= CustomWidgetStoreMutator.ApplyExternalDataPushToPayload(
                    latest,
                    manifest,
                    null,
                    colName,
                    "replace",
                    tuple.Items,
                    null,
                    tuple.JsonItems);
            }
        }

        if (userSeedPayload is not null)
        {
            foreach ((string colName, List<CustomWidgetRecord> records) in userSeedPayload.Collections)
            {
                if (records.Count > 0 ||
                    !latest.Collections.TryGetValue(colName, out List<CustomWidgetRecord>? existing) ||
                    existing.Count == 0)
                {
                    latest.Collections[colName] = records;
                    mutated = true;
                }
            }
        }

        if (mutated)
        {
            await createdStore.SaveAsync(latest, origin: _shell);
        }
    }

    private static Dictionary<string, (List<Dictionary<string, string>> Items, List<Dictionary<string, JsonElement>> JsonItems)> ConvertRecordsDictionary(
        IReadOnlyDictionary<string, List<CustomWidgetRecord>> source)
    {
        var result = new Dictionary<string, (List<Dictionary<string, string>> Items, List<Dictionary<string, JsonElement>> JsonItems)>(StringComparer.Ordinal);
        foreach ((string colName, List<CustomWidgetRecord> records) in source)
        {
            var strList = new List<Dictionary<string, string>>(records.Count);
            var jsonList = new List<Dictionary<string, JsonElement>>(records.Count);
            foreach (CustomWidgetRecord rec in records)
            {
                var strRec = new Dictionary<string, string>(rec.Fields, StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(rec.Id))
                {
                    strRec["id"] = rec.Id;
                }
                var jsonRec = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(rec.Id))
                {
                    jsonRec["id"] = CustomWidgetScriptEngine.CreateStringJsonElement(rec.Id);
                }
                foreach ((string fk, JsonElement fv) in rec.FieldsJson)
                {
                    if (fv.ValueKind != JsonValueKind.Undefined)
                    {
                        jsonRec[fk] = fv.Clone();
                    }
                }
                strList.Add(strRec);
                jsonList.Add(jsonRec);
            }
            result[colName] = (strList, jsonList);
        }
        return result;
    }

    private static void ParseSampleSeedJson(
        string sampleDataJson,
        Dictionary<string, string> sampleState,
        Dictionary<string, JsonElement> sampleStateJson,
        Dictionary<string, (List<Dictionary<string, string>> Items, List<Dictionary<string, JsonElement>> JsonItems)> sampleCols)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(sampleDataJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (doc.RootElement.TryGetProperty("state", out JsonElement stateEl) && stateEl.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in stateEl.EnumerateObject())
                {
                    if (WidgetManager.IsTransientRuntimeStateKey(prop.Name))
                    {
                        continue;
                    }
                    sampleStateJson[prop.Name] = prop.Value.Clone();
                    sampleState[prop.Name] = prop.Value.ValueKind == JsonValueKind.String
                        ? prop.Value.GetString() ?? string.Empty
                        : prop.Value.GetRawText();
                }
            }

            JsonElement collectionsRoot = doc.RootElement.TryGetProperty("collections", out JsonElement colsEl) && colsEl.ValueKind == JsonValueKind.Object
                ? colsEl
                : doc.RootElement;
            foreach (JsonProperty colProp in collectionsRoot.EnumerateObject())
            {
                if (string.Equals(colProp.Name, "state", StringComparison.Ordinal) ||
                    string.Equals(colProp.Name, "collections", StringComparison.Ordinal) ||
                    colProp.Value.ValueKind != JsonValueKind.Array ||
                    sampleCols.ContainsKey(colProp.Name))
                {
                    continue;
                }

                var items = new List<Dictionary<string, string>>();
                var jsonItems = new List<Dictionary<string, JsonElement>>();
                foreach (JsonElement recEl in colProp.Value.EnumerateArray())
                {
                    if (recEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    var dict = new Dictionary<string, string>(StringComparer.Ordinal);
                    var jsonDict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    foreach (JsonProperty fProp in recEl.EnumerateObject())
                    {
                        jsonDict[fProp.Name] = fProp.Value.Clone();
                        dict[fProp.Name] = fProp.Value.ValueKind == JsonValueKind.String
                            ? fProp.Value.GetString() ?? string.Empty
                            : fProp.Value.GetRawText();
                    }
                    if (dict.Count > 0)
                    {
                        items.Add(dict);
                        jsonItems.Add(jsonDict);
                    }
                }

                if (items.Count > 0)
                {
                    sampleCols[colProp.Name] = (items, jsonItems);
                }
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        _session.OperationAvailabilityChanged -= OnOperationAvailabilityChanged;
        DisposeCodeToolWatcher();
    }
}

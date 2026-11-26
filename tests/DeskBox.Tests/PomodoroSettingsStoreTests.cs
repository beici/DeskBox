using DeskBox.Models;
using DeskBox.Services;

namespace DeskBox.Tests;

/// <summary>
/// Store-level port of bupocc's PomodoroSettingsPolicyTests: this fork keeps
/// pomodoro timings in data/pomodoro/settings.json (MusicSettingsStore pilot
/// pattern) instead of AppSettings, so the policy surface under test is
/// <see cref="PomodoroSettingsStore"/> normalization plus its write chain.
/// bupocc's two LegacyPomodoroBreakMinutes migration tests are intentionally
/// dropped — that legacy field belongs to bupocc's own settings history and
/// never existed in this fork.
/// </summary>
public sealed class PomodoroSettingsStoreTests
{
    private static string CreateStoreDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "DeskBox.Tests",
            $"pomodoro-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    [Fact]
    public void Defaults_UseFourRoundsAndFiveFifteenBreakCadence()
    {
        var settings = new PomodoroWidgetSettings();

        Assert.Equal(4, settings.RoundCount);
        Assert.Equal(25, settings.FocusMinutes);
        Assert.Equal(5, settings.ShortBreakMinutes);
        Assert.Equal(15, settings.LongBreakMinutes);
        Assert.True(settings.CompletionSoundEnabled);
        Assert.True(settings.CompletionNotificationEnabled);

        // Normalize must not move a healthy snapshot.
        PomodoroWidgetSettings normalized = PomodoroSettingsStore.Normalize(settings)!;
        Assert.Equal(4, normalized.RoundCount);
        Assert.Equal(25, normalized.FocusMinutes);
        Assert.Equal(5, normalized.ShortBreakMinutes);
        Assert.Equal(15, normalized.LongBreakMinutes);
    }

    [Fact]
    public void Normalize_ClampsEveryNumericSettingToItsSupportedRange()
    {
        var settings = new PomodoroWidgetSettings
        {
            RoundCount = 99,
            FocusMinutes = 0,
            ShortBreakMinutes = -10,
            LongBreakMinutes = 999
        };

        PomodoroSettingsStore.Normalize(settings);

        Assert.Equal(PomodoroSettingsStore.MaxRoundCount, settings.RoundCount);
        Assert.Equal(PomodoroSettingsStore.MinFocusMinutes, settings.FocusMinutes);
        Assert.Equal(PomodoroSettingsStore.MinBreakMinutes, settings.ShortBreakMinutes);
        Assert.Equal(PomodoroSettingsStore.MaxBreakMinutes, settings.LongBreakMinutes);
    }

    [Fact]
    public void PerFieldNormalizers_MatchTheMachineBounds()
    {
        Assert.Equal(1, PomodoroSettingsStore.NormalizeRoundCount(0));
        Assert.Equal(12, PomodoroSettingsStore.NormalizeRoundCount(13));
        Assert.Equal(1, PomodoroSettingsStore.NormalizeFocusMinutes(0));
        Assert.Equal(120, PomodoroSettingsStore.NormalizeFocusMinutes(9999));
        Assert.Equal(1, PomodoroSettingsStore.NormalizeShortBreakMinutes(-3));
        Assert.Equal(60, PomodoroSettingsStore.NormalizeShortBreakMinutes(61));
        Assert.Equal(1, PomodoroSettingsStore.NormalizeLongBreakMinutes(0));
        Assert.Equal(60, PomodoroSettingsStore.NormalizeLongBreakMinutes(int.MaxValue));
    }

    [Fact]
    public void Normalize_PreservesExplicitlyDisabledCompletionAlerts()
    {
        var settings = new PomodoroWidgetSettings
        {
            CompletionSoundEnabled = false,
            CompletionNotificationEnabled = false
        };

        PomodoroWidgetSettings normalized = PomodoroSettingsStore.Normalize(settings)!;

        Assert.False(normalized.CompletionSoundEnabled);
        Assert.False(normalized.CompletionNotificationEnabled);
    }

    [Fact]
    public void Load_OnAMissingFile_ReturnsDefaults()
    {
        string directory = CreateStoreDirectory();
        try
        {
            var store = new PomodoroSettingsStore(directory);

            PomodoroWidgetSettings settings = store.Load();

            Assert.Equal(4, settings.RoundCount);
            Assert.Equal(25, settings.FocusMinutes);
            Assert.True(settings.CompletionNotificationEnabled);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Update_NormalizesPersistsAndRaisesChanged()
    {
        string directory = CreateStoreDirectory();
        try
        {
            var store = new PomodoroSettingsStore(directory);
            int changedCalls = 0;
            PomodoroSettingsStore.Changed += OnChanged;
            try
            {
                store.Update(settings =>
                {
                    settings.RoundCount = 99;
                    settings.FocusMinutes = 30;
                    settings.CompletionSoundEnabled = false;
                });

                // Changed is raised on the write chain once the snapshot is
                // persisted, so reloading instances see the new file; keep the
                // subscription alive across the chain drain.
                store.WaitForPendingPersist();
            }
            finally
            {
                PomodoroSettingsStore.Changed -= OnChanged;
            }

            Assert.Equal(1, changedCalls);

            // A second store instance reads the clamped, persisted snapshot.
            var reloaded = new PomodoroSettingsStore(directory);
            PomodoroWidgetSettings settings = reloaded.Load();
            Assert.Equal(12, settings.RoundCount);
            Assert.Equal(30, settings.FocusMinutes);
            Assert.False(settings.CompletionSoundEnabled);
            Assert.True(settings.CompletionNotificationEnabled);

            void OnChanged() => changedCalls++;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Load_OnAPreWarmedInstance_PicksUpChangesCommittedByAnotherInstance()
    {
        string directory = CreateStoreDirectory();
        try
        {
            var writer = new PomodoroSettingsStore(directory);
            var reader = new PomodoroSettingsStore(directory);
            Assert.Equal(25, reader.Load().FocusMinutes); // warm the reader's cache

            writer.Update(settings => settings.FocusMinutes = 30);
            writer.WaitForPendingPersist();

            // Production keeps separate store instances (settings section,
            // widget view models, capture window) that only hear about writes
            // through the static Changed event; a per-instance cache that
            // ignores it would keep serving the warmed 25-minute snapshot.
            Assert.Equal(30, reader.Load().FocusMinutes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Load_OnACorruptedFile_FallsBackToBackupThenDefaults()
    {
        string directory = CreateStoreDirectory();
        try
        {
            var store = new PomodoroSettingsStore(directory);
            // The first save creates the primary file with a plain move; the
            // backup only materializes when the second save rolls the prior
            // primary into settings.json.bak via File.Replace.
            store.Update(settings => settings.FocusMinutes = 40);
            store.WaitForPendingPersist();
            store.Update(settings => settings.ShortBreakMinutes = 7);
            store.WaitForPendingPersist();
            string backupPath = ResilientJsonStore.GetBackupPath(
                Path.Combine(directory, "settings.json"));
            Assert.True(File.Exists(backupPath));

            File.WriteAllText(Path.Combine(directory, "settings.json"), "{ not json");

            var fresh = new PomodoroSettingsStore(directory);
            PomodoroWidgetSettings settings = fresh.Load();

            // The backup holds the first snapshot: focus 40, untouched break.
            Assert.Equal(40, settings.FocusMinutes);
            Assert.Equal(5, settings.ShortBreakMinutes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Load_DuringWriteWindow_DoesNotPoisonLaterReloads()
    {
        string directory = CreateStoreDirectory();
        try
        {
            var writer = new PomodoroSettingsStore(directory);
            var reader = new PomodoroSettingsStore(directory);
            Assert.Equal(25, reader.Load().FocusMinutes);

            writer.Update(settings => settings.FocusMinutes = 40);

            // A load racing the in-flight persist may legitimately observe
            // the OLD file, but it must never stamp those bytes as current:
            // once the chain drains, the next load has to see the new value.
            _ = reader.Load();
            writer.WaitForPendingPersist();

            Assert.Equal(40, reader.Load().FocusMinutes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StaticDrain_DrainsAnInstanceWriteWithoutAnInstanceWait()
    {
        string directory = CreateStoreDirectory();
        try
        {
            var writer = new PomodoroSettingsStore(directory);
            writer.Update(settings => settings.FocusMinutes = 45);

            // The shutdown settings-flush step holds no writer instance, so
            // it can only drain the static chain; once that returns, the
            // write must already be durable for a fresh reader — the exit
            // path where the last settings write used to be lost.
            PomodoroSettingsStore.WaitForAllPendingPersists();

            var reader = new PomodoroSettingsStore(directory);
            Assert.Equal(45, reader.Load().FocusMinutes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPersist_RetiresDraftAndKeepsCommittedStateAcrossInstances(bool useSave)
    {
        string directory = CreateStoreDirectory();
        int changed = 0;
        void OnChanged() => Interlocked.Increment(ref changed);
        try
        {
            var store = new PomodoroSettingsStore(directory);
            Assert.True(await store.SaveAsync(new PomodoroWidgetSettings { FocusMinutes = 30 }));
            var reader = new PomodoroSettingsStore(directory);
            Assert.Equal(30, store.Load().FocusMinutes);
            Assert.Equal(30, reader.Load().FocusMinutes);
            byte[] original = await File.ReadAllBytesAsync(store.StorePath);
            PomodoroSettingsStore.Changed += OnChanged;

            using (new FileStream(store.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (useSave)
                {
                    Assert.False(await store.SaveAsync(new PomodoroWidgetSettings { FocusMinutes = 90 }));
                }
                else
                {
                    store.Update(settings => settings.FocusMinutes = 90);
                    store.WaitForPendingPersist();
                }

                Assert.Equal(original, await File.ReadAllBytesAsync(store.StorePath));
                Assert.Equal(30, store.Load().FocusMinutes);
                Assert.Equal(30, reader.Load().FocusMinutes);
                Assert.Equal(30, new PomodoroSettingsStore(directory).Load().FocusMinutes);
                Assert.Equal(0, changed);
            }

            store.Update(settings => settings.ShortBreakMinutes = 8);
            store.WaitForPendingPersist();
            Assert.Equal(30, reader.Load().FocusMinutes);
            Assert.Equal(8, reader.Load().ShortBreakMinutes);
            Assert.Equal(1, changed);
        }
        finally
        {
            PomodoroSettingsStore.WaitForAllPendingPersists();
            PomodoroSettingsStore.Changed -= OnChanged;
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ThrowingUpdate_DoesNotMutateCacheOrPublishPartialDraft()
    {
        string directory = CreateStoreDirectory();
        int changed = 0;
        void OnChanged() => Interlocked.Increment(ref changed);
        try
        {
            var store = new PomodoroSettingsStore(directory);
            Assert.True(await store.SaveAsync(new PomodoroWidgetSettings { FocusMinutes = 30 }));
            byte[] original = await File.ReadAllBytesAsync(store.StorePath);
            PomodoroSettingsStore.Changed += OnChanged;

            Assert.Throws<InvalidOperationException>(() => store.Update(settings =>
            {
                settings.FocusMinutes = 90;
                settings.ShortBreakMinutes = 9;
                throw new InvalidOperationException("injected delegate failure");
            }));
            store.WaitForPendingPersist();

            Assert.Equal(30, store.Load().FocusMinutes);
            Assert.Equal(5, store.Load().ShortBreakMinutes);
            Assert.Equal(original, await File.ReadAllBytesAsync(store.StorePath));
            Assert.Equal(0, changed);
        }
        finally
        {
            PomodoroSettingsStore.WaitForAllPendingPersists();
            PomodoroSettingsStore.Changed -= OnChanged;
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PendingDrafts_ComposeInOrderAcrossSaveAndUpdate(bool saveFirst, bool separateInstance)
    {
        string directory = CreateStoreDirectory();
        try
        {
            using var barrier = new PersistenceQueueBarrier();
            var first = new PomodoroSettingsStore(directory);
            var next = separateInstance
                ? new PomodoroSettingsStore(Path.Combine(directory, "."))
                : first;
            Assert.Equal(25, first.Load().FocusMinutes);
            Assert.Equal(25, next.Load().FocusMinutes);
            Task<bool>? save = null;
            if (saveFirst)
            {
                save = first.SaveAsync(new PomodoroWidgetSettings { FocusMinutes = 40 });
            }
            else
            {
                first.Update(settings => settings.FocusMinutes = 40);
            }

            // Loads stay committed while mutations privately inherit queued drafts.
            Assert.Equal(25, next.Load().FocusMinutes);
            next.Update(settings => settings.ShortBreakMinutes = 9);
            Assert.Equal(25, first.Load().FocusMinutes);
            Assert.Equal(5, first.Load().ShortBreakMinutes);

            barrier.Release();
            if (save is not null) Assert.True(await save);
            PomodoroSettingsStore.WaitForAllPendingPersists();
            PomodoroWidgetSettings persisted = new PomodoroSettingsStore(directory).Load();
            Assert.Equal(40, persisted.FocusMinutes);
            Assert.Equal(9, persisted.ShortBreakMinutes);
        }
        finally
        {
            PomodoroSettingsStore.WaitForAllPendingPersists();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ThrowingUpdate_LeavesEarlierPendingDraftIntactAndIsolatesRetainedDelegateInput()
    {
        string directory = CreateStoreDirectory();
        try
        {
            using var barrier = new PersistenceQueueBarrier();
            var first = new PomodoroSettingsStore(directory);
            var next = new PomodoroSettingsStore(directory);
            PomodoroWidgetSettings? retainedDraft = null;
            first.Update(settings =>
            {
                settings.FocusMinutes = 40;
                retainedDraft = settings;
            });
            Assert.Throws<InvalidOperationException>(() => next.Update(settings =>
            {
                settings.FocusMinutes = 90;
                settings.ShortBreakMinutes = 9;
                throw new InvalidOperationException("injected pending delegate failure");
            }));
            retainedDraft!.FocusMinutes = 110;

            Assert.Equal(25, first.Load().FocusMinutes);
            Assert.Equal(25, next.Load().FocusMinutes);
            Assert.Equal(5, next.Load().ShortBreakMinutes);
            barrier.Release();
            PomodoroSettingsStore.WaitForAllPendingPersists();
            Assert.Equal(40, next.Load().FocusMinutes);
        }
        finally
        {
            PomodoroSettingsStore.WaitForAllPendingPersists();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task EarlierSuccessThenFailure_RestoresCommittedSnapshotAndPreservesNewerPendingUntilItsTurn()
    {
        string directory = CreateStoreDirectory();
        FileStream? primaryLock = null;
        int changed = 0;
        int observedCommitted = 0;
        var writer = new PomodoroSettingsStore(directory);
        var reader = new PomodoroSettingsStore(directory);
        void OnChanged()
        {
            Interlocked.Increment(ref changed);
            observedCommitted = reader.Load().FocusMinutes;
            primaryLock = new FileStream(writer.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        try
        {
            Assert.True(await writer.SaveAsync(new PomodoroWidgetSettings { FocusMinutes = 30 }));
            Assert.Equal(30, writer.Load().FocusMinutes);
            Assert.Equal(30, reader.Load().FocusMinutes);
            using var barrier = new PersistenceQueueBarrier();
            PomodoroSettingsStore.Changed += OnChanged;
            Task<bool> first = writer.SaveAsync(new PomodoroWidgetSettings { FocusMinutes = 40 });
            Task<bool> second = writer.SaveAsync(new PomodoroWidgetSettings { FocusMinutes = 90 });
            Assert.Equal(30, writer.Load().FocusMinutes);

            barrier.Release();
            Assert.True(await first);
            Assert.False(await second);
            Assert.Equal(40, observedCommitted);
            Assert.Equal(1, changed);
            Assert.Equal(40, writer.Load().FocusMinutes);
            Assert.Equal(40, reader.Load().FocusMinutes);
            Assert.Equal(40, new PomodoroSettingsStore(directory).Load().FocusMinutes);
        }
        finally
        {
            PomodoroSettingsStore.WaitForAllPendingPersists();
            PomodoroSettingsStore.Changed -= OnChanged;
            primaryLock?.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class PersistenceQueueBarrier : IDisposable
    {
        private readonly string _directory = CreateStoreDirectory();
        private readonly ManualResetEventSlim _entered = new();
        private readonly ManualResetEventSlim _release = new();
        private int _held;

        internal PersistenceQueueBarrier()
        {
            PomodoroSettingsStore.Changed += HoldFirstCommit;
            try
            {
                new PomodoroSettingsStore(_directory).Update(settings => settings.FocusMinutes = 35);
                Assert.True(_entered.Wait(TimeSpan.FromSeconds(10)));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void HoldFirstCommit()
        {
            if (Interlocked.Exchange(ref _held, 1) != 0) return;
            _entered.Set();
            _release.Wait(TimeSpan.FromSeconds(15));
        }

        internal void Release() => _release.Set();

        public void Dispose()
        {
            Release();
            PomodoroSettingsStore.WaitForAllPendingPersists();
            PomodoroSettingsStore.Changed -= HoldFirstCommit;
            _entered.Dispose();
            _release.Dispose();
            Directory.Delete(_directory, recursive: true);
        }
    }
}

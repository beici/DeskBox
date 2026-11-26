using System.Text.Json;

namespace DeskBox.Tests;

public sealed class OnboardingExperienceTests
{
    private static readonly string[] RequiredTaskFlowKeys =
    [
        "Onboarding.SkipAll",
        "Onboarding.Start",
        "Onboarding.Step1.Title",
        "Onboarding.Step1.Body",
        "Onboarding.Step1.Hint",
        "Onboarding.Step2.Title",
        "Onboarding.Step2.Body",
        "Onboarding.Step2.ChangeInSettings",
        "Onboarding.Step2.ChooseFolder",
        "Onboarding.Step2.MoveExplain",
        "Onboarding.Step2.CopyExplain",
        "Onboarding.Step2.WarningTitle",
        "Onboarding.Step2.WarningBody",
        "Onboarding.Kind.Managed.Title",
        "Onboarding.Kind.Managed.Body",
        "Onboarding.Kind.Mapped.Title",
        "Onboarding.Kind.Mapped.Body",
        "Onboarding.Step3.ChangeHotkey",
        "Onboarding.Step4.QuickSettings",
        "Onboarding.Skip",
        "Onboarding.Scene.DesktopLabel",
        "Onboarding.Scene.FileName1",
        "Onboarding.Scene.FileName2",
        "Onboarding.Scene.FileName3",
        "Onboarding.Step3.Title",
        "Onboarding.Step3.Body",
        "Onboarding.Step3.Try",
        "Onboarding.Step3.StatusReady",
        "Onboarding.Step3.StatusShown",
        "Onboarding.Step3.StatusHidden",
        "Onboarding.Step3.StatusDone",
        "Onboarding.Step3.Hint",
        "Onboarding.Step4.Title",
        "Onboarding.Step4.Body",
        "Onboarding.Step4.OpenMenu",
        "Onboarding.Step4.Hint",
        "Onboarding.Step5.Title",
        "Onboarding.Step5.Body",
        "Onboarding.Step5.OptionalBody",
        "Onboarding.Feature.Todo",
        "Onboarding.Feature.QuickCapture",
        "Onboarding.Feature.Search",
        "Onboarding.Feature.Weather",
        "Onboarding.Feature.Music",
        "Onboarding.Scene.MoveBadge",
        "Widget.Empty.FolderEmpty",
        "Widget.Empty.ElevatedWarning"
    ];

    [Fact]
    public void TaskFlow_HasFilePracticeVisibilityPracticeManagementAndOptionalFeatures()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml"));
        string codeBehind = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        Assert.Contains("private static readonly int StepCount = 4", codeBehind, StringComparison.Ordinal);
        Assert.Contains("0 => TaskStep3Panel", codeBehind, StringComparison.Ordinal);
        Assert.Contains("1 => TaskStep4Panel", codeBehind, StringComparison.Ordinal);
        Assert.Contains("2 => TaskStep2Panel", codeBehind, StringComparison.Ordinal);
        Assert.Contains("3 => TaskStep5Panel", codeBehind, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"TaskStep3TryButton\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Click=\"TaskStep5OpenAppearance_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"TaskStep4OpenTrayMenu_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5TodoToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5QuickCaptureToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5SearchToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5WeatherToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5MusicToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5GlanceToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep3StoragePathText\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep3QuickAccessToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep3DesktopShortcutToggle\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"TaskStep2ConfirmPathButton\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"TaskStep2StoragePathText\"", xaml, StringComparison.Ordinal);
        Assert.Contains("0 when !_hasCompletedFilePractice", codeBehind, StringComparison.Ordinal);
        Assert.Contains("1 when !_hasCompletedVisibilityPractice", codeBehind, StringComparison.Ordinal);

        // The scene stage is mounted once; each step owns one hero illustration.
        Assert.Contains("x:Name=\"ScenePanel\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneStage\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneHalo\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneMark\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneDropBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneFileToken\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneKeycapHost\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneTrayMenu\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneFeatureTiles\"", xaml, StringComparison.Ordinal);

        Assert.Contains("Click=\"Step3Try_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"Step4OpenMenu_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"Step4OrganizeRow\" Style=\"{StaticResource QuickSettingRowButton}\" Click=\"Step4Organize_Click\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Tag=\"DesktopOrganizationSettings\"", xaml, StringComparison.Ordinal);
        foreach (string kind in new[] { "Todo", "QuickCapture", "Clipboard", "Weather", "Music", "Glance" })
        {
            Assert.Contains(
                $"Tag=\"{kind}\" Toggled=\"Step5FeatureToggle_Toggled\"",
                xaml,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Scene_MorphsBetweenStepsWithCompositorMotionAndHonorsReducedMotion()
    {
        string root = FindRepositoryRoot();
        string scene = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.Scene.cs"));
        string codeBehind = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        Assert.Contains("ApplySceneState(int step, bool animate)", scene, StringComparison.Ordinal);
        Assert.Contains("StartSceneLoops(int step)", scene, StringComparison.Ordinal);
        Assert.Contains("StartFileFlightLoop", scene, StringComparison.Ordinal);
        Assert.Contains("StartKeycapPressLoop", scene, StringComparison.Ordinal);
        Assert.Contains("StartTrayHaloLoop", scene, StringComparison.Ordinal);
        Assert.Contains("StartFeatureFloatLoop", scene, StringComparison.Ordinal);
        Assert.Contains("AnimationIterationBehavior.Forever", scene, StringComparison.Ordinal);
        Assert.Contains(
            "WindowsCompatibilityService.AreAnimationsEnabled",
            scene,
            StringComparison.Ordinal);
        Assert.Contains(
            "WindowsCompatibilityService.AreAnimationsEnabled",
            codeBehind,
            StringComparison.Ordinal);
        Assert.Contains("PlayTextColumnSwap", codeBehind, StringComparison.Ordinal);
        Assert.Contains("ElementCompositionPreview", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void SummonAndTraySteps_DriveTheRealEntryPoints()
    {
        string root = FindRepositoryRoot();
        string steps = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.Steps.cs"));
        string windowCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        Assert.Contains("ToggleWidgetsForOnboardingAsync", steps, StringComparison.Ordinal);
        Assert.Contains("ShowTrayContextMenuForOnboarding", steps, StringComparison.Ordinal);
        Assert.Contains("_showDesktopOrganization?.Invoke()", steps, StringComparison.Ordinal);
        Assert.Contains("OnOnboardingWidgetsVisibilityChanged", steps, StringComparison.Ordinal);
        Assert.Contains(
            "OnboardingWidgetsVisibilityChanged += OnOnboardingWidgetsVisibilityChanged",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "OnboardingWidgetsVisibilityChanged -= OnOnboardingWidgetsVisibilityChanged",
            windowCode,
            StringComparison.Ordinal);
        Assert.Contains("FormatActivation", steps, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ja-JP.json", "グリッド")]
    [InlineData("de-DE.json", "Raster")]
    [InlineData("pt-BR.json", "grade")]
    public void TaskFlow_UsesWidgetTermInsteadOfLayoutGrid(
        string fileName,
        string forbiddenTerm)
    {
        string root = FindRepositoryRoot();
        using JsonDocument strings = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Strings",
            fileName)));

        foreach (JsonProperty property in strings.RootElement.EnumerateObject()
                     .Where(property => property.Name.StartsWith(
                         "Onboarding.",
                         StringComparison.Ordinal)))
        {
            Assert.DoesNotContain(
                forbiddenTerm,
                property.Value.GetString(),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Onboarding_IsCompletedOnlyByTheWindowAndPersistsProgress()
    {
        string root = FindRepositoryRoot();
        string appCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/App.xaml.cs"));
        string windowCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        string ensureMethod = appCode[appCode.IndexOf(
            "private async Task<bool> EnsureOnboardingAsync",
            StringComparison.Ordinal)..appCode.IndexOf(
            "public void ShowOnboarding",
            StringComparison.Ordinal)];
        Assert.DoesNotContain("Onboarding.Task.Step4.FeatureEntry", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Click=\"TaskStep4OpenTrayMenu_Click\"", activeFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("Onboarding.Task.Step2.ManagedBody", activeFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("Onboarding.Task.Step2.MappedBody", activeFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("Onboarding.Task.Step3.DragBody", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step5.OptionalBody", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5OptionalHint\"", activeFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("x:Name=\"TaskStep5OptionalCard\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Toggled=\"TaskStep3QuickAccessToggle_Toggled\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Toggled=\"TaskStep3DesktopShortcutToggle_Toggled\"", activeFlow, StringComparison.Ordinal);
    }

    [Fact]
    public void FinalFeatureSwitches_PersistImmediatelyAndFinishWaitsForSynchronization()
    {
        string root = FindRepositoryRoot();
        string steps = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.Steps.cs"));
        string windowCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        Assert.Contains("PersistFeatureWidgetSelectionAfterAsync", steps, StringComparison.Ordinal);
        Assert.Contains("reveal: enabled", steps, StringComparison.Ordinal);
        Assert.Contains("SynchronizeFeatureTogglesFromSettings", steps, StringComparison.Ordinal);
        Assert.Contains("_settingsService.SettingsChanged += OnFeatureWidgetSettingsChanged", windowCode, StringComparison.Ordinal);
        Assert.Contains("_settingsService.SettingsChanged -= OnFeatureWidgetSettingsChanged", windowCode, StringComparison.Ordinal);

        string completionMethod = windowCode[windowCode.IndexOf(
            "private async Task CompleteOnboardingAsync",
            StringComparison.Ordinal)..windowCode.IndexOf(
            "private void NavigateToStep",
            StringComparison.Ordinal)];
        Assert.True(
            completionMethod.IndexOf("await _featureWidgetSelectionUpdateTask", StringComparison.Ordinal) <
            completionMethod.IndexOf("Close();", StringComparison.Ordinal));
    }

    [Fact]
    public void FeatureWidgetEnableOperations_AreSerializedAndShowingRestoresVisibility()
    {
        string root = FindRepositoryRoot();
        string manager = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Services/WidgetManager.cs"));
        string featureManager = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Services/WidgetManager.FeatureWidgets.cs"));
        string quickCaptureCoordinator = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Services/QuickCaptureSettingsCoordinator.cs"));
        string quickCaptureEditor = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Features/QuickCapture/QuickCaptureSettingsViewModel.cs"));

        Assert.Contains("_featureWidgetUpdateLocks", featureManager, StringComparison.Ordinal);
        Assert.Contains("await updateLock.WaitAsync()", featureManager, StringComparison.Ordinal);
        Assert.Contains("updateLock.Release()", featureManager, StringComparison.Ordinal);
        Assert.Contains("config.IsVisible = true;", manager, StringComparison.Ordinal);
        Assert.Contains("_settings.SetEnabledAsync(value, reveal: value)",
            quickCaptureEditor, StringComparison.Ordinal);
        Assert.Contains("await _widgetGate.WaitAsync(linked.Token)",
            quickCaptureCoordinator, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyFileWidget_UsesMinimalExplorerTextWithoutButtonsOrHelpIcon()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml"));
        string taskFlow = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.TaskFlow.cs"));
        string appCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/App.xaml.cs"));
        string shortcutService = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Services/ManagedStorageDesktopShortcutService.cs"));

        Assert.Contains("x:Name=\"EmptyState\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Text=\"{Binding EmptyStateTitle}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsHitTestVisible=\"False\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("EmptyAddButton", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("EmptyStateHelpButton", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("EmptyStateElevatedBar", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Widget.Empty.ActionsHint", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{Binding EmptyStateText}\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskFlow_IsLocalizedInEveryLanguage()
    {
        string root = FindRepositoryRoot();
        string stringsDirectory = Path.Combine(root, "src/DeskBox/Strings");
        string viewsDirectory = Path.Combine(root, "src/DeskBox/Views");
        var referencedKeys = new HashSet<string>(RequiredTaskFlowKeys, StringComparer.Ordinal);

        IEnumerable<string> onboardingSources =
        [
            Path.Combine(viewsDirectory, "OnboardingWindow.xaml"),
            .. Directory.GetFiles(viewsDirectory, "OnboardingWindow*.cs")
        ];
        foreach (string sourcePath in onboardingSources)
        {
            string source = File.ReadAllText(sourcePath);
            foreach (System.Text.RegularExpressions.Match match in
                     System.Text.RegularExpressions.Regex.Matches(
                         source,
                         "svc:Localized\\.Key=\"([^\"]+)\""))
            {
                referencedKeys.Add(match.Groups[1].Value);
            }

            foreach (System.Text.RegularExpressions.Match match in
                     System.Text.RegularExpressions.Regex.Matches(
                         source,
                         "(?:\\.T|\\.Format)\\(\"([^\"]+)\""))
            {
                referencedKeys.Add(match.Groups[1].Value);
            }
        }

        foreach (string path in Directory.GetFiles(stringsDirectory, "*.json"))
        {
            using JsonDocument strings = JsonDocument.Parse(File.ReadAllText(path));
            foreach (string key in referencedKeys)
            {
                Assert.True(
                    strings.RootElement.TryGetProperty(key, out JsonElement value) &&
                    !string.IsNullOrWhiteSpace(value.GetString()),
                    $"{Path.GetFileName(path)} is missing {key}.");
            }
        }
    }

    [Fact]
    public void ChineseTaskFlow_IsDirectAndKeepsAdvancedConceptsOutOfFilePractice()
    {
        string root = FindRepositoryRoot();
        using JsonDocument strings = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Strings/zh-CN.json")));

        Assert.Contains(
            "移动",
            strings.RootElement.GetProperty("Onboarding.Task.Step3.Body").GetString(),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "复制",
            strings.RootElement.GetProperty("Onboarding.Task.Step3.Body").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "哪个窗口",
            strings.RootElement.GetProperty("Onboarding.Task.Step4.Body").GetString(),
            StringComparison.Ordinal);
        Assert.Contains(
            "映射为格子",
            strings.RootElement.GetProperty("Onboarding.Task.Step4.TrayBody").GetString(),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "叫回来",
            strings.RootElement.GetProperty("Onboarding.Task.Step4.StatusHidden").GetString(),
            StringComparison.Ordinal);
        Assert.Equal(
            "让文件、随记和待办随时留在桌面的轻量格子里",
            strings.RootElement.GetProperty("Onboarding.Intro.Body").GetString());
        Assert.DoesNotContain(
            "。",
            strings.RootElement.GetProperty("Onboarding.Intro.Body").GetString(),
            StringComparison.Ordinal);
        Assert.True(
            strings.RootElement.GetProperty("Onboarding.Task.Step4.Body").GetString()!.Length < 50,
            "The first-screen explanation should stay scannable.");
    }

    [Fact]
    public void DefaultManagedDropAction_RemainsMove()
    {
        string root = FindRepositoryRoot();
        string settingsModel = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Models/FileWidgetSettingsSlice.cs"));
        string userGuide = File.ReadAllText(Path.Combine(
            root,
            "docs/articles/15-getting-started.md"));

        Assert.Contains("ManagedDropAction { get; set; } = \"Move\"", settingsModel, StringComparison.Ordinal);
        Assert.Contains("默认拖入行为是移动", userGuide, StringComparison.Ordinal);
        Assert.DoesNotContain("默认拖入行为是复制", userGuide, StringComparison.Ordinal);
    }

    [Fact]
    public void IntroLogoAnimation_HoldsTextForOnePointFiveSecondsThenCrossfadesToFirstStep()
    {
        string root = FindRepositoryRoot();
        string introCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.IntroAnimations.cs"));

        Assert.Contains("CreateDeskBoxMark", introCode, StringComparison.Ordinal);
        Assert.Contains("IntroAnimationTargetMilliseconds = 3720", introCode, StringComparison.Ordinal);
        Assert.Contains("IntroAnimationTargetMilliseconds + 1000", introCode, StringComparison.Ordinal);
        Assert.Contains("await Task.Delay(1500)", introCode, StringComparison.Ordinal);
        Assert.Contains("Task.WhenAll(", introCode, StringComparison.Ordinal);
        Assert.Contains(
            "introGeneration, IntroMarkHost, 1, 0, 0, 0, 0, 0, 1, 1, 480",
            introCode,
            StringComparison.Ordinal);
        Assert.DoesNotContain("GetIntroMarkTargetTransform", introCode, StringComparison.Ordinal);
        Assert.DoesNotContain("target.Translate", introCode, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskFlow_UsesVisualGuidanceAndIconBackedStatus()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml"));
        string codeBehind = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));
        string activeFlow = xaml[xaml.IndexOf(
            "x:Name=\"TaskStep2Panel\"",
            StringComparison.Ordinal)..xaml.IndexOf(
            "x:Name=\"FooterNav\"",
            StringComparison.Ordinal)];

        Assert.Contains("Onboarding.Task.Step3.DragTitle", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step3.PasteTitle", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step3.AddTitle", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep3StatusIcon\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep4StatusIcon\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep2OpenTrayMenuButton\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Glyph=\"&#xE713;\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep3VisualStage\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep3FileToken\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep4PreviewWidgets\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep2MenuPreview\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5FeatureGrid\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5FeatureSection\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Width=\"720\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("xmlns:controls=\"using:DeskBox.Controls\"", xaml, StringComparison.Ordinal);
        Assert.Contains("<controls:WidgetTitleIcon IconKind=\"Todo\" Mode=\"Color\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("<controls:WidgetTitleIcon IconKind=\"QuickCapture\" Mode=\"Color\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("<controls:WidgetTitleIcon IconKind=\"Search\" Mode=\"Color\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("<controls:WidgetTitleIcon IconKind=\"Weather\" Mode=\"Color\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("<controls:WidgetTitleIcon IconKind=\"Music\" Mode=\"Color\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("<controls:WidgetTitleIcon IconKind=\"Glance\" Mode=\"Color\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step5.TodoDescription", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step5.QuickCaptureDescription", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step5.SearchDescription", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step5.WeatherDescription", activeFlow, StringComparison.Ordinal);
        Assert.Contains("Onboarding.Task.Step5.MusicDescription", activeFlow, StringComparison.Ordinal);
        Assert.Contains("WidgetContent.Glance.StatusDescription", activeFlow, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"StepCounterText\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"TaskStep5TodoToggle\" Width=\"40\" MinWidth=\"0\" HorizontalAlignment=\"Right\"", activeFlow, StringComparison.Ordinal);
        Assert.Contains("dot.Width = active ? 8 : 6", codeBehind, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskFlow_UsesPurposefulMotionAndResponsiveVisualStages()
    {
        string root = FindRepositoryRoot();
        string codeBehind = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));
        string taskFlow = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.TaskFlow.cs"));

        Assert.Contains("CreateFilePracticeAmbientStoryboard", codeBehind, StringComparison.Ordinal);
        Assert.Contains("CreateVisibilityPracticeAmbientStoryboard", codeBehind, StringComparison.Ordinal);
        Assert.Contains("CreateTrayAmbientStoryboard", codeBehind, StringComparison.Ordinal);
        Assert.Contains("CreateFeatureCardEntranceStoryboard", codeBehind, StringComparison.Ordinal);
        Assert.Contains("ApplyTwoColumnTaskLayout", codeBehind, StringComparison.Ordinal);
        Assert.Contains("TaskStep5FeatureSection.Width = compact", codeBehind, StringComparison.Ordinal);
        Assert.Contains("AnimateStatusFeedback", taskFlow, StringComparison.Ordinal);
        Assert.Contains("UpdateVisibilityPreview", taskFlow, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ja-JP.json", "グリッド")]
    [InlineData("de-DE.json", "Raster")]
    [InlineData("pt-BR.json", "grade")]
    public void TaskFlow_UsesWidgetTermInsteadOfLayoutGrid(
        string fileName,
        string forbiddenTerm)
    {
        string root = FindRepositoryRoot();
        using JsonDocument strings = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Strings",
            fileName)));

        foreach (JsonProperty property in strings.RootElement.EnumerateObject()
                     .Where(property => property.Name.StartsWith(
                         "Onboarding.Task.",
                         StringComparison.Ordinal)))
        {
            Assert.DoesNotContain(
                forbiddenTerm,
                property.Value.GetString(),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Onboarding_IsCompletedOnlyByTheWindowAndPersistsProgress()
    {
        string root = FindRepositoryRoot();
        string appCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/App.xaml.cs"));
        string windowCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        string ensureMethod = appCode[appCode.IndexOf(
            "private async Task<bool> EnsureOnboardingAsync",
            StringComparison.Ordinal)..appCode.IndexOf(
            "public void ShowOnboarding",
            StringComparison.Ordinal)];
        Assert.DoesNotContain("HasCompletedOnboarding = true", ensureMethod, StringComparison.Ordinal);
        Assert.Contains("OnboardingStepIndex = newStep", windowCode, StringComparison.Ordinal);
        Assert.Contains("CompletedOnboardingVersion = CurrentOnboardingVersion", windowCode, StringComparison.Ordinal);
    }

    [Fact]
    public void FinalFeatureSwitches_PersistImmediatelyAndFinishWaitsForSynchronization()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml"));
        string windowCode = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.xaml.cs"));
        string taskFlow = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Views/OnboardingWindow.TaskFlow.cs"));

        foreach (string kind in new[] { "Todo", "QuickCapture", "Search", "Weather", "Music", "Glance" })
        {
            Assert.Contains(
                $"Tag=\"{kind}\" Toggled=\"TaskStep5FeatureToggle_Toggled\"",
                xaml,
                StringComparison.Ordinal);
        }

        Assert.Contains("PersistFeatureWidgetSelectionAfterAsync", taskFlow, StringComparison.Ordinal);
        Assert.Contains("reveal: enabled", taskFlow, StringComparison.Ordinal);
        Assert.Contains("SynchronizeFeatureTogglesFromSettings", taskFlow, StringComparison.Ordinal);
        Assert.Contains("_settingsService.SettingsChanged += OnFeatureWidgetSettingsChanged", windowCode, StringComparison.Ordinal);
        Assert.Contains("_settingsService.SettingsChanged -= OnFeatureWidgetSettingsChanged", windowCode, StringComparison.Ordinal);
        Assert.DoesNotContain("_featureWidgetsSelectedForReveal", taskFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyFeatureWidgetSelectionsAsync", taskFlow, StringComparison.Ordinal);

        string completionMethod = windowCode[windowCode.IndexOf(
            "private async Task CompleteOnboardingAsync",
            StringComparison.Ordinal)..windowCode.IndexOf(
            "private async Task NavigateToStepAsync",
            StringComparison.Ordinal)];
        Assert.True(
            completionMethod.IndexOf("await _featureWidgetSelectionUpdateTask", StringComparison.Ordinal) <
            completionMethod.IndexOf("Close();", StringComparison.Ordinal));
    }

    [Fact]
    public void FeatureWidgetEnableOperations_AreSerializedAndShowingRestoresVisibility()
    {
        string root = FindRepositoryRoot();
        string manager = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Services/WidgetManager.cs"));
        string featureManager = File.ReadAllText(TestPaths.SourceFile(
            "src/DeskBox/Services/WidgetManager.FeatureWidgets.cs"));
        // Batch-51 settings-facade retirement deleted
        // SettingsViewModel.FeatureCallbacks.cs and moved the feature-toggle
        // callback into the per-section FeatureOptions editor. The
        // serialization guarantee is unchanged: the editor still routes
        // through the widget manager's lock-guarded
        // SetFeatureWidgetEnabledAsync instead of writing the slice directly.
        string settingsCallbacks = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/ViewModels/SettingsViewModel.FeatureOptions.cs"));

        Assert.Contains("_featureWidgetUpdateLocks", featureManager, StringComparison.Ordinal);
        Assert.Contains("await updateLock.WaitAsync()", featureManager, StringComparison.Ordinal);
        Assert.Contains("updateLock.Release()", featureManager, StringComparison.Ordinal);
        Assert.Contains("config.IsVisible = true;", manager, StringComparison.Ordinal);
        Assert.Contains(
            "await widgetManager.SetFeatureWidgetEnabledAsync(kind, enabled, reveal: enabled);",
            settingsCallbacks.ReplaceLineEndings("\n"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyFileWidget_KeepsOneConciseActionHint()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml"));

        Assert.Contains(
            "svc:Localized.Key=\"Widget.Empty.ActionsHint\"",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Text=\"{Binding EmptyStateText}\"",
            xaml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void MoveStep_MakesThePathConsequenceExplicitAndEditableInPlace()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.xaml"));
        string steps = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.Steps.cs"));
        string scene = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.Scene.cs"));
        string code = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.xaml.cs"));
        using JsonDocument strings = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            root,
            "src/DeskBox/Strings/zh-CN.json")));

        // The move consequence is the headline, and the warning names the
        // safe alternatives (folder mapping, Alt-drop shortcut).
        Assert.Contains("移动", strings.RootElement.GetProperty("Onboarding.Step2.Title").GetString(), StringComparison.Ordinal);
        string warning = strings.RootElement.GetProperty("Onboarding.Step2.WarningBody").GetString()!;
        Assert.Contains("映射", warning, StringComparison.Ordinal);
        Assert.Contains("Alt", warning, StringComparison.Ordinal);

        // Step 2 stays focused on path safety and storage location without
        // forcing a drag-mode decision during onboarding; external Settings
        // changes still update the stage animation live.
        Assert.DoesNotContain("Step2DropMode_Checked", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Step2MoveRadio", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Step2CopyRadio", xaml, StringComparison.Ordinal);
        Assert.Contains("Severity=\"Warning\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Settings.FileWidget", steps, StringComparison.Ordinal);
        Assert.Contains("SetDropSceneMode(copy, replay: true)", steps, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ScenePathStrike\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SceneFileGhost1\"", xaml, StringComparison.Ordinal);
        Assert.Contains("\"Scale.X\"", scene, StringComparison.Ordinal);

        // Skipping is only offered after the move/path safety step.
        Assert.Contains("FirstSkippableStep = 2", code, StringComparison.Ordinal);
        // Skipping is only offered after the move/path safety step.
        Assert.Contains("FirstSkippableStep = 2", code, StringComparison.Ordinal);
        Assert.Contains("Click=\"SkipButton_Click\"", xaml, StringComparison.Ordinal);

        // Storage drive quick-switch and folder picker operate directly in Step 2.
        Assert.Contains("x:Name=\"Step2DriveButtonsHost\"", xaml, StringComparison.Ordinal);
        Assert.Contains("svc:Localized.Key=\"Onboarding.Step2.ChooseFolder\"", xaml, StringComparison.Ordinal);
        Assert.Contains("TrySwitchEmptyManagedStorageRootAsync", steps, StringComparison.Ordinal);
    }

    [Fact]
    public void Stage_AnswersRealInputAndHonorsReducedMotionWithStaticFrames()
    {
        string root = FindRepositoryRoot();
        string steps = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.Steps.cs"));
        string scene = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.Scene.cs"));
        string code = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        // Real F7/tray toggles take over the summon scene.
        Assert.Contains("MirrorSummonScene(hasVisibleWidgets)", steps, StringComparison.Ordinal);
        // Feature switches pop their stage tiles.
        Assert.Contains("ApplyFeatureTileState(kind, toggle.IsOn, animate: true)", steps, StringComparison.Ordinal);
        // Direction-aware hand-off and staggered copy reveal.
        Assert.Contains("ApplySceneState(newStep, animate: true, direction)", code, StringComparison.Ordinal);
        Assert.Contains("PlayTextReveal", code, StringComparison.Ordinal);
        // Reduced motion lands on a meaningful end frame, not a blank stage.
        Assert.Contains("PrepareStepPose(step, finalFrame: !MotionEnabled)", scene, StringComparison.Ordinal);
    }

    [Fact]
    public void SummonStep_SurfacesLiveGlobalSearchHotkeyCardWithoutAddingSteps()
    {
        string root = FindRepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.xaml"));
        string steps = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.Steps.cs"));
        string code = File.ReadAllText(Path.Combine(root, "src/DeskBox/Views/OnboardingWindow.xaml.cs"));

        Assert.Contains("private const int StepCount = 5;", code, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"Step3SearchHotkeyCard\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"Step3SearchHotkeyBadgeButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"Step3SearchHotkeyBadgeText\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"Step3SearchHotkeyToggle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("svc:Localized.Key=\"Onboarding.Step3.SearchTitle\"", xaml, StringComparison.Ordinal);
        Assert.Contains("svc:Localized.Key=\"Onboarding.Step3.SearchBody\"", xaml, StringComparison.Ordinal);
        Assert.Contains("_settingsService.Settings.Search.SearchHotkeyActivationKind", steps, StringComparison.Ordinal);
        Assert.Contains("_settingsService.Settings.Search.SearchHotkeyEnabled", steps, StringComparison.Ordinal);
        Assert.Contains("hotkeyService.SetEnabled(requested)", steps, StringComparison.Ordinal);
        Assert.Contains("Step3SearchHotkeyWarningIcon", xaml, StringComparison.Ordinal);
        Assert.Contains("OpenSettingsSection(\"SearchSettings\")", steps, StringComparison.Ordinal);
    }

    [Fact]
    public void Onboarding_NeverReferencesSettingsKeysTheResidentHostFiltersOut()
    {
        // The main process drops pure settings-UI strings to save memory; the
        // guide runs there, so a filtered key would render as its raw name.
        string root = FindRepositoryRoot();
        string viewsDirectory = Path.Combine(root, "src/DeskBox/Views");
        IEnumerable<string> sources =
        [
            Path.Combine(viewsDirectory, "OnboardingWindow.xaml"),
            .. Directory.GetFiles(viewsDirectory, "OnboardingWindow*.cs")
        ];
        foreach (string source in sources)
        {
            foreach (System.Text.RegularExpressions.Match match in
                     System.Text.RegularExpressions.Regex.Matches(
                         File.ReadAllText(source),
                         "\"(Settings\\.[A-Za-z0-9.]+)\""))
            {
                string key = match.Groups[1].Value;
                Assert.False(
                    DeskBox.Services.LocalizationService.IsPureSettingsUiKey(key),
                    $"{Path.GetFileName(source)} references filtered key {key}.");
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(
                    current.FullName,
                    "src",
                    "DeskBox",
                    "DeskBox.csproj")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException(
            "DeskBox repository root was not found.");
    }
}

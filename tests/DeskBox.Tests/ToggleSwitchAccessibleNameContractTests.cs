using System.Xml.Linq;

namespace DeskBox.Tests;

/// <summary>
/// Every ToggleSwitch in the settings domain and onboarding must carry an
/// accessible name. The toolkit SettingsCard template does not propagate its
/// Header to content controls (and marks the header presenter
/// AccessibilityView=Raw), and ToggleSwitch with empty OnContent/OffContent
/// announces only "toggle switch, on/off" to Narrator. The project convention
/// is the svc:Localized.AutomationNameKey attached property reusing the host
/// card's HeaderKey, so switches read like "Automatic organize, toggle
/// switch, off". Onboarding feature toggles reuse the feature title keys.
/// </summary>
public sealed class ToggleSwitchAccessibleNameContractTests
{
    [Fact]
    public void EveryProductionToggleSwitch_HasAccessibleNameKey()
    {
        var offenders = new List<string>();
        int switchCount = 0;
        foreach (string file in TestPaths.EnumerateProductionXamlFiles())
        {
            XDocument document = XDocument.Parse(File.ReadAllText(file));
            foreach (XElement element in document.Descendants().Where(static element =>
                         string.Equals(element.Name.LocalName, "ToggleSwitch", StringComparison.Ordinal)))
            {
                switchCount++;
                if (!element.Attributes().Any(static attr =>
                        string.Equals(attr.Name.LocalName, "Localized.AutomationNameKey", StringComparison.Ordinal) &&
                        !string.IsNullOrWhiteSpace(attr.Value)))
                {
                    offenders.Add(Path.GetRelativePath(TestPaths.FromRepository("src"), file));
                }
            }
        }

        Assert.True(switchCount > 0, "The production XAML scan must include the settings controls.");
        Assert.True(offenders.Count == 0,
            "Every ToggleSwitch must carry a localized accessible name: " + string.Join(", ", offenders));
    }
}

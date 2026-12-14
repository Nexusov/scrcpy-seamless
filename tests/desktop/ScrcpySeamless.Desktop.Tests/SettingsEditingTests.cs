using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ScrcpySeamless.Desktop.Presentation;
using ScrcpySeamless.Desktop.Views;
using Xunit;

namespace ScrcpySeamless.Desktop.Tests;

public sealed class SettingsEditingTests
{
    [Fact]
    public void ClearingSearchRestoresQuickSettingsWithoutReplacingEditors()
    {
        SettingsViewModel settings = new(new PresentationText(), new InMemoryOptionDraft());
        var rows = settings.VisibleRows.ToArray();
        Assert.Equal("max-size", rows[0].Id);
        Assert.Equal("max-fps", rows[1].Id);
        Assert.Equal(rows.Length, rows.DistinctBy(row => row.Id).Count());
        settings.SearchText = "resolution";
        Assert.Contains(rows[0], settings.VisibleRows);
        settings.SearchText = "";
        Assert.Equal(rows, settings.VisibleRows);
    }

    [Fact]
    public void EverydayTermsAndOriginalCatalogTextFindTheSameSetting()
    {
        SettingsViewModel settings = new(new PresentationText(), new InMemoryOptionDraft());
        settings.SearchText = "audio-dup";
        var option = Assert.Single(settings.VisibleRows, row => row.Id == "audio-dup");
        Assert.Contains("sound", option.Label);

        foreach (string search in new[] { option.Label, option.CatalogLabel, "sound", option.ShortDescription })
        {
            settings.SearchText = search;
            Assert.Contains(option, settings.VisibleRows);
        }

        Assert.Empty(settings.DraftValues);
    }

    [AvaloniaFact]
    public void BooleanEditNeedsOneVisibleControlAndResetRestoresTheDefault()
    {
        SettingsViewModel settings = new(new PresentationText(), new InMemoryOptionDraft());
        var option = Assert.Single(settings.VisibleRows, row => row.Id == "clipboard-sync-on-copy");
        OptionRowView view = new() { DataContext = option };
        Window window = new() { Content = view, Width = 480, Height = 440 };

        try
        {
            window.Show();
            window.UpdateLayout();
            var toggle = Assert.Single(view.GetVisualDescendants().OfType<CheckBox>(), box => box.IsEffectivelyVisible);
            Assert.Equal(option.Label, AutomationProperties.GetName(toggle));
            Assert.True(toggle.IsChecked);
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            Assert.False(settings.DraftValues[option.Id].GetBoolean());
            var reset = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                button => button.Content?.ToString() == option.ResetLabel);
            Assert.True(reset.IsEffectivelyVisible);
            reset.Command!.Execute(null);
            Assert.True(toggle.IsChecked);
            Assert.Empty(settings.DraftValues);
        }
        finally
        {
            window.Close();
        }
    }
}

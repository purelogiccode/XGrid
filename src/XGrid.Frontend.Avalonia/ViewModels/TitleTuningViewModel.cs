using System;
using System.Collections.Generic;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XGrid.Frontend.Avalonia.Models;
using XGrid.Frontend.Avalonia.Services;

namespace XGrid.Frontend.Avalonia.ViewModels;

/// <summary>
/// Per-game tuning surface: the nullable graphics delta, the optional input
/// profile and the explainable effective configuration.
/// </summary>
public sealed class TitleTuningViewModel : ObservableObject
{
    private readonly TitleOverride _value;
    private readonly EmulatorSettings _global;
    private readonly CoreRecommendation? _recommendation;
    private bool _showComparison;

    /// <summary>Creates the tuning surface for one title.</summary>
    /// <param name="displayName">Title name or file name shown in the header.</param>
    /// <param name="pathText">Override key or launch path shown under the title.</param>
    /// <param name="value">Working copy of the title override.</param>
    /// <param name="global">Saved global configuration.</param>
    /// <param name="rendererKeys">Renderers the selected core reports.</param>
    /// <param name="preview">Reads one player's live pad, or null when unavailable.</param>
    /// <param name="pulse">Starts a short rumble pulse, or null when unavailable.</param>
    /// <param name="recommendation">Curated core suggestion to show, or null.</param>
    /// <param name="rendererKeysForCore">
    /// Optional resolver for renderer choices after the user changes Core.
    /// </param>
    /// <param name="featuresForCore">
    /// Optional resolver for the core capabilities after the user changes Core.
    /// </param>
    public TitleTuningViewModel(
        string displayName,
        string pathText,
        TitleOverride value,
        EmulatorSettings global,
        IReadOnlyList<string> rendererKeys,
        Func<int, InputPreview>? preview,
        Func<int, bool>? pulse,
        CoreRecommendation? recommendation = null,
        Func<string?, IReadOnlyList<string>>? rendererKeysForCore = null,
        Func<string?, CoreFeatureSet>? featuresForCore = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(global);
        ArgumentNullException.ThrowIfNull(rendererKeys);
        DisplayName = displayName;
        PathText = pathText;
        _value = value;
        _global = global;
        _recommendation = recommendation;
        Graphics = new TitleGraphicsEditor(
            value,
            global,
            rendererKeys,
            rendererKeysForCore,
            featuresForCore);
        Input = new TitleInputEditorViewModel(value, global.Input);
        Test = new InputTestViewModel(preview, pulse);
        ResetAllCommand = new RelayCommand(ResetAll);
        ApplyRecommendedCoreCommand = new RelayCommand(
            ApplyRecommendedCore,
            () => _recommendation is not null);
    }

    /// <summary>Gets the title name or file name.</summary>
    public string DisplayName { get; }

    /// <summary>Gets the override key or image path.</summary>
    public string PathText { get; }

    /// <summary>Gets the graphics delta editor.</summary>
    public TitleGraphicsEditor Graphics { get; }

    /// <summary>Gets the input profile editor.</summary>
    public TitleInputEditorViewModel Input { get; }

    /// <summary>Gets the live input test panel.</summary>
    public InputTestViewModel Test { get; }

    /// <summary>Gets the command that clears every per-title override.</summary>
    public IRelayCommand ResetAllCommand { get; }

    /// <summary>Gets the command that selects the curated recommended core in the draft.</summary>
    public IRelayCommand ApplyRecommendedCoreCommand { get; }

    /// <summary>Gets a value indicating whether a curated core suggestion exists.</summary>
    public bool HasRecommendation => _recommendation is not null;

    /// <summary>Gets the curated core suggestion heading.</summary>
    public string RecommendationHeading => _recommendation is { } recommendation
        ? "Recommended core: " + recommendation.CoreLabel
        : string.Empty;

    /// <summary>Gets the recorded reason for the curated core suggestion.</summary>
    public string RecommendationText => _recommendation?.Reason ?? string.Empty;

    /// <summary>Gets the reminder that a suggestion never overrides an explicit choice.</summary>
    public string RecommendationNote => _recommendation is null
        ? string.Empty
        : "Suggestion only. The Core row for this title, or the global Settings selection when set to Inherit, still decides what launches.";

    /// <summary>Gets or sets a value indicating whether the summary shows only changes.</summary>
    public bool ShowComparison
    {
        get => _showComparison;
        set
        {
            if (SetProperty(ref _showComparison, value))
            {
                Input.ApplyTo(_value);
                OnPropertyChanged(nameof(EffectiveSummary));
                OnPropertyChanged(nameof(SummaryHeading));
                OnPropertyChanged(nameof(CopyText));
            }
        }
    }

    /// <summary>Gets the effective or comparison text shown by the summary tab.</summary>
    public string EffectiveSummary => ShowComparison
        ? TitleOverrideDescription.DescribeChanges(_value, _global)
        : TitleOverrideDescription.DescribeEffective(_value, _global);

    /// <summary>Gets the heading for the current summary mode.</summary>
    public string SummaryHeading => ShowComparison
        ? "Changes from the global configuration"
        : "Effective configuration";

    /// <summary>Gets the full effective text copied by the dialog's copy button.</summary>
    public string CopyText => TitleOverrideDescription.DescribeEffective(_value, _global);

    /// <summary>Applies the editors and returns a normalized copy of the override.</summary>
    public TitleOverride Build()
    {
        Input.ApplyTo(_value);
        TitleOverride result = _value.Clone();
        result.Normalize();
        return result;
    }

    /// <summary>Refreshes the effective-settings text after an edit.</summary>
    public void RefreshSummary()
    {
        Input.ApplyTo(_value);
        OnPropertyChanged(nameof(EffectiveSummary));
        OnPropertyChanged(nameof(SummaryHeading));
        OnPropertyChanged(nameof(CopyText));
    }

    /// <summary>Captures a key for the input profile editor.</summary>
    /// <param name="key">Pressed key.</param>
    /// <returns>True when the key was consumed.</returns>
    public bool CaptureKey(Key key)
    {
        return Input.CaptureKey(key);
    }

    /// <summary>Refreshes the input test panel from the live host pad.</summary>
    public void RefreshInputTest()
    {
        Test.Refresh(Input.TriggerThreshold);
    }

    private void ResetAll()
    {
        Graphics.ResetAll();
        Input.UseProfile = false;
        _value.Input = null;
        _value.Normalize();
        RefreshSummary();
    }

    private void ApplyRecommendedCore()
    {
        if (_recommendation is not { } recommendation)
        {
            return;
        }

        TitleFieldRow? core = Graphics.Find("core");
        if (core is null)
        {
            return;
        }

        foreach (KeyedOption option in core.Options)
        {
            if (string.Equals(option.Key, recommendation.Core, StringComparison.OrdinalIgnoreCase))
            {
                core.SelectedOption = option;
                RefreshSummary();
                return;
            }
        }
    }
}

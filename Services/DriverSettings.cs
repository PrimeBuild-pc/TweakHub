namespace TweakHub.Services;

/// <summary>One driver setting as the cards of a graphics driver page show it.</summary>
internal interface IDriverSettingState
{
    uint Id { get; }
    string Name { get; }
    string Explanation { get; }
    string CurrentText { get; }
    string TargetText { get; }
    string AlternativeText { get; }
    bool Supported { get; }
    bool CanApply { get; }
    bool CanUseAlternative { get; }
    bool CanRestore { get; }
    bool IsSelected { get; set; }

    /// <summary>"old → new" for the confirmation.</summary>
    string ApplyChange { get; }
    string AlternativeChange { get; }
    string RestoreChange { get; }
}

/// <summary>A graphics driver's settings: read, apply with a backup, restore. The changes return null, or why they failed.</summary>
internal interface IDriverSettings
{
    string Title { get; }
    string Description { get; }
    /// <summary>What <see cref="Description"/> cannot know before a scan, such as the card's name.</summary>
    string? Detail { get; }
    (IReadOnlyList<IDriverSettingState> States, string? Problem) Scan();
    string? Apply(IReadOnlyCollection<uint> ids);
    string? ApplyAlternative(uint id);
    string? Restore(IReadOnlyCollection<uint> ids);
}

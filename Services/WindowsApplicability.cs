namespace TweakHub.Services;

internal readonly record struct WindowsApplicability(int MinimumBuild, int MaximumBuild)
{
    internal static readonly WindowsApplicability Windows11Baseline = new(26100, 28000);

    internal bool Supports(int build) =>
        build >= MinimumBuild && build <= MaximumBuild && build is 26100 or 26200 or 26300 or 28000;
}

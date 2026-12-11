using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Wrapped.Configuration;

/// <summary>
/// Settings for Wrapped.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether the small "made with Wrapped" footer is drawn on share cards.</summary>
    public bool ShowCardFooter { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether non admin users may see the server wide totals (no per user names).</summary>
    public bool AllowUsersToSeeServerTotals { get; set; }

    /// <summary>Gets or sets a value indicating whether the Playback Reporting plugin database is read when it exists.</summary>
    public bool UsePlaybackReporting { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether Wrapped records its own play history from now on.</summary>
    public bool RecordPlayback { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether hidden users are left out of server totals.</summary>
    public bool ExcludeHiddenUsers { get; set; } = true;
}

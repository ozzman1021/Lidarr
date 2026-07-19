using FluentValidation;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.ThingiProvider;
using NzbDrone.Core.Validation;

namespace Lidarr.Streaming.Indexer;

/// <summary>
/// Settings for the StreamingIndexer. Wired into Lidarr's "Add Indexer" UI
/// via the <c>ConfigContract</c> on the indexer implementation — no custom
/// React component required; Lidarr's generic settings form renders these
/// fields automatically from the property names.
/// </summary>
public class StreamingIndexerSettings : IIndexerSettings
{
    // IIndexerSettings — required by the contract even though we don't use them
    // for streaming. BaseUrl is shown in the UI; keep a sensible default.
    public string BaseUrl { get; set; } = "https://www.qobuz.com/api.json/0.2/";
    public int? EarlyReleaseLimit { get; set; }

    // Provider toggles — kept as simple bools so the default UI renders
    // checkboxes without a custom React component.
    public bool EnableQobuz { get; set; } = true;
    public bool EnableTidal { get; set; } = false;
    public bool EnableAmazon { get; set; } = false;

    /// <summary>"16" | "24" | "hires" — best-effort preference handed to providers.</summary>
    public string PreferredQuality { get; set; } = "16";

    // Qobuz public API creds. SpotiFLAC ships hard-coded ones; we surface them
    // so users can rotate without a rebuild.
    public string QobuzAppId { get; set; } = string.Empty;
    public string QobuzAppSecret { get; set; } = string.Empty;

    /// <summary>Optional community download resolver URL (e.g. https://example.org).
    /// When empty the indexer still resolves metadata; the download client
    /// must then be configured with its own resolver.</summary>
    public string CustomDownloadApiUrl { get; set; } = string.Empty;

    public NzbDroneValidationResult Validate()
    {
        var validator = new StreamingIndexerSettingsValidator();
        return new NzbDroneValidationResult(validator.Validate(this));
    }
}

public sealed class StreamingIndexerSettingsValidator : AbstractValidator<StreamingIndexerSettings>
{
    public StreamingIndexerSettingsValidator()
    {
        RuleFor(s => s.PreferredQuality)
            .Must(q => q == "16" || q == "24" || q == "hires")
            .WithMessage("PreferredQuality must be one of: 16, 24, hires");

        RuleFor(s => s)
            .Must(s => s.EnableQobuz || s.EnableTidal || s.EnableAmazon)
            .WithMessage("At least one streaming provider must be enabled");

        When(s => s.EnableQobuz, () =>
        {
            RuleFor(s => s.QobuzAppId).NotEmpty();
            RuleFor(s => s.QobuzAppSecret).NotEmpty();
        });
    }
}

using FluentValidation;
using NzbDrone.Core.ThingiProvider;
using NzbDrone.Core.Validation;

namespace Lidarr.Streaming.DownloadClient;

/// <summary>
/// Settings for the URL-seed download client. Surfaced on Lidarr's
/// "Add Download Client" page via the generic settings form.
/// </summary>
public class UrlSeedSettings : IProviderConfig
{
    /// <summary>Temp working dir where FLAC files land before Lidarr imports them.
    /// Must be on the same filesystem as the Lidarr root folder for hardlinks/atomic moves.</summary>
    public string DownloadFolder { get; set; } = string.Empty;

    /// <summary>Max concurrent track downloads. Providers rate-limit aggressively — keep low (1-3).</summary>
    public int MaxConcurrentDownloads { get; set; } = 2;

    /// <summary>Per-request timeout in seconds.</summary>
    public int RequestTimeoutSeconds { get; set; } = 300;

    public NzbDroneValidationResult Validate()
    {
        var validator = new UrlSeedSettingsValidator();
        return new NzbDroneValidationResult(validator.Validate(this));
    }
}

public sealed class UrlSeedSettingsValidator : AbstractValidator<UrlSeedSettings>
{
    public UrlSeedSettingsValidator()
    {
        RuleFor(s => s.DownloadFolder).NotEmpty();
        RuleFor(s => s.MaxConcurrentDownloads).InclusiveBetween(1, 8);
        RuleFor(s => s.RequestTimeoutSeconds).InclusiveBetween(30, 3600);
    }
}

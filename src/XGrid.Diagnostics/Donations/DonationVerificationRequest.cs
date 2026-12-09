using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace XGrid.Diagnostics.Donations;

/// <summary>
/// Request body sent to the PureLogicCode donation verification API.
/// </summary>
[SuppressMessage("ReSharper", "UnusedMember.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
[SuppressMessage("ReSharper", "NotAccessedPositionalProperty.Global", Justification = "DTO or view-model member populated by serialization or bindings.")]
public sealed class DonationVerificationRequest
{
    /// <summary>Gets or sets the email address used to look up donations.</summary>
    [JsonPropertyName("email")]
    public string Email { get; set; } = string.Empty;

    /// <summary>Gets or sets the donationware application slug.</summary>
    [JsonPropertyName("applicationSlug")]
    public string ApplicationSlug { get; set; } = string.Empty;
}

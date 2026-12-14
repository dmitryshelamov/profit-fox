using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     The stored content of a profile (change add-idea-candidate-shadow, design.md, decision 1): its JSON in the order of its
///     properties and the SHA-256 of that JSON — two contents of one version differ by their fingerprints.
/// </summary>
public static class CandidateProfileJson
{
    private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string Serialize(CandidateProfile profile)
    {
        return JsonSerializer.Serialize(profile, Options);
    }

    public static CandidateProfile Deserialize(string content)
    {
        return JsonSerializer.Deserialize<CandidateProfile>(content, Options) ?? throw new InvalidOperationException("The stored profile of candidates is empty.");
    }

    public static string Fingerprint(string content)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }
}

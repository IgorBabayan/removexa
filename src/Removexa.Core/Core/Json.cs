using System.Text.Json.Serialization;
using Removexa.Platform;
using Removexa.Quarantine;

namespace Removexa.Core;

/// <summary>
/// Source-generated serializers for everything that is stored or sent to the helper. Native AOT has no reflection
/// to fall back on, so every root type is listed here.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Application))]
[JsonSerializable(typeof(List<Application>))]
[JsonSerializable(typeof(Session))]
[JsonSerializable(typeof(Envelope))]
[JsonSerializable(typeof(HelperEvent))]
[JsonSerializable(typeof(QuarantineEntry))]
[JsonSerializable(typeof(Manifest))]
[JsonSerializable(typeof(RegistryBackup))]
public sealed partial class CoreJson : JsonSerializerContext;

/// <summary>For files that people may open: the quarantine manifests.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(Manifest))]
public sealed partial class IndentedJson : JsonSerializerContext;

using System.Text.Json;
using System.Text.Json.Serialization;

namespace JeekTokenPlanUsage;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    Converters = [typeof(JsonStringEnumConverter<ProxyMode>), typeof(JsonStringEnumConverter<SettingsStorageMode>), typeof(JsonStringEnumConverter<IconDisplayMode>)])]
[JsonSerializable(typeof(AppSettings.MachineSettingsFile))]
[JsonSerializable(typeof(AppSettings.RoamingSettingsFile))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(McpUsageState))]
[JsonSerializable(typeof(McpUiState))]
[JsonSerializable(typeof(McpUiActionResult))]
[JsonSerializable(typeof(McpProviderState))]
[JsonSerializable(typeof(McpUsageWindow))]
[JsonSerializable(typeof(McpUiSettings))]
[JsonSerializable(typeof(McpUiAllowedValues))]
[JsonSerializable(typeof(McpOperationState))]
internal sealed partial class McpJsonContext : JsonSerializerContext;

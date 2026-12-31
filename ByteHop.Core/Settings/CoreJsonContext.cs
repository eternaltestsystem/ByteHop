using System.Text.Json.Serialization;
using ByteHop.Core.Files;

namespace ByteHop.Core.Settings;

/// <summary>
/// Source-generated JSON metadata, so serialization keeps working when the Android build trims
/// unused code.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DeviceSettings))]
[JsonSerializable(typeof(TrashEntry))]
internal sealed partial class CoreJsonContext : JsonSerializerContext;

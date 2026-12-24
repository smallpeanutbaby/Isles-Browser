using System.Text.Json;
using System.Text.Json.Serialization;

namespace IslesBrowser.Core.Fingerprints;

/// <summary>
/// 为 <see cref="FingerprintOverrides"/> 提供严格零反射、NativeAOT 兼容的 JSON 编解码器：
/// 反序列化时拒绝任意未知属性名（防误拼静默丢失）、重复属性名（防后者静默覆盖前者）与非法值类型，
/// 统一覆盖 SQLite 持久化、本地自动化 HTTP API 与加密备份导入三条路径。
/// </summary>
public sealed class FingerprintOverridesJsonConverter : JsonConverter<FingerprintOverrides>
{
    /// <inheritdoc />
    public override FingerprintOverrides? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("FingerprintOverrides must be a JSON object or null.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        int? hardwareConcurrency = null;
        int? deviceMemory = null;
        int? maxTouchPoints = null;
        int? screenWidth = null;
        int? screenHeight = null;
        double? devicePixelRatio = null;
        string? gpuPresetId = null;
        var noWebGpuAdapter = false;
        string? regionCode = null;
        string? timezone = null;
        string? locale = null;
        double? latitude = null;
        double? longitude = null;
        string? webRtcPublicIp = null;
        string? netEffectiveType = null;
        bool? batteryCharging = null;
        double? batteryLevel = null;
        int? canvasSeed = null;
        int? clientRectsSeed = null;
        int? audioSeed = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return new FingerprintOverrides
                {
                    HardwareConcurrency = hardwareConcurrency,
                    DeviceMemory = deviceMemory,
                    MaxTouchPoints = maxTouchPoints,
                    ScreenWidth = screenWidth,
                    ScreenHeight = screenHeight,
                    DevicePixelRatio = devicePixelRatio,
                    GpuPresetId = gpuPresetId,
                    NoWebGpuAdapter = noWebGpuAdapter,
                    RegionCode = regionCode,
                    Timezone = timezone,
                    Locale = locale,
                    Latitude = latitude,
                    Longitude = longitude,
                    WebRtcPublicIp = webRtcPublicIp,
                    NetEffectiveType = netEffectiveType,
                    BatteryCharging = batteryCharging,
                    BatteryLevel = batteryLevel,
                    CanvasSeed = canvasSeed,
                    ClientRectsSeed = clientRectsSeed,
                    AudioSeed = audioSeed,
                };
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("Expected property name inside FingerprintOverrides object.");
            }

            var propName = reader.GetString()
                ?? throw new JsonException("Property name inside FingerprintOverrides cannot be null.");
            if (!seen.Add(propName))
            {
                throw new JsonException($"Duplicate property '{propName}' in FingerprintOverrides.");
            }

            if (!reader.Read())
            {
                throw new JsonException($"Unexpected end of JSON while reading '{propName}'.");
            }

            switch (propName)
            {
                case "hardwareConcurrency":
                    hardwareConcurrency = ReadNullableInt32(ref reader, propName);
                    break;
                case "deviceMemory":
                    deviceMemory = ReadNullableInt32(ref reader, propName);
                    break;
                case "maxTouchPoints":
                    maxTouchPoints = ReadNullableInt32(ref reader, propName);
                    break;
                case "screenWidth":
                    screenWidth = ReadNullableInt32(ref reader, propName);
                    break;
                case "screenHeight":
                    screenHeight = ReadNullableInt32(ref reader, propName);
                    break;
                case "devicePixelRatio":
                    devicePixelRatio = ReadNullableDouble(ref reader, propName);
                    break;
                case "gpuPresetId":
                    gpuPresetId = ReadNullableString(ref reader, propName);
                    break;
                case "noWebgpuAdapter":
                    noWebGpuAdapter = ReadNullableBool(ref reader, propName) ?? false;
                    break;
                case "regionCode":
                    regionCode = ReadNullableString(ref reader, propName);
                    break;
                case "timezone":
                    timezone = ReadNullableString(ref reader, propName);
                    break;
                case "locale":
                    locale = ReadNullableString(ref reader, propName);
                    break;
                case "latitude":
                    latitude = ReadNullableDouble(ref reader, propName);
                    break;
                case "longitude":
                    longitude = ReadNullableDouble(ref reader, propName);
                    break;
                case "webRtcPublicIp":
                    webRtcPublicIp = ReadNullableString(ref reader, propName);
                    break;
                case "netEffectiveType":
                    netEffectiveType = ReadNullableString(ref reader, propName);
                    break;
                case "batteryCharging":
                    batteryCharging = ReadNullableBool(ref reader, propName);
                    break;
                case "batteryLevel":
                    batteryLevel = ReadNullableDouble(ref reader, propName);
                    break;
                case "canvasSeed":
                    canvasSeed = ReadNullableInt32(ref reader, propName);
                    break;
                case "clientRectsSeed":
                    clientRectsSeed = ReadNullableInt32(ref reader, propName);
                    break;
                case "audioSeed":
                    audioSeed = ReadNullableInt32(ref reader, propName);
                    break;
                default:
                    throw new JsonException($"Unknown property '{propName}' in FingerprintOverrides.");
            }
        }

        throw new JsonException("Unexpected end of JSON while reading FingerprintOverrides.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, FingerprintOverrides value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        WriteOptionalInt32(writer, "hardwareConcurrency", value.HardwareConcurrency);
        WriteOptionalInt32(writer, "deviceMemory", value.DeviceMemory);
        WriteOptionalInt32(writer, "maxTouchPoints", value.MaxTouchPoints);
        WriteOptionalInt32(writer, "screenWidth", value.ScreenWidth);
        WriteOptionalInt32(writer, "screenHeight", value.ScreenHeight);
        WriteOptionalDouble(writer, "devicePixelRatio", value.DevicePixelRatio);
        WriteOptionalString(writer, "gpuPresetId", value.GpuPresetId);
        if (value.NoWebGpuAdapter)
        {
            writer.WriteBoolean("noWebgpuAdapter", true);
        }

        WriteOptionalString(writer, "regionCode", value.RegionCode);
        WriteOptionalString(writer, "timezone", value.Timezone);
        WriteOptionalString(writer, "locale", value.Locale);
        WriteOptionalDouble(writer, "latitude", value.Latitude);
        WriteOptionalDouble(writer, "longitude", value.Longitude);
        WriteOptionalString(writer, "webRtcPublicIp", value.WebRtcPublicIp);
        WriteOptionalString(writer, "netEffectiveType", value.NetEffectiveType);
        if (value.BatteryCharging.HasValue)
        {
            writer.WriteBoolean("batteryCharging", value.BatteryCharging.Value);
        }

        WriteOptionalDouble(writer, "batteryLevel", value.BatteryLevel);
        WriteOptionalInt32(writer, "canvasSeed", value.CanvasSeed);
        WriteOptionalInt32(writer, "clientRectsSeed", value.ClientRectsSeed);
        WriteOptionalInt32(writer, "audioSeed", value.AudioSeed);
        writer.WriteEndObject();
    }

    /// <summary>读取可空 32 位整数值。</summary>
    /// <param name="reader">JSON 读取器。</param>
    /// <param name="propName">属性名称。</param>
    /// <returns>整数值或 <see langword="null"/>。</returns>
    private static int? ReadNullableInt32(ref Utf8JsonReader reader, string propName)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var value))
        {
            return value;
        }

        throw new JsonException($"Property '{propName}' must be a 32-bit integer or null.");
    }

    /// <summary>读取可空有限双精度浮点值。</summary>
    /// <param name="reader">JSON 读取器。</param>
    /// <param name="propName">属性名称。</param>
    /// <returns>浮点值或 <see langword="null"/>。</returns>
    private static double? ReadNullableDouble(ref Utf8JsonReader reader, string propName)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var value) && double.IsFinite(value))
        {
            return value;
        }

        throw new JsonException($"Property '{propName}' must be a finite number or null.");
    }

    /// <summary>读取可空字符串值。</summary>
    /// <param name="reader">JSON 读取器。</param>
    /// <param name="propName">属性名称。</param>
    /// <returns>字符串值或 <see langword="null"/>。</returns>
    private static string? ReadNullableString(ref Utf8JsonReader reader, string propName)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            return reader.GetString();
        }

        throw new JsonException($"Property '{propName}' must be a string or null.");
    }

    /// <summary>读取可空布尔值。</summary>
    /// <param name="reader">JSON 读取器。</param>
    /// <param name="propName">属性名称。</param>
    /// <returns>布尔值或 <see langword="null"/>。</returns>
    private static bool? ReadNullableBool(ref Utf8JsonReader reader, string propName) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.True => true,
            JsonTokenType.False => false,
            _ => throw new JsonException($"Property '{propName}' must be a boolean or null."),
        };

    /// <summary>仅当整数值非空时写出 JSON 属性。</summary>
    /// <param name="writer">JSON 写入器。</param>
    /// <param name="name">属性名称。</param>
    /// <param name="value">可选整数值。</param>
    private static void WriteOptionalInt32(Utf8JsonWriter writer, string name, int? value)
    {
        if (value.HasValue)
        {
            writer.WriteNumber(name, value.Value);
        }
    }

    /// <summary>仅当浮点值非空时写出 JSON 属性。</summary>
    /// <param name="writer">JSON 写入器。</param>
    /// <param name="name">属性名称。</param>
    /// <param name="value">可选浮点值。</param>
    private static void WriteOptionalDouble(Utf8JsonWriter writer, string name, double? value)
    {
        if (value.HasValue)
        {
            writer.WriteNumber(name, value.Value);
        }
    }

    /// <summary>仅当字符串非空时写出 JSON 属性。</summary>
    /// <param name="writer">JSON 写入器。</param>
    /// <param name="name">属性名称。</param>
    /// <param name="value">可选字符串值。</param>
    private static void WriteOptionalString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }
}

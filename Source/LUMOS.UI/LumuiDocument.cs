using System.Text.Json;
using System.Text.Json.Serialization;

namespace LUMOS.UI;

public sealed class LumuiSurfaceDocument
{
    [JsonPropertyName("lumui_surface")]
    public String LumuiSurface { get; set; } = "1.0";

    [JsonPropertyName("app_id")]
    public String AppId { get; set; } = String.Empty;

    [JsonPropertyName("surface_id")]
    public String SurfaceId { get; set; } = String.Empty;

    [JsonPropertyName("revision")]
    public Int32 Revision { get; set; } = 1;

    [JsonPropertyName("mode")]
    public String Mode { get; set; } = "primary";

    [JsonPropertyName("title")]
    public String Title { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String? Description { get; set; }

    [JsonPropertyName("locale")]
    public String Locale { get; set; } = "en";

    [JsonPropertyName("direction")]
    public String Direction { get; set; } = "ltr";

    [JsonPropertyName("identity")]
    public LumuiIdentity? Identity { get; set; }

    [JsonPropertyName("requested_page_id")]
    public String? RequestedPageId { get; set; }

    [JsonPropertyName("pages")]
    public List<LumuiPage> Pages { get; set; } = [];

    [JsonPropertyName("actions")]
    public Dictionary<String, LumuiActionDefinition> Actions { get; set; } = [];

    [JsonPropertyName("priority")]
    public String Priority { get; set; } = "normal";

    [JsonPropertyName("etag")]
    public String? Etag { get; set; }

    [JsonPropertyName("links")]
    public List<LumuiLink>? Links { get; set; }

    [JsonPropertyName("metadata")]
    public Dictionary<String, JsonElement>? Metadata { get; set; }
}

public sealed class LumuiIdentity
{
    [JsonPropertyName("name")]
    public String Name { get; set; } = String.Empty;

    [JsonPropertyName("short_name")]
    public String? ShortName { get; set; }

    [JsonPropertyName("home")]
    public String Home { get; set; } = "/";

    [JsonPropertyName("brand")]
    public LumuiBrandIdentity? Brand { get; set; }
}

public sealed class LumuiBrandIdentity
{
    [JsonPropertyName("accent_color")]
    public String? AccentColor { get; set; }

    [JsonPropertyName("icon_glyph")]
    public String? IconGlyph { get; set; }

    [JsonPropertyName("category")]
    public String? Category { get; set; }
}

public sealed class LumuiLink
{
    [JsonPropertyName("rel")]
    public String Rel { get; set; } = String.Empty;

    [JsonPropertyName("href")]
    public String Href { get; set; } = String.Empty;

    [JsonPropertyName("type")]
    public String? Type { get; set; }

    [JsonPropertyName("title")]
    public String? Title { get; set; }
}

public sealed class LumuiPage
{
    [JsonPropertyName("id")]
    public String Id { get; set; } = String.Empty;

    [JsonPropertyName("title")]
    public String Title { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String? Description { get; set; }

    [JsonPropertyName("role")]
    public String Role { get; set; } = "application";

    [JsonPropertyName("regions")]
    public List<LumuiRegion> Regions { get; set; } = [];

    [JsonPropertyName("primary_action")]
    public String? PrimaryAction { get; set; }

    [JsonPropertyName("secondary_actions")]
    public List<String>? SecondaryActions { get; set; }

    [JsonPropertyName("back_behavior")]
    public String BackBehavior { get; set; } = "auto";
}

public sealed class LumuiRegion
{
    [JsonPropertyName("id")]
    public String Id { get; set; } = String.Empty;

    [JsonPropertyName("kind")]
    public String Kind { get; set; } = "section";

    [JsonPropertyName("label")]
    public String? Label { get; set; }

    [JsonPropertyName("description")]
    public String? Description { get; set; }

    [JsonPropertyName("role")]
    public String? Role { get; set; }

    [JsonPropertyName("items")]
    public List<LumuiComponent> Items { get; set; } = [];

    [JsonPropertyName("priority")]
    public String Priority { get; set; } = "normal";

    [JsonPropertyName("collapsible")]
    public Boolean Collapsible { get; set; }

    [JsonPropertyName("landmark")]
    public String? Landmark { get; set; }
}

public sealed class LumuiOptionItem
{
    [JsonPropertyName("id")]
    public String Id { get; set; } = String.Empty;

    [JsonPropertyName("label")]
    public String Label { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String? Description { get; set; }

    [JsonPropertyName("icon")]
    public String? Icon { get; set; }

    [JsonPropertyName("accent")]
    public String? Accent { get; set; }

    [JsonPropertyName("enabled")]
    public Boolean Enabled { get; set; } = true;
}

public sealed class LumuiComponent
{
    [JsonPropertyName("id")]
    public String Id { get; set; } = String.Empty;

    [JsonPropertyName("kind")]
    public String Kind { get; set; } = "text";

    [JsonPropertyName("label")]
    public String? Label { get; set; }

    [JsonPropertyName("description")]
    public String? Description { get; set; }

    [JsonPropertyName("help")]
    public String? Help { get; set; }

    [JsonPropertyName("enabled")]
    public Boolean Enabled { get; set; } = true;

    [JsonPropertyName("visible")]
    public Boolean Visible { get; set; } = true;

    [JsonPropertyName("priority")]
    public String Priority { get; set; } = "normal";

    [JsonPropertyName("sensitive")]
    public String? Sensitive { get; set; }

    [JsonPropertyName("live")]
    public String Live { get; set; } = "off";

    [JsonPropertyName("required")]
    public Boolean Required { get; set; }

    [JsonPropertyName("readonly")]
    public Boolean ReadOnly { get; set; }

    [JsonPropertyName("text")]
    public String? Text { get; set; }

    [JsonPropertyName("title")]
    public String? Title { get; set; }

    [JsonPropertyName("message")]
    public String? Message { get; set; }

    [JsonPropertyName("body")]
    public String? Body { get; set; }

    [JsonPropertyName("alt")]
    public String? Alt { get; set; }

    [JsonPropertyName("caption")]
    public String? Caption { get; set; }

    [JsonPropertyName("unit")]
    public String? Unit { get; set; }

    [JsonPropertyName("tone")]
    public String? Tone { get; set; }

    [JsonPropertyName("icon")]
    public String? Icon { get; set; }

    [JsonPropertyName("href")]
    public String? Href { get; set; }

    [JsonPropertyName("action_id")]
    public String? ActionId { get; set; }

    [JsonPropertyName("string_value")]
    public String? StringValue { get; set; }

    [JsonPropertyName("bool_value")]
    public Boolean? BoolValue { get; set; }

    [JsonPropertyName("number_value")]
    public Double? NumberValue { get; set; }

    [JsonPropertyName("min")]
    public Double? Min { get; set; }

    [JsonPropertyName("max")]
    public Double? Max { get; set; }

    [JsonPropertyName("step")]
    public Double? Step { get; set; }

    [JsonPropertyName("options")]
    public List<LumuiOptionItem>? Options { get; set; }

    [JsonPropertyName("items")]
    public List<LumuiComponent>? Items { get; set; }

    [JsonPropertyName("preview_content")]
    public LumuiComponent? PreviewContent { get; set; }

    [JsonPropertyName("value")]
    public JsonElement? RawValue { get; set; }

    public String ResolveDisplayValue()
    {
        if (!String.IsNullOrEmpty(StringValue))
        {
            return StringValue;
        }

        if (BoolValue.HasValue)
        {
            return BoolValue.Value ? "On" : "Off";
        }

        if (NumberValue.HasValue)
        {
            return String.IsNullOrEmpty(Unit)
                ? NumberValue.Value.ToString("0.##")
                : $"{NumberValue.Value:0.##} {Unit}";
        }

        if (RawValue.HasValue && RawValue.Value.ValueKind != JsonValueKind.Null && RawValue.Value.ValueKind != JsonValueKind.Undefined)
        {
            return RawValue.Value.ValueKind == JsonValueKind.String
                ? RawValue.Value.GetString() ?? String.Empty
                : RawValue.Value.GetRawText();
        }

        return Text ?? Message ?? Body ?? String.Empty;
    }

    public Boolean ResolveBooleanValue()
    {
        if (BoolValue.HasValue)
        {
            return BoolValue.Value;
        }

        if (RawValue.HasValue && (RawValue.Value.ValueKind == JsonValueKind.True || RawValue.Value.ValueKind == JsonValueKind.False))
        {
            return RawValue.Value.GetBoolean();
        }

        return false;
    }

    public Double ResolveNumberValue(Double fallback = 0.0)
    {
        if (NumberValue.HasValue)
        {
            return NumberValue.Value;
        }

        if (RawValue.HasValue && RawValue.Value.ValueKind == JsonValueKind.Number && RawValue.Value.TryGetDouble(out Double parsed))
        {
            return parsed;
        }

        return fallback;
    }
}

public sealed class LumuiActionDefinition
{
    [JsonPropertyName("label")]
    public String Label { get; set; } = String.Empty;

    [JsonPropertyName("description")]
    public String? Description { get; set; }

    [JsonPropertyName("method")]
    public String Method { get; set; } = "POST";

    [JsonPropertyName("href")]
    public String? Href { get; set; }

    [JsonPropertyName("confirmation")]
    public String? Confirmation { get; set; }

    [JsonPropertyName("confirmation_prompt")]
    public String? ConfirmationPrompt { get; set; }

    [JsonPropertyName("consequence")]
    public String? Consequence { get; set; }

    [JsonPropertyName("idempotent")]
    public Boolean Idempotent { get; set; } = true;
}

public sealed class LumuiActionSource
{
    [JsonPropertyName("kind")]
    public String Kind { get; set; } = "user";

    [JsonPropertyName("render_profile")]
    public String RenderProfile { get; set; } = "smartphone.portrait.default";

    [JsonPropertyName("input_method")]
    public String InputMethod { get; set; } = "explicit_control";
}

public sealed class LumuiActionInvoke
{
    [JsonPropertyName("lumui_message")]
    public String LumuiMessage { get; set; } = "1.0";

    [JsonPropertyName("message_id")]
    public String MessageId { get; set; } = String.Empty;

    [JsonPropertyName("message_type")]
    public String MessageType { get; set; } = "action.invoke";

    [JsonPropertyName("surface_id")]
    public String SurfaceId { get; set; } = String.Empty;

    [JsonPropertyName("revision")]
    public Int32 Revision { get; set; }

    [JsonPropertyName("component_id")]
    public String ComponentId { get; set; } = String.Empty;

    [JsonPropertyName("action_id")]
    public String ActionId { get; set; } = String.Empty;

    [JsonPropertyName("input")]
    public Dictionary<String, String> Input { get; set; } = [];

    [JsonPropertyName("confirmed")]
    public Boolean? Confirmed { get; set; }

    [JsonPropertyName("confirmation_token")]
    public String? ConfirmationToken { get; set; }

    [JsonPropertyName("source")]
    public LumuiActionSource Source { get; set; } = new();
}

public sealed class LumuiActionError
{
    [JsonPropertyName("path")]
    public String Path { get; set; } = String.Empty;

    [JsonPropertyName("code")]
    public Int32 Code { get; set; }

    [JsonPropertyName("severity")]
    public String Severity { get; set; } = "error";

    [JsonPropertyName("message")]
    public String Message { get; set; } = String.Empty;
}

public sealed class LumuiActionResult
{
    [JsonPropertyName("lumui_message")]
    public String LumuiMessage { get; set; } = "1.0";

    [JsonPropertyName("message_type")]
    public String MessageType { get; set; } = "action.result";

    [JsonPropertyName("correlation_id")]
    public String? CorrelationId { get; set; }

    [JsonPropertyName("status")]
    public String Status { get; set; } = "completed";

    [JsonPropertyName("status_code")]
    public Int32 StatusCode { get; set; } = 200;

    [JsonPropertyName("message")]
    public String? Message { get; set; }

    [JsonPropertyName("updated_surface")]
    public LumuiSurfaceDocument? UpdatedSurface { get; set; }

    [JsonPropertyName("errors")]
    public List<LumuiActionError>? Errors { get; set; }

    public static LumuiActionResult Completed(String correlationId, LumuiSurfaceDocument updatedSurface, String? message = null)
    {
        return new LumuiActionResult
        {
            CorrelationId = correlationId,
            Status = "completed",
            StatusCode = 200,
            Message = message,
            UpdatedSurface = updatedSurface
        };
    }

    public static LumuiActionResult Failed(String correlationId, Int32 code, String message)
    {
        return new LumuiActionResult
        {
            CorrelationId = correlationId,
            Status = "failed",
            StatusCode = code,
            Message = message,
            Errors =
            [
                new LumuiActionError
                {
                    Path = "/",
                    Code = code,
                    Severity = "error",
                    Message = message
                }
            ]
        };
    }
}

public sealed class LumuiDiscoveryDocument
{
    [JsonPropertyName("lumui_protocol")]
    public String? LumuiProtocol { get; set; }

    [JsonPropertyName("descriptor")]
    public String? Descriptor { get; set; }

    [JsonPropertyName("surface")]
    public String? Surface { get; set; }
}

public sealed class LumuiServiceDescriptor
{
    [JsonPropertyName("surface")]
    public String? Surface { get; set; }

    [JsonPropertyName("entry_surface")]
    public String? EntrySurface { get; set; }

    [JsonPropertyName("name")]
    public String? Name { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(LumuiSurfaceDocument))]
[JsonSerializable(typeof(LumuiActionInvoke))]
[JsonSerializable(typeof(LumuiActionResult))]
[JsonSerializable(typeof(LumuiDiscoveryDocument))]
[JsonSerializable(typeof(LumuiServiceDescriptor))]
public sealed partial class LumuiJsonContext : JsonSerializerContext
{
}

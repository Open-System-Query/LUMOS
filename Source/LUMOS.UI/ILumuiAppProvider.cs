using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace LUMOS.UI;

public interface ILumuiAppProvider
{
    String AppId { get; }

    String DisplayName { get; }

    String Subtitle { get; }

    String Category { get; }

    String IconGlyph { get; }

    String AccentColorKey { get; }

    LumuiSurfaceDocument BuildSurface();

    Task<LumuiActionResult> InvokeActionAsync(LumuiActionInvoke invoke, CancellationToken cancellationToken = default);
}

public sealed class RemoteLumuiClient : IDisposable
{
    private const Int32 MaxResponseBytes = 2 * 1024 * 1024;
    private readonly HttpClient _httpClient;

    public RemoteLumuiClient()
    {
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("LUMOS-LumuiViewer/1.0");
    }

    public async Task<(LumuiSurfaceDocument? Surface, String StatusMessage, String? RawJson)> LoadSurfaceAsync(
        String rawUrl,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return (null, "Enter a valid http:// or https:// LUMUI URL.", null);
        }

        try
        {
            using HttpRequestMessage directRequest = new(HttpMethod.Get, uri);
            directRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/lumui+json"));
            directRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json", 0.9));

            using HttpResponseMessage response = await _httpClient.SendAsync(directRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                String mediaType = response.Content.Headers.ContentType?.MediaType ?? String.Empty;
                if (mediaType.Contains("lumui+json", StringComparison.OrdinalIgnoreCase) ||
                    mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
                {
                    return await ParseSurfaceResponseAsync(response, cancellationToken);
                }
            }

            // Fallback to /.well-known/lumui discovery per LUMUI 1.0 Section 9
            Uri wellKnownUri = new(uri, "/.well-known/lumui");
            using HttpResponseMessage discoveryResponse = await _httpClient.GetAsync(wellKnownUri, cancellationToken);
            if (!discoveryResponse.IsSuccessStatusCode)
            {
                return (null, $"Origin returned HTTP {(Int32)response.StatusCode} without an application/lumui+json surface or /.well-known/lumui descriptor.", null);
            }

            String discoveryText = await ReadBoundedStringAsync(discoveryResponse.Content, cancellationToken);
            LumuiDiscoveryDocument? discovery = JsonSerializer.Deserialize(discoveryText, LumuiJsonContext.Default.LumuiDiscoveryDocument);
            String? targetHref = discovery?.Surface;

            if (String.IsNullOrWhiteSpace(targetHref) && !String.IsNullOrWhiteSpace(discovery?.Descriptor))
            {
                Uri descriptorUri = new(wellKnownUri, discovery.Descriptor);
                using HttpResponseMessage descriptorResponse = await _httpClient.GetAsync(descriptorUri, cancellationToken);
                if (descriptorResponse.IsSuccessStatusCode)
                {
                    String descriptorText = await ReadBoundedStringAsync(descriptorResponse.Content, cancellationToken);
                    LumuiServiceDescriptor? descriptor = JsonSerializer.Deserialize(descriptorText, LumuiJsonContext.Default.LumuiServiceDescriptor);
                    targetHref = descriptor?.Surface ?? descriptor?.EntrySurface;
                }
            }

            if (String.IsNullOrWhiteSpace(targetHref))
            {
                return (null, "Discovered /.well-known/lumui, but no surface URL was published.", null);
            }

            Uri surfaceUri = new(wellKnownUri, targetHref);
            using HttpRequestMessage surfaceRequest = new(HttpMethod.Get, surfaceUri);
            surfaceRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/lumui+json"));
            using HttpResponseMessage surfaceResponse = await _httpClient.SendAsync(surfaceRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!surfaceResponse.IsSuccessStatusCode)
            {
                return (null, $"Surface endpoint returned HTTP {(Int32)surfaceResponse.StatusCode}.", null);
            }

            return await ParseSurfaceResponseAsync(surfaceResponse, cancellationToken);
        }
        catch (Exception ex)
        {
            return (null, $"Network or LUMUI transport error: {ex.Message}", null);
        }
    }

    public async Task<LumuiActionResult> PostActionAsync(
        String actionUrl,
        LumuiActionInvoke invoke,
        CancellationToken cancellationToken = default)
    {
        try
        {
            String json = JsonSerializer.Serialize(invoke, LumuiJsonContext.Default.LumuiActionInvoke);
            using StringContent content = new(json, Encoding.UTF8, "application/lumui+json");
            using HttpResponseMessage response = await _httpClient.PostAsync(actionUrl, content, cancellationToken);
            String body = await ReadBoundedStringAsync(response.Content, cancellationToken);
            LumuiActionResult? parsed = JsonSerializer.Deserialize(body, LumuiJsonContext.Default.LumuiActionResult);
            if (parsed is not null)
            {
                return parsed;
            }

            return LumuiActionResult.Failed(invoke.MessageId, (Int32)response.StatusCode, "Remote action endpoint did not return a valid LUMUI action.result.");
        }
        catch (Exception ex)
        {
            return LumuiActionResult.Failed(invoke.MessageId, 503, $"Remote action transport error: {ex.Message}");
        }
    }

    private static async Task<(LumuiSurfaceDocument? Surface, String StatusMessage, String? RawJson)> ParseSurfaceResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        String rawJson = await ReadBoundedStringAsync(response.Content, cancellationToken);
        LumuiSurfaceDocument? surface = JsonSerializer.Deserialize(rawJson, LumuiJsonContext.Default.LumuiSurfaceDocument);
        if (surface is null)
        {
            return (null, "Response could not be parsed as a LUMUI 1.0 surface document.", rawJson);
        }

        LumuiValidationResult validation = LumuiValidator.Validate(surface);
        if (!validation.IsValid)
        {
            String firstIssue = validation.Issues.Count > 0 ? validation.Issues[0].Message : "Schema validation failed.";
            return (null, $"LUMUI validation rejected surface: {firstIssue}", rawJson);
        }

        return (surface, $"Loaded '{surface.Title}' (rev {surface.Revision})", rawJson);
    }

    private static async Task<String> ReadBoundedStringAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        using MemoryStream buffer = new();
        Byte[] chunk = new Byte[8192];
        Int32 total = 0;

        while (true)
        {
            Int32 read = await stream.ReadAsync(chunk, cancellationToken);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > MaxResponseBytes)
            {
                throw new InvalidOperationException($"LUMUI payload exceeded {MaxResponseBytes} byte safety limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (Int32)buffer.Length);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
